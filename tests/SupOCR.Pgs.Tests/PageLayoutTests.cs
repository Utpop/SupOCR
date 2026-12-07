using SupOCR.Domain;
using SupOCR.Rendering;
using Xunit;

namespace SupOCR.Pgs.Tests;

/// <summary>
/// Guards the page layout contract. The label column is the load-bearing part of the
/// OCR mapping, so these tests pin the geometry that a live model depends on.
/// </summary>
public class PageLayoutTests
{
    private static RegionCrop Crop(string eventId, int width, int height, int glyphHeight, int seed)
    {
        var image = new RgbaImage(width, height);
        // Draw a simple bar block so the crop has ink and a measurable ink profile.
        // Set one column per seed bit so every fixture is a distinct bitmap; a periodic
        // pattern would legitimately collapse under bitmap deduplication.
        for (int y = 0; y < glyphHeight && y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                if ((x >> 3) == seed) continue;
                if (((seed >> (x % 8)) & 1) == 0 && y < 2) continue;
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
                // Production derives this from the pixels, so identical bitmaps must
                // produce identical hashes; hand-written hashes would hide a real bug.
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
    public void LabelColumnNeverOverlapsText()
    {
        var options = new PageLayoutOptions();

        // Mirrors DrawLabel: cell = max(4, size / 7); four glyphs advance 6*cell each,
        // and the last glyph's ink ends 5*cell past its own origin.
        int cell = Math.Max(4, options.LabelGlyphSize / 7);
        int labelEnd = 8 + 3 * 6 * cell + 5 * cell;
        int textOrigin = options.LabelColumnWidth + options.LabelGap;

        Assert.True(textOrigin > labelEnd,
            $"label ends at {labelEnd} but text starts at {textOrigin}");
    }

    [Fact]
    public void LabelStaysInsideItsColumn()
    {
        var options = new PageLayoutOptions();
        int cell = Math.Max(4, options.LabelGlyphSize / 7);
        int labelEnd = 8 + 3 * 6 * cell + 5 * cell;

        Assert.True(labelEnd <= options.LabelColumnWidth,
            $"label ends at {labelEnd}, column is {options.LabelColumnWidth}");
    }

    [Fact]
    public void PagePacksSlotsAndKeepsLabelsSequential()
    {
        var options = new PageLayoutOptions();
        var crops = Enumerable.Range(0, 30)
            .Select(i => Crop("e" + i, 600, 60, 60, i))
            .ToList();

        var pages = PageComposer.Compose(crops, options, ".test-pages", "pages", out var aliases);

        Assert.NotEmpty(pages);
        Assert.All(pages, p => Assert.True(p.Page.Slots.Count <= options.MaxSlots));

        foreach (var page in pages)
        {
            var labels = page.Page.Slots.Select(s => s.Label).ToList();
            var expected = Enumerable.Range(1, labels.Count).Select(n => "#" + n.ToString("000")).ToList();
            Assert.Equal(expected, labels);
        }

        // Every event appears exactly once across the pages.
        var events = pages.SelectMany(p => p.Page.Slots).Select(s => s.EventId).ToList();
        Assert.Equal(crops.Count, events.Count);
        Assert.Equal(crops.Count, events.Distinct().Count());
        Assert.Empty(aliases);
    }

    [Fact]
    public void TextRectStartsPastLabelColumn()
    {
        var options = new PageLayoutOptions();
        var crops = new List<RegionCrop> { Crop("e1", 600, 60, 60, 1) };

        var page = PageComposer.Compose(crops, options, ".test-pages", "pages", out _).Single();
        var slot = page.Page.Slots.Single();

        Assert.Equal(options.LabelColumnWidth + options.LabelGap, slot.TextRect.X);
    }

    [Fact]
    public void DuplicateBitmapsShareOneSlotAndReportAliases()
    {
        var options = new PageLayoutOptions();
        var a = Crop("e1", 600, 60, 60, 7);
        var b = Crop("e2", 600, 60, 60, 7);   // identical pixels, different event

        var pages = PageComposer.Compose(new[] { a, b }, options, ".test-pages", "pages", out var aliases);

        Assert.Single(pages.Single().Page.Slots);
        Assert.Single(aliases);
    }

    [Fact]
    public void LayoutKeyChangesWithGlyphSize()
    {
        var a = new PageLayoutOptions();
        var b = new PageLayoutOptions { LabelGlyphSize = 32 };

        Assert.NotEqual(a.CacheKey(), b.CacheKey());
    }

    [Fact]
    public void PageHashChangesWithLayoutVersion()
    {
        var a = new PageLayoutOptions();
        var b = new PageLayoutOptions { LayoutVersion = a.LayoutVersion + 1 };

        Assert.NotEqual(a.CacheKey(), b.CacheKey());
    }
}
