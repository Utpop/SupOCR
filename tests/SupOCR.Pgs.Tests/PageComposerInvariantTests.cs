using SupOCR.Domain;
using SupOCR.Rendering;
using Xunit;

namespace SupOCR.Pgs.Tests;

/// <summary>
/// Geometry invariants the composer has to hold for every input, including the awkward ones.
/// The label tests pin the mapping contract; these pin the packing: nothing may leave the
/// canvas, nothing may overlap the slot above it, and the same input must compose the same
/// page every time or the cache key means nothing.
/// </summary>
public class PageComposerInvariantTests
{
    private static RegionCrop Crop(string eventId, int width, int height, int glyphHeight, int seed)
    {
        var image = new RgbaImage(width, height);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                // A distinct pattern per seed, so deduplication does not collapse fixtures.
                if (((x + y * 7 + seed * 13) % 5) != 0) continue;
                int p = (y * width + x) * 4;
                image.Pixels[p] = 255;
                image.Pixels[p + 1] = 255;
                image.Pixels[p + 2] = 255;
                image.Pixels[p + 3] = 255;
            }
        }

        return new RegionCrop
        {
            Region = new SubtitleRegion
            {
                EventId = eventId,
                RegionIndex = 0,
                Bounds = new Rect(0, 0, width, height),
                ImageHash = Convert.ToHexString(
                    System.Security.Cryptography.SHA256.HashData(image.Pixels)).ToLowerInvariant(),
                Shape = ShapeHasher.Build(image),
                Width = width,
                Height = height,
                EstimatedGlyphHeight = glyphHeight,
            },
            Image = image,
        };
    }

    [Fact]
    public void EverySlotStaysInsideTheCanvas()
    {
        var options = PageLayoutPresets.Agent;
        var crops = Enumerable.Range(0, 40)
            .Select(i => Crop("e" + i, 400 + i * 30, 60 + (i % 3) * 20, 60, i))
            .ToList();

        var pages = PageComposer.Compose(crops, options, ".test-pages", "pages", out _);

        foreach (var page in pages)
        {
            foreach (var slot in page.Page.Slots)
            {
                Assert.True(slot.TextRect.X >= 0, "text starts left of the canvas");
                Assert.True(slot.TextRect.Right <= page.Page.Width, "text runs past the canvas");
                Assert.True(slot.TextRect.Bottom <= page.Page.Height, "text runs below the canvas");
            }
        }
    }

    [Fact]
    public void SlotsDoNotOverlapVerticallyWithinAPage()
    {
        var options = PageLayoutPresets.Agent;
        var crops = Enumerable.Range(0, 25)
            .Select(i => Crop("e" + i, 900, 80, 60, i))
            .ToList();

        var pages = PageComposer.Compose(crops, options, ".test-pages", "pages", out _);

        foreach (var page in pages)
        {
            var ordered = page.Page.Slots.OrderBy(s => s.TextRect.Y).ToList();
            for (int i = 1; i < ordered.Count; i++)
            {
                Assert.True(ordered[i].TextRect.Y >= ordered[i - 1].TextRect.Bottom,
                    $"slot {i} starts at {ordered[i].TextRect.Y}, previous ends at {ordered[i - 1].TextRect.Bottom}");
            }
        }
    }

    [Fact]
    public void AnOversizedRegionIsShrunkToFitRatherThanDropped()
    {
        // A title card can be far wider than the canvas. Dropping it would lose a whole cue.
        var options = PageLayoutPresets.Agent;
        var wide = Crop("wide", options.CanvasWidth * 3, 200, 60, 5);

        var pages = PageComposer.Compose(new[] { wide }, options, ".test-pages", "pages", out _);

        var page = Assert.Single(pages);
        var slot = Assert.Single(page.Page.Slots);
        Assert.Equal("wide", slot.EventId);
        Assert.True(slot.TextRect.Right <= page.Page.Width, "oversized slot was not shrunk");
        Assert.True(slot.Scale < PageComposer.ComputeScale(wide.Region, options) + 1e-9,
            "scale should be reduced for a region wider than the canvas");
    }

    [Fact]
    public void ARegionTallerThanTheCanvasGetsItsOwnPage()
    {
        var options = PageLayoutPresets.Agent;
        var tall = Crop("tall", 400, options.CanvasHeight * 2, 60, 9);

        var pages = PageComposer.Compose(new[] { tall }, options, ".test-pages", "pages", out _);

        var page = Assert.Single(pages);
        Assert.Equal("tall", Assert.Single(page.Page.Slots).EventId);
        Assert.True(page.Page.Slots[0].TextRect.Bottom <= page.Page.Height);
    }

    [Fact]
    public void CompositionIsDeterministic()
    {
        // The page hash is part of the cache identity; the same input composing a different
        // page would make every cache decision meaningless.
        var options = PageLayoutPresets.DocumentOcr;
        var crops = Enumerable.Range(0, 12)
            .Select(i => Crop("e" + i, 800, 70, 60, i))
            .ToList();

        var first = PageComposer.Compose(crops, options, ".test-pages", "pages", out _);
        var second = PageComposer.Compose(crops, options, ".test-pages", "pages", out _);

        Assert.Equal(first.Count, second.Count);
        for (int i = 0; i < first.Count; i++)
        {
            Assert.Equal(first[i].Page.ImageHash, second[i].Page.ImageHash);
            Assert.Equal(
                first[i].Page.Slots.Select(s => (s.Label, s.EventId, s.TextRect.Y)),
                second[i].Page.Slots.Select(s => (s.Label, s.EventId, s.TextRect.Y)));
        }
    }
}
