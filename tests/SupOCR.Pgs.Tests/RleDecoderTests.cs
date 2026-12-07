using SupOCR.Pgs;
using Xunit;

namespace SupOCR.Pgs.Tests;

public class RleDecoderTests
{
    [Fact]
    public void DecodesSinglePixels()
    {
        // Row of three colours then end-of-line.
        byte[] data = { 0x01, 0x02, 0x03, 0x00, 0x00 };
        Assert.True(PgsRleDecoder.TryDecode(data, 4, 1, out var px, out _));
        Assert.Equal(new byte[] { 1, 2, 3, 0 }, px);
    }

    [Fact]
    public void DecodesShortZeroRun()
    {
        // 0x00 0x05 -> five transparent pixels on one row of six, then one colour pixel.
        byte[] data = { 0x00, 0x05, 0x07, 0x00, 0x00 };
        Assert.True(PgsRleDecoder.TryDecode(data, 6, 1, out var px, out _));
        Assert.Equal(new byte[] { 0, 0, 0, 0, 0, 7 }, px);
    }

    [Fact]
    public void DecodesLongZeroRun()
    {
        // 0x00 0x40 0x50 -> 80 zero pixels; object is 80x1.
        byte[] data = { 0x00, 0x40, 0x50, 0x00, 0x00 };
        Assert.True(PgsRleDecoder.TryDecode(data, 80, 1, out var px, out _));
        Assert.All(px, b => Assert.Equal(0, b));
    }

    [Fact]
    public void DecodesShortColourRun()
    {
        // 0x00 0x85 0x09 -> run of 5 pixels of colour 9; then end of line.
        byte[] data = { 0x00, 0x85, 0x09, 0x00, 0x00 };
        Assert.True(PgsRleDecoder.TryDecode(data, 5, 1, out var px, out _));
        Assert.All(px, b => Assert.Equal(9, b));
    }

    [Fact]
    public void DecodesLongColourRun()
    {
        // 0x00 0xC0 0x64 0x0A -> 100 pixels of colour 10.
        byte[] data = { 0x00, 0xC0, 0x64, 0x0A, 0x00, 0x00 };
        Assert.True(PgsRleDecoder.TryDecode(data, 100, 1, out var px, out _));
        Assert.All(px, b => Assert.Equal(10, b));
    }

    [Fact]
    public void DecodesMultipleRows()
    {
        byte[] data = { 0x05, 0x00, 0x00, 0x06, 0x00, 0x00 };
        Assert.True(PgsRleDecoder.TryDecode(data, 1, 2, out var px, out _));
        Assert.Equal(new byte[] { 5, 6 }, px);
    }

    [Fact]
    public void ReportsTruncatedRun()
    {
        byte[] data = { 0x00, 0x40 };   // long zero run with no length byte
        Assert.False(PgsRleDecoder.TryDecode(data, 8, 2, out _, out var error));
        Assert.NotNull(error);
    }

    [Fact]
    public void RejectsZeroSizedObject()
    {
        Assert.False(PgsRleDecoder.TryDecode(new byte[] { 1 }, 0, 1, out _, out var error));
        Assert.NotNull(error);
    }
}
