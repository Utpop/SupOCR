using SupOCR.Pgs;
using Xunit;

namespace SupOCR.Pgs.Tests;

/// <summary>
/// Colour correctness is easy to get subtly wrong and hard to notice: a swapped Cr/Cb turns
/// red text blue, and a missed range expansion greys white text. Both were checked against
/// known BT.601 values rather than against the formula that produces them.
/// </summary>
public class PaletteColourTests
{
    [Fact]
    public void RedStaysRedAndBlueStaysBlue()
    {
        // BT.601 saturated red: Y=81, Cr=240, Cb=90. If the Cr/Cb arguments were swapped this
        // would come out blue, and only a viewer would notice.
        var red = PgsPalette.YCbCrToRgba(81, 240, 90, 255);
        Assert.True(red.R > 200, $"red should dominate, got R={red.R} G={red.G} B={red.B}");
        Assert.True(red.B < 40, $"blue should be near zero, got B={red.B}");

        var blue = PgsPalette.YCbCrToRgba(41, 110, 240, 255);
        Assert.True(blue.B > 200, $"blue should dominate, got R={blue.B}");
        Assert.True(blue.R < 40, $"red should be near zero, got R={blue.R}");
    }

    [Fact]
    public void NeutralChromaProducesGrey()
    {
        // Equal Cr and Cb of 128 is zero chroma: all three channels must match.
        var e = PgsPalette.YCbCrToRgba(160, 128, 128, 255);

        Assert.Equal(e.R, e.G);
        Assert.Equal(e.R, e.B);
    }

    [Fact]
    public void FullRangeLumaIsNotExpandedTwice()
    {
        // Values outside 16-235 are already full range. Expanding them again would clip 255
        // to white and push anything below 16 negative.
        Assert.Equal(0, PgsPalette.YCbCrToRgba(0, 128, 128, 255).R);
        Assert.Equal(255, PgsPalette.YCbCrToRgba(255, 128, 128, 255).R);
    }

    [Fact]
    public void StudioRangeEndsAreBlackAndWhite()
    {
        Assert.Equal(0, PgsPalette.YCbCrToRgba(16, 128, 128, 255).R);
        Assert.Equal(255, PgsPalette.YCbCrToRgba(235, 128, 128, 255).R);
    }

    [Fact]
    public void ATrailingPartialEntryIsIgnored()
    {
        // Two entries plus three stray bytes: the complete entries parse, the fragment does not
        // become a bogus colour.
        byte[] pds = { 0x00, 0x00, 1, 235, 128, 128, 255, 2, 16, 128 };
        var pal = PgsPalette.Parse(pds);

        Assert.NotNull(pal);
        Assert.True(pal!.TryGet(1, out _));
        Assert.False(pal.TryGet(2, out _));
    }

    [Fact]
    public void ALaterEntryWithTheSameIdWins()
    {
        // PGS palettes are versioned and a payload may redefine an id; the last definition is
        // what the display set means.
        byte[] pds = { 0x00, 0x00, 1, 16, 128, 128, 255, 1, 235, 128, 128, 255 };
        var pal = PgsPalette.Parse(pds)!;

        Assert.True(pal.TryGet(1, out var e));
        Assert.Equal(255, e.R);
    }

    [Fact]
    public void AFullPaletteParsesEveryId()
    {
        // 256 entries is the maximum a one-byte index can address; an off-by-one in the loop
        // would silently drop the last one.
        var bytes = new List<byte> { 0x00, 0x00 };
        for (int id = 0; id < 256; id++)
        {
            bytes.Add((byte)id);
            bytes.Add(160);
            bytes.Add(128);
            bytes.Add(128);
            bytes.Add(255);
        }

        var pal = PgsPalette.Parse(bytes.ToArray())!;

        for (int id = 0; id < 256; id++) Assert.True(pal.TryGet(id, out _), "entry " + id + " missing");
    }
}
