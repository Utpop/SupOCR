using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SupOCR.Ocr;

/// <summary>
/// Vision OCR through any OpenAI-compatible chat completions endpoint.
///
/// This is the channel for when no agent is driving the task. It speaks the same shape as
/// the hosted APIs (image as a base64 data URL inside the content array), so a different
/// provider is a base URL and a model name, not a new client.
/// </summary>
public sealed class OpenAiCompatibleOcrEngine : IOcrEngine
{
    private readonly HttpClient _http;
    private readonly OcrEngineOptions _options;

    public OpenAiCompatibleOcrEngine(OcrEngineOptions options, HttpClient? http = null)
    {
        _options = options;
        _http = http ?? new HttpClient();
        _http.Timeout = options.Timeout;
    }

    public string Name => "direct-api";

    /// <summary>
    /// A chat model answers with one row per slot, so a tall page costs it more output and
    /// more chances to slip. 12 is the size that was actually read correctly end to end;
    /// larger pages are a hypothesis, not a measurement.
    /// </summary>
    public int PreferredSlotsPerPage => 12;

    public async Task<OcrPageResult> ReadPageAsync(OcrPageRequest page, CancellationToken cancellationToken)
    {
        var dataUrl = $"data:{page.MimeType};base64,{Convert.ToBase64String(page.ImageBytes)}";

        var payload = new JsonObject
        {
            ["model"] = _options.Model,
            ["temperature"] = 0,
            ["max_tokens"] = 4096,
            ["messages"] = new JsonArray(
                new JsonObject
                {
                    ["role"] = "system",
                    ["content"] = PromptBuilder.SystemPrompt,
                },
                new JsonObject
                {
                    ["role"] = "user",
                    ["content"] = new JsonArray(
                        new JsonObject
                        {
                            ["type"] = "image_url",
                            ["image_url"] = new JsonObject { ["url"] = dataUrl },
                        },
                        new JsonObject
                        {
                            ["type"] = "text",
                            ["text"] = PromptBuilder.BuildUserPrompt(page.Labels, _options.ExtraInstruction),
                        }),
                }),
        };

        Exception? last = null;

        for (int attempt = 0; attempt <= _options.MaxRetries; attempt++)
        {
            if (attempt > 0)
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, attempt)), cancellationToken);
            }

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, _options.Endpoint)
                {
                    Content = JsonContent.Create(payload),
                };

                if (!string.IsNullOrWhiteSpace(_options.ApiKey))
                {
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.ApiKey);
                }

                using var response = await _http.SendAsync(request, cancellationToken);
                var body = await response.Content.ReadAsStringAsync(cancellationToken);

                if (!response.IsSuccessStatusCode)
                {
                    int code = (int)response.StatusCode;
                    // A client error other than rate limiting will not improve on retry.
                    if (code is >= 400 and < 500 and not 429)
                    {
                        throw new InvalidOperationException(
                            $"OCR endpoint refused the request ({code}): {Trim(body)}");
                    }

                    last = new HttpRequestException($"OCR endpoint returned {code}: {Trim(body)}");
                    continue;
                }

                var text = ExtractText(body);
                if (text is null)
                {
                    last = new InvalidOperationException("OCR endpoint returned no message content");
                    continue;
                }

                return new OcrPageResult
                {
                    PageNumber = page.PageNumber,
                    Lines = PromptBuilder.Parse(text, page.Labels),
                    EngineName = Name,
                    ModelName = _options.Model,
                    RawResponse = text,
                };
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
            $"OCR request failed after {_options.MaxRetries + 1} attempts: {last?.Message}", last);
    }

    private static string? ExtractText(string body)
    {
        try
        {
            var node = JsonNode.Parse(body);
            var content = node?["choices"]?[0]?["message"]?["content"];

            if (content is JsonValue value && value.TryGetValue<string>(out var s)) return s;

            // Some providers return an array of content parts.
            if (content is JsonArray array)
            {
                var parts = array
                    .Select(p => p?["text"]?.GetValue<string>())
                    .Where(t => !string.IsNullOrEmpty(t));
                var joined = string.Join("\n", parts);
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
