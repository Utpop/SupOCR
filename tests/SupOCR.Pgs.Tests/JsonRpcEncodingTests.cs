using SupOCR.Mcp;
using Xunit;

namespace SupOCR.Pgs.Tests;

public class JsonRpcEncodingTests
{
    private static JsonRpcChannel Channel(byte[] input)
    {
        return new JsonRpcChannel(new MemoryStream(input), new MemoryStream());
    }

    [Fact]
    public async Task AFrameWithUndecodableBytesIsRefusedRatherThanMangled()
    {
        // StreamReader replaces undecodable bytes with U+FFFD, which would turn a corrupt
        // frame into a valid-looking one with invented text. Acting on that is worse than
        // refusing it.
        var bytes = new List<byte>();
        bytes.AddRange(System.Text.Encoding.UTF8.GetBytes(
            "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\",\"params\":{\"x\":\""));
        bytes.Add(0xFF);
        bytes.Add(0xFE);
        bytes.AddRange(System.Text.Encoding.UTF8.GetBytes("\"}}\n"));

        var frame = await Channel(bytes.ToArray()).ReadAsync(CancellationToken.None);

        Assert.NotNull(frame);
        Assert.True(JsonRpcChannel.IsProtocolError(frame!));
        Assert.Contains("not valid UTF-8", frame!["error"]!["message"]!.GetValue<string>());
    }

    [Fact]
    public async Task ValidUtf8ChineseIsAccepted()
    {
        var input = System.Text.Encoding.UTF8.GetBytes(
            "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\",\"params\":{\"x\":\"字幕文本\"}}\n");

        var frame = await Channel(input).ReadAsync(CancellationToken.None);

        Assert.NotNull(frame);
        Assert.False(JsonRpcChannel.IsProtocolError(frame!));
        Assert.Equal("字幕文本", frame!["params"]!["x"]!.GetValue<string>());
    }
}
