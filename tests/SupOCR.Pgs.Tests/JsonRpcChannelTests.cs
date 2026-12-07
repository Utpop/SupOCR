using System.Text.Json.Nodes;
using SupOCR.Mcp;
using Xunit;

namespace SupOCR.Pgs.Tests;

/// <summary>
/// The transport is newline-delimited JSON. A host can send a frame that is not JSON, or JSON
/// that is not a request; both must produce a JSON-RPC error object rather than silence, or
/// the host cannot tell a broken client from a hung server.
/// </summary>
public class JsonRpcChannelTests
{
    private static JsonRpcChannel Channel(string input, out MemoryStream output)
    {
        output = new MemoryStream();
        return new JsonRpcChannel(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(input)), output);
    }

    [Fact]
    public async Task AGarbageFrameBecomesAParseError()
    {
        var channel = Channel("this is not json\n", out _);

        var frame = await channel.ReadAsync(CancellationToken.None);

        Assert.NotNull(frame);
        Assert.True(JsonRpcChannel.IsProtocolError(frame!));
        Assert.Equal(-32700, frame!["error"]!["code"]!.GetValue<int>());
    }

    [Fact]
    public async Task AJsonArrayBecomesAnInvalidRequest()
    {
        // Legal JSON, illegal request: the distinction matters to whoever is debugging.
        var channel = Channel("[1,2,3]\n", out _);

        var frame = await channel.ReadAsync(CancellationToken.None);

        Assert.NotNull(frame);
        Assert.Equal(-32600, frame!["error"]!["code"]!.GetValue<int>());
        Assert.Contains("batch", frame!["error"]!["message"]!.GetValue<string>());
    }

    [Fact]
    public async Task ABlankLineIsSkippedNotReported()
    {
        var channel = Channel("\n\n" + """{"jsonrpc":"2.0","id":1,"method":"ping"}""" + "\n", out _);

        var frame = await channel.ReadAsync(CancellationToken.None);

        Assert.NotNull(frame);
        Assert.False(JsonRpcChannel.IsProtocolError(frame!));
        Assert.Equal("ping", frame!["method"]!.GetValue<string>());
    }

    [Fact]
    public async Task ReadingContinuesAfterABadFrame()
    {
        // The reader must not consume the rest of the stream when it rejects one frame.
        var channel = Channel(
            "garbage\n" + """{"jsonrpc":"2.0","id":2,"method":"ping"}""" + "\n", out _);

        var first = await channel.ReadAsync(CancellationToken.None);
        var second = await channel.ReadAsync(CancellationToken.None);

        Assert.True(JsonRpcChannel.IsProtocolError(first!));
        Assert.Equal("ping", second!["method"]!.GetValue<string>());
    }

    [Fact]
    public async Task ClosedInputEndsTheSession()
    {
        var channel = Channel("", out _);

        Assert.Null(await channel.ReadAsync(CancellationToken.None));
    }

    [Fact]
    public void AnErrorFrameIsNotTreatedAsARequest()
    {
        // The loop used to check only for "method", so a ready-made error frame was dropped
        // and never answered.
        var error = JsonNode.Parse("""{"jsonrpc":"2.0","id":null,"error":{"code":-32700,"message":"x"}}""")!.AsObject();
        var request = JsonNode.Parse("""{"jsonrpc":"2.0","id":1,"method":"ping"}""")!.AsObject();

        Assert.True(JsonRpcChannel.IsProtocolError(error));
        Assert.False(JsonRpcChannel.IsProtocolError(request));
    }
}
