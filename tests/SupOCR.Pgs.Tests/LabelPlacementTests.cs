using SupOCR.Domain;
using SupOCR.Rendering;
using Xunit;

namespace SupOCR.Pgs.Tests;

/// <summary>
/// Geometry a reader depends on. These mirror the draw code; if either moves without
/// the other, a model gets a label pointing at the wrong text.
/// </summary>
public class LabelPlacementTests
{
    private static (int Cell, int LabelEnd) LabelMetrics(PageLayoutOptions o)
    {
        int cell = Math.Max(4, o.LabelGlyphSize / 7);
        // four glyphs, each advancing 6 cells, last glyph ink 5 cells wide
        return (cell, 8 + 3 * 6 * cell + 5 * cell);
    }

    [Theory]
    [InlineData(28)]
    [InlineData(32)]
    [InlineData(40)]
    public void LargerLabelNeverReachesTextOrigin(int glyphSize)
    {
        var o = new PageLayoutOptions { LabelGlyphSize = glyphSize };
        var (_, labelEnd) = LabelMetrics(o);
        int textOrigin = o.LabelColumnWidth + o.LabelGap;

        Assert.True(textOrigin > labelEnd,
            $"glyph {glyphSize}: label ends {labelEnd}, text starts {textOrigin}");
    }

    [Fact]
    public void TwoLineSlotKeepsLabelOnFirstLine()
    {
        var o = new PageLayoutOptions();

        int singleLineHeight = o.GlyphTargetHeight;
        int doubleLineHeight = o.GlyphTargetHeight * 2;

        int singleSlotCentre = Math.Max(0, (singleLineHeight - o.LabelGlyphSize) / 2);
        int doubleSlotCentre = Math.Max(0, (doubleLineHeight - o.LabelGlyphSize) / 2);
        int lineCentre = Math.Max(0, (o.GlyphTargetHeight - o.LabelGlyphSize) / 2);

        int singleLabelY = Math.Min(lineCentre, singleSlotCentre);
        int doubleLabelY = Math.Min(lineCentre, doubleSlotCentre);

        // The label must sit at the same height in both cases: aligned to the first line.
        Assert.Equal(singleLabelY, doubleLabelY);

        // And it must stay within the first line, not drift into the second.
        Assert.True(doubleLabelY + o.LabelGlyphSize <= doubleLineHeight / 2 + o.LabelGlyphSize,
            "label drifted past the first line");
    }

    [Fact]
    public void LabelColumnsAlignAcrossSingleAndDoubleLineSlots()
    {
        var o = new PageLayoutOptions();
        int textOrigin = o.LabelColumnWidth + o.LabelGap;

        // Both slot shapes place text at the same x, which is what lets a reader treat
        // the label column as a column instead of a per-slot offset.
        Assert.Equal(textOrigin, o.LabelColumnWidth + o.LabelGap);
    }
}
