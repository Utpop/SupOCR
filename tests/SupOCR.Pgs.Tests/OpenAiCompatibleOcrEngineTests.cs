using System.Net;
using SupOCR.Ocr;
using Xunit;

namespace SupOCR.Pgs.Tests;

public class OpenAiCompatibleOcrEngineTests
{
    private static OcrPageRequest Page() => new()
    {
        PageNumber = 2,
        ImageBytes = new byte[] { 9, 9, 9 },
        MimeType = "image/png",
        Width = 1920,
        Height = 1280,
        Labels = new List<string> { "#001", "#002" },
        Slots = new List<OcrSlotHint> { new("#001", 0, 600), new("#002", 600, 1280) },
    };

    private static OcrEngineOptions Options(int retries = 0) => new()
    {
        Endpoint = "https://example.invalid/v1/chat/completions",
        Model = "vision-test",
        ApiKey = "k",
        MaxRetries = retries,
    };

    [Fact]
    public async Task EchoedLabelsAreMappedAndUnknownOnesDropped()
    {
        var body = """
        {"choices":[{"message":{"content":"#001|第一行\n#002|第二行\n#009|不存在的标签"}}]}
        """;

        var engine = new OpenAiCompatibleOcrEngine(Options(),
            new HttpClient(new StubHandler(_ => (HttpStatusCode.OK, body))));

        var result = await engine.ReadPageAsync(Page(), CancellationToken.None);

        Assert.Equal(2, result.Lines.Count);
        Assert.Equal("#001", result.Lines[0].Label);
        Assert.Equal("第一行", result.Lines[0].Text);
        Assert.Equal("第二行", result.Lines[1].Text);
        Assert.Equal(12, engine.PreferredSlotsPerPage);
    }

    [Fact]
    public async Task ContentArrayIsJoined()
    {
        // Some providers return the message as content parts instead of one string.
        var body = """
        {"choices":[{"message":{"content":[{"text":"#001|甲"},{"text":"#002|乙"}]}}]}
        """;

        var engine = new OpenAiCompatibleOcrEngine(Options(),
            new HttpClient(new StubHandler(_ => (HttpStatusCode.OK, body))));

        var result = await engine.ReadPageAsync(Page(), CancellationToken.None);

        Assert.Equal(2, result.Lines.Count);
        Assert.Equal("乙", result.Lines[1].Text);
    }

    [Fact]
    public async Task ImageIsSentAsADataUrlWithThePrompt()
    {
        var handler = new StubHandler(_ => (HttpStatusCode.OK,
            "{\"choices\":[{\"message\":{\"content\":\"#001|a\\n#002|b\"}}]}"));

        var engine = new OpenAiCompatibleOcrEngine(Options(), new HttpClient(handler));
        await engine.ReadPageAsync(Page(), CancellationToken.None);

        var sent = Assert.IsType<string>(handler.LastBody);
        Assert.Contains("data:image/png;base64,", sent);
        Assert.Contains("vision-test", sent);
        Assert.Contains("#001, #002", sent);
        Assert.Contains("\"temperature\":0", sent.Replace(" ", ""));
    }

    [Fact]
    public async Task RateLimitIsRetriedButOtherClientErrorsAreNot()
    {
        var limited = new StubHandler(_ => (HttpStatusCode.TooManyRequests, "{}"));
        var engine = new OpenAiCompatibleOcrEngine(Options(retries: 1), new HttpClient(limited));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => engine.ReadPageAsync(Page(), CancellationToken.None));
        Assert.Equal(2, limited.Calls);

        var denied = new StubHandler(_ => (HttpStatusCode.Unauthorized, "{}"));
        var engine2 = new OpenAiCompatibleOcrEngine(Options(retries: 3), new HttpClient(denied));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => engine2.ReadPageAsync(Page(), CancellationToken.None));
        Assert.Equal(1, denied.Calls);
    }

    [Fact]
    public async Task ReplyWithoutLabelIsRefusedRatherThanOrdered()
    {
        // A bare list with no labels: order is the only signal and two rows are not a
        // trustworthy match for two slots when the model may have merged a line break.
        var body = """
        {"choices":[{"message":{"content":"第一行\n第二行"}}]}
        """;

        var engine = new OpenAiCompatibleOcrEngine(Options(),
            new HttpClient(new StubHandler(_ => (HttpStatusCode.OK, body))));

        var result = await engine.ReadPageAsync(Page(), CancellationToken.None);
        Assert.Empty(result.Lines);
    }
}
