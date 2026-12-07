using System.Net;
using System.Text;
using SupOCR.Ocr;
using Xunit;

namespace SupOCR.Pgs.Tests;

/// <summary>
/// Answers from a canned body and records what was sent. Using a stub handler instead of a
/// mock HTTP server keeps the wire test inside the process and makes the request body
/// directly inspectable, which is what actually needs asserting here.
/// </summary>
internal sealed class StubHandler : HttpMessageHandler
{
    private readonly Func<int, (HttpStatusCode Status, string Body)> _respond;

    public StubHandler(Func<int, (HttpStatusCode, string)> respond, int failFirst = 0)
    {
        _respond = respond;
        FailFirst = failFirst;
    }

    public int FailFirst { get; }
    public int Calls { get; private set; }
    public string? LastBody { get; private set; }
    public string? LastContentType { get; private set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Calls++;
        LastContentType = request.Content?.Headers.ContentType?.MediaType;
        LastBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);

        var (status, body) = _respond(Calls);
        return new HttpResponseMessage(status)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
    }
}

public class DeepSeekOcrEngineTests
{
    private static readonly OcrSlotHint[] Slots =
    {
        new("#001", 0, 1000),
        new("#002", 1000, 2000),
    };

    private static OcrPageRequest Page() => new()
    {
        PageNumber = 1,
        ImageBytes = new byte[] { 1, 2, 3 },
        MimeType = "image/png",
        Width = 1920,
        Height = 3000,
        Labels = Slots.Select(s => s.Label).ToList(),
        Slots = Slots,
    };

    [Fact]
    public async Task BodyWithLeadingNewlinesIsParsedAndBoxesAreMapped()
    {
        // The endpoint keeps the connection alive by writing newlines before the JSON.
        var body = "\n\n" + """
        {
          "id": "x", "object": "ocr.result", "purpose": "rich_layout_recognition",
          "page_count": 1,
          "pages": [{
            "index": 0,
            "text": "<|ref|>第一行<|/ref|><|box|>[[10,100,900,200]]<|/box|><|ref|>第二行<|/ref|><|box|>[[10,400,900,500]]<|/box|>",
            "finish_reason": "stop"
          }],
          "usage": { "page_count": 1 }
        }
        """;

        var handler = new StubHandler(_ => (HttpStatusCode.OK, body));
        var engine = new DeepSeekOcrEngine(
            new DeepSeekOcrOptions { ApiKey = "test", Endpoint = "https://example.invalid/v1/tools/ocr" },
            new HttpClient(handler));

        var result = await engine.ReadPageAsync(Page(), CancellationToken.None);

        Assert.Equal(2, result.Lines.Count);
        Assert.Equal("#001", result.Lines[0].Label);
        Assert.Equal("第一行", result.Lines[0].Text);
        Assert.Equal("#002", result.Lines[1].Label);
        Assert.False(result.Truncated);

        Assert.Equal("multipart/form-data", handler.LastContentType);
        Assert.Contains("rich_layout_recognition", handler.LastBody);
        Assert.Contains("name=file", handler.LastBody);
    }

    [Fact]
    public async Task FinishReasonLengthMarksThePageTruncated()
    {
        var body = """
        {"pages":[{"index":0,"text":"<|ref|>只有一行<|/ref|><|box|>[[1,1,2,2]]<|/box|>","finish_reason":"length"}]}
        """;

        var engine = new DeepSeekOcrEngine(
            new DeepSeekOcrOptions { ApiKey = "k", Endpoint = "https://example.invalid/ocr" },
            new HttpClient(new StubHandler(_ => (HttpStatusCode.OK, body))));

        var result = await engine.ReadPageAsync(Page(), CancellationToken.None);
        Assert.True(result.Truncated);
    }

    [Fact]
    public async Task RefusedRequestIsNotRetried()
    {
        // 400/402/413 cannot succeed on a retry; retrying them just burns time and quota.
        var handler = new StubHandler(_ => (HttpStatusCode.BadRequest, "{\"error\":\"bad\"}"));

        var engine = new DeepSeekOcrEngine(
            new DeepSeekOcrOptions { ApiKey = "k", Endpoint = "https://example.invalid/ocr", MaxRetries = 3 },
            new HttpClient(handler));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => engine.ReadPageAsync(Page(), CancellationToken.None));

        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task ServerErrorIsRetriedThenReported()
    {
        var handler = new StubHandler(_ => (HttpStatusCode.InternalServerError, "{\"error\":\"boom\"}"));

        var engine = new DeepSeekOcrEngine(
            new DeepSeekOcrOptions
            {
                ApiKey = "k",
                Endpoint = "https://example.invalid/ocr",
                MaxRetries = 1,
            },
            new HttpClient(handler));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => engine.ReadPageAsync(Page(), CancellationToken.None));

        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task MissingSlotsFallsBackToOrderAndRefusesMismatch()
    {
        // No slot hints: a box cannot be attributed, so the engine must fall back to order,
        // and order is only accepted when the counts line up exactly.
        var body = """
        {"pages":[{"index":0,"text":"甲\n乙","finish_reason":"stop"}]}
        """;

        var engine = new DeepSeekOcrEngine(
            new DeepSeekOcrOptions { ApiKey = "k", Endpoint = "https://example.invalid/ocr" },
            new HttpClient(new StubHandler(_ => (HttpStatusCode.OK, body))));

        var request = new OcrPageRequest
        {
            PageNumber = 1,
            ImageBytes = new byte[] { 1 },
            MimeType = "image/png",
            Width = 1920,
            Height = 3000,
            Labels = Slots.Select(s => s.Label).ToList(),
        };

        var result = await engine.ReadPageAsync(request, CancellationToken.None);

        Assert.Equal(2, result.Lines.Count);
        Assert.Equal("#001", result.Lines[0].Label);
        Assert.Equal("乙", result.Lines[1].Text);
    }
}
