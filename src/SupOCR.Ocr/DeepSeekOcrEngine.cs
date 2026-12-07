using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SupOCR.Ocr;

public sealed record DeepSeekOcrOptions
{
    public string Endpoint { get; init; } = "https://api.deepseek.com/v1/tools/ocr";
    public required string ApiKey { get; init; }
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(180);
    public int MaxRetries { get; init; } = 2;

    /// <summary>
    /// rich_layout_recognition keeps the ref and box markers, which is the only way a
    /// plain-text answer can be mapped back to specific slots.
    /// </summary>
    public string Purpose { get; init; } = "rich_layout_recognition";
}

/// <summary>
/// DeepSeek's dedicated document OCR endpoint.
///
/// This is not a chat completion: the page image is uploaded as multipart/form-data and
/// the reply is per-page plain text rather than a message. That difference matters for
/// mapping. A chat model can be asked to echo the printed label; this endpoint will not
/// echo anything. In rich_layout_recognition mode it emits
/// <ref>text</ref><box>[[x1,y1,x2,y2]]</box> instead, with coordinates normalised to
/// 0..1000 of the page, so a box is mapped back to a slot by its vertical centre.
/// </summary>
public sealed class DeepSeekOcrEngine : IOcrEngine
{
    private static readonly Regex BoxPattern = new(
        @"<\|box\|>\s*\[\[(?<x1>\d+),\s*(?<y1>\d+),\s*(?<x2>\d+),\s*(?<y2>\d+)\]\]\s*<\|/box\|>",
        RegexOptions.Compiled);

    private static readonly Regex RefPattern = new(
        @"<\|ref\|>(?<text>[\s\S]*?)<\|/ref\|>",
        RegexOptions.Compiled);

    private readonly HttpClient _http;
    private readonly DeepSeekOcrOptions _options;

    public DeepSeekOcrEngine(DeepSeekOcrOptions options, HttpClient? http = null)
    {
        _options = options;
        _http = http ?? new HttpClient { Timeout = options.Timeout };
    }

    public string Name => "deepseek-ocr";

    /// <summary>
    /// A document OCR model reports everything it sees with coordinates, so a tall page is
    /// strictly better: the endpoint bills per page, and more slots per page means fewer
    /// pages. 40 slots is bounded by the canvas, not by the model.
    /// </summary>
    public int PreferredSlotsPerPage => 40;

    public async Task<OcrPageResult> ReadPageAsync(OcrPageRequest page, CancellationToken cancellationToken)
    {
        Exception? last = null;

        for (int attempt = 0; attempt <= _options.MaxRetries; attempt++)
        {
            if (attempt > 0) await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, attempt)), cancellationToken);

            try
            {
                using var form = new MultipartFormDataContent();
                form.Add(new StringContent(_options.Purpose), "purpose");

                var file = new ByteArrayContent(page.ImageBytes);
                file.Headers.ContentType = new MediaTypeHeaderValue(page.MimeType);
                // The endpoint decides the format from the content but still wants a name.
                form.Add(file, "file", $"page_{page.PageNumber:00000}.png");

                using var request = new HttpRequestMessage(HttpMethod.Post, _options.Endpoint) { Content = form };
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.ApiKey);

                using var response = await _http.SendAsync(request, cancellationToken);
                var body = await response.Content.ReadAsStringAsync(cancellationToken);

                int code = (int)response.StatusCode;

                if (!response.IsSuccessStatusCode)
                {
                    // 402 no credit, 400 malformed, 413 too large: retrying cannot help.
                    if (code is 400 or 402 or 413)
                        throw new InvalidOperationException($"DeepSeek OCR refused the request ({code}): {Trim(body)}");

                    last = new HttpRequestException($"DeepSeek OCR returned {code}: {Trim(body)}");
                    continue;
                }

                // The server keeps the connection alive with leading newlines, so the body
                // is JSON with whitespace in front of it. A plain trim is enough.
                var json = body.Trim();
                var node = JsonNode.Parse(json) as JsonObject;

                if (node?["error"] is JsonObject error)
                {
                    last = new InvalidOperationException("DeepSeek OCR error: " + error.ToJsonString());
                    continue;
                }

                var pages = node?["pages"] as JsonArray;
                if (pages is null || pages.Count == 0)
                {
                    last = new InvalidOperationException("DeepSeek OCR returned no pages: " + Trim(body));
                    continue;
                }

                var first = pages[0] as JsonObject;
                var text = first?["text"]?.GetValue<string>() ?? string.Empty;
                var finish = first?["finish_reason"]?.GetValue<string>();

                var lines = MapText(text, page, out var truncated);

                return new OcrPageResult
                {
                    PageNumber = page.PageNumber,
                    Lines = lines,
                    EngineName = Name,
                    ModelName = _options.Purpose,
                    RawResponse = text,
                    Truncated = truncated || finish == "length",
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
            $"DeepSeek OCR failed after {_options.MaxRetries + 1} attempts: {last?.Message}", last);
    }

    /// <summary>
    /// Maps the engine's output onto labels.
    ///
    /// Two shapes are handled. With box markers the answer is positional and each box is
    /// assigned to the slot whose vertical range contains its centre. Without markers the
    /// answer is a bare list, which is only usable when it has exactly one entry per slot;
    /// otherwise the page is refused rather than guessed at.
    /// </summary>
    private static IReadOnlyList<OcrLine> MapText(string text, OcrPageRequest page, out bool truncated)
    {
        truncated = false;
        var lines = new List<OcrLine>();
        var boxes = BoxPattern.Matches(text);

        if (boxes.Count > 0 && page.Slots.Count > 0)
        {
            var refs = RefPattern.Matches(text);

            for (int i = 0; i < boxes.Count; i++)
            {
                var box = boxes[i];
                int y1 = int.Parse(box.Groups["y1"].Value);
                int y2 = int.Parse(box.Groups["y2"].Value);
                double centre = (y1 + y2) / 2.0;                     // 0..1000 of page height
                double centrePx = centre / 1000.0 * page.Height;

                var slot = page.Slots.FirstOrDefault(s => centrePx >= s.TopPx && centrePx <= s.BottomPx);
                if (slot is null) continue;

                // Prefer the ref that precedes this box, which is how the markers are paired.
                string body = i < refs.Count ? refs[i].Groups["text"].Value.Trim() : string.Empty;
                if (body.Length == 0) continue;

                lines.Add(new OcrLine(slot.Label, body));
            }

            // A slot that produced no box may simply hold no text; that is legitimate.
            return lines;
        }

        // No coordinates: fall back to order, but only when the counts line up exactly.
        var plain = text
            .Replace("\r\n", "\n")
            .Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .ToList();

        if (page.Slots.Count == 0 || plain.Count != page.Slots.Count)
        {
            truncated = plain.Count > page.Slots.Count;
            return lines;   // refuse: an uneven list cannot be mapped without guessing
        }

        for (int i = 0; i < plain.Count; i++)
            lines.Add(new OcrLine(page.Slots[i].Label, plain[i]));

        return lines;
    }

    private static string Trim(string s) => s.Length <= 300 ? s : s[..300] + "...";
}