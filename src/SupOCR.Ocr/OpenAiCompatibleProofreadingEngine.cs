using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SupOCR.Ocr;

public sealed record ProofreadEngineOptions
{
    public required string Endpoint { get; init; }
    public required string Model { get; init; }
    public string? ApiKey { get; init; }
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(120);
    public int MaxRetries { get; init; } = 2;

    /// <summary>
    /// Lines per request. Proofreading is token billed in both directions, so one request
    /// per line would cost the whole prompt every time. 60 keeps a request small enough to
    /// stay well inside the output limit while amortising the instruction text.
    /// </summary>
    public int BatchSize { get; init; } = 60;
}

/// <summary>
/// Proofreading through a chat completions endpoint, text only.
///
/// No image is attached: by the time proofreading runs, the OCR text already exists, and
/// re-sending a page image for every correction costs far more than it fixes. The reviewer
/// still decides, so a wrong proposal is a rejected row rather than a corrupted subtitle.
/// </summary>
public sealed class OpenAiCompatibleProofreadingEngine : IProofreadingEngine
{
    private readonly HttpClient _http;
    private readonly ProofreadEngineOptions _options;

    public OpenAiCompatibleProofreadingEngine(ProofreadEngineOptions options, HttpClient? http = null)
    {
        _options = options;
        _http = http ?? new HttpClient { Timeout = options.Timeout };
    }

    public string Name => "direct-proofread";

    public int PreferredBatchSize => Math.Max(1, _options.BatchSize);

    public async Task<IReadOnlyList<ProofreadSuggestion>> ProofreadAsync(
        IReadOnlyList<ProofreadItem> items,
        CancellationToken cancellationToken)
    {
        if (items.Count == 0) return Array.Empty<ProofreadSuggestion>();

        var payload = new JsonObject
        {
            ["model"] = _options.Model,
            ["temperature"] = 0,
            ["max_tokens"] = 8192,
            ["messages"] = new JsonArray(
                new JsonObject
                {
                    ["role"] = "system",
                    ["content"] = ProofreadPrompt.SystemPrompt,
                },
                new JsonObject
                {
                    ["role"] = "user",
                    ["content"] = ProofreadPrompt.BuildUserPrompt(items),
                }),
        };

        Exception? last = null;

        for (int attempt = 0; attempt <= _options.MaxRetries; attempt++)
        {
            if (attempt > 0) await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, attempt)), cancellationToken);

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, _options.Endpoint)
                {
                    Content = JsonContent.Create(payload),
                };

                if (!string.IsNullOrWhiteSpace(_options.ApiKey))
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.ApiKey);

                using var response = await _http.SendAsync(request, cancellationToken);
                var body = await response.Content.ReadAsStringAsync(cancellationToken);

                if (!response.IsSuccessStatusCode)
                {
                    int code = (int)response.StatusCode;
                    if (code is >= 400 and < 500 and not 429)
                        throw new InvalidOperationException($"proofreading endpoint refused the request ({code}): {Trim(body)}");

                    last = new HttpRequestException($"proofreading endpoint returned {code}: {Trim(body)}");
                    continue;
                }

                var text = ExtractText(body);
                if (text is null)
                {
                    last = new InvalidOperationException("proofreading endpoint returned no message content");
                    continue;
                }

                return ProofreadPrompt.Parse(text, items);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (TaskCanceledException ex)
            {
                last = ex;
            }
            catch (HttpRequestException ex)
            {
                last = ex;
            }
        }

        throw new InvalidOperationException(
            $"proofreading failed after {_options.MaxRetries + 1} attempts: {last?.Message}", last);
    }

    private static string? ExtractText(string body)
    {
        try
        {
            var content = JsonNode.Parse(body)?["choices"]?[0]?["message"]?["content"];
            if (content is JsonValue value && value.TryGetValue<string>(out var s)) return s;

            if (content is JsonArray array)
            {
                var joined = string.Join("\n", array
                    .Select(p => p?["text"]?.GetValue<string>())
                    .Where(t => !string.IsNullOrEmpty(t)));
                return joined.Length == 0 ? null : joined;
            }

            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string Trim(string s) => s.Length <= 300 ? s : s[..300] + "...";
}
