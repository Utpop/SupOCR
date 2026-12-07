using SupOCR.Pgs;
using Xunit;

namespace SupOCR.Pgs.Tests;

public class PaletteTests
{
    [Fact]
    public void ParsesEntries()
    {
        // id=3, ver=0, entry 2 = white (Y=235, Cr=128, Cb=128, A=255)
        byte[] pds = { 0x03, 0x00, 0x02, 235, 128, 128, 255 };
        var pal = PgsPalette.Parse(pds);
        Assert.NotNull(pal);
        Assert.Equal(3, pal!.PaletteId);
        Assert.True(pal.TryGet(2, out var e));
        Assert.Equal(255, e.R);
        Assert.Equal(255, e.G);
        Assert.Equal(255, e.B);
        Assert.Equal(255, e.A);
    }

    [Fact]
    public void ExpandsStudioRangeLuma()
    {
        // Y=16 is black in studio range, Y=235 is white.
        var black = PgsPalette.YCbCrToRgba(16, 128, 128, 255);
        Assert.Equal(0, black.R);

        var white = PgsPalette.YCbCrToRgba(235, 128, 128, 255);
        Assert.Equal(255, white.R);
    }

    [Fact]
    public void KeepsAlphaAsStored()
    {
        var e = PgsPalette.YCbCrToRgba(235, 128, 128, 7);
        Assert.Equal(7, e.A);
    }

    [Fact]
    public void UnknownEntryIsNotInvented()
    {
        var pal = PgsPalette.Parse(new byte[] { 0, 0, 5, 235, 128, 128, 255 })!;
        Assert.False(pal.TryGet(6, out _));
    }

    [Fact]
    public void ShortPayloadReturnsNull()
    {
        Assert.Null(PgsPalette.Parse(new byte[] { 0 }));
    }
}
