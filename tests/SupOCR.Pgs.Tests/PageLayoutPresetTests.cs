using SupOCR.Rendering;
using Xunit;

namespace SupOCR.Pgs.Tests;

public class PageLayoutPresetTests
{
    [Theory]
    [InlineData("agent", 12)]
    [InlineData("Agent", 12)]
    [InlineData("document", 40)]
    [InlineData("compact", 8)]
    public void NameResolvesToTheExpectedSlotCount(string name, int slots)
    {
        var layout = PageLayoutPresets.FromName(name);
        Assert.NotNull(layout);
        Assert.Equal(slots, layout!.MaxSlots);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("nope")]
    public void UnknownNameResolvesToNothing(string? name)
    {
        // Callers turn this into a refusal. Guessing a preset would bake the wrong slot
        // count into the page images, which cannot be changed without recomposing them.
        Assert.Null(PageLayoutPresets.FromName(name));
    }

    [Fact]
    public void EveryPresetIsDistinctInItsCacheKey()
    {
        var keys = new[]
        {
            PageLayoutPresets.Agent.CacheKey(),
            PageLayoutPresets.DocumentOcr.CacheKey(),
            PageLayoutPresets.Compact.CacheKey(),
        };

        Assert.Equal(3, keys.Distinct().Count());
    }

    [Fact]
    public void ForSlotsPicksThePresetTheEngineAskedFor()
    {
        Assert.Equal(40, PageLayoutPresets.ForSlots(40).MaxSlots);
        Assert.Equal(12, PageLayoutPresets.ForSlots(12).MaxSlots);
        Assert.Equal(8, PageLayoutPresets.ForSlots(8).MaxSlots);
    }

    [Fact]
    public void CompactFitsItsSlotCountOnTheCanvas()
    {
        // A preset whose slots cannot fit is a silent under-fill: the composer would emit
        // pages with fewer slots than the name promises.
        foreach (var layout in new[] { PageLayoutPresets.Agent, PageLayoutPresets.Compact, PageLayoutPresets.DocumentOcr })
        {
            int perSlot = layout.GlyphTargetHeight + layout.PaddingTop + layout.PaddingBottom + layout.SeparatorThickness;
            Assert.True(layout.MaxSlots * perSlot <= layout.CanvasHeight,
                $"{layout.MaxSlots} slots do not fit in {layout.CanvasHeight} px");
        }
    }
}
