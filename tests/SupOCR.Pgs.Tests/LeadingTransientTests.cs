using SupOCR.Domain;
using Xunit;

namespace SupOCR.Pgs.Tests;

public class LeadingTransientTests
{
    /// <summary>
    /// A signature built from a real pixel grid, with the ink in a quadrant chosen by
    /// <paramref name="seed"/>. Different seeds share no blocks at all, which is what
    /// "different text" means to a block-overlap comparison; a fixture whose shapes are
    /// nearly identical would let the first pass merge the events this test is about.
    /// </summary>
    private static ShapeSignature Shape(byte seed)
    {
        var img = new SupOCR.Rendering.RgbaImage(80, 80);
        int originX = (seed % 2) * 40;
        int originY = (seed / 2 % 2) * 40;

        for (int y = originY; y < originY + 36; y++)
        {
            for (int x = originX; x < originX + 36; x++)
            {
                int p = (y * img.Width + x) * 4;
                img.Pixels[p] = 255;
                img.Pixels[p + 1] = 255;
                img.Pixels[p + 2] = 255;
                img.Pixels[p + 3] = 255;
            }
        }

        return SupOCR.Rendering.ShapeHasher.Build(img);
    }

    private static SubtitleEvent Event(string id, long start, long end, int order) => new()
    {
        EventId = id,
        StartPts = start,
        EndPts = end,
        SourceOrder = order,
        CompositionNumber = order,
        State = CompositionState.Normal,
        VideoWidth = 1920,
        VideoHeight = 1080,
    };

    [Fact]
    public void ALeadingFragmentHandsItsStartToTheCueAfterIt()
    {
        // The first display set of a film is often one fade step: 40 ms of the first line.
        // Dropping it would delete the first thing the film says.
        var a = Event("a", 0, 3_600, 0);
        var b = Event("b", 3_600, 90_000, 1);

        var regions = new Dictionary<string, List<SubtitleRegion>>
        {
            ["a"] = new() { Region("a", 0, Shape(0)) },
            ["b"] = new() { Region("b", 1, Shape(1)) },
        };

        var merged = EventMerger.Merge(new[] { a, b }, regions, out _);

        // The fragment is absorbed, so only the real cue survives -- with the fragment's start.
        var single = Assert.Single(merged);
        Assert.Equal("b", single.Primary.EventId);
        Assert.Equal(0, single.Primary.StartPts);
    }

    [Fact]
    public void AWholeLeadingRunOfFadeStepsCollapsesIntoTheFirstRealCue()
    {
        // The 海上花 opening is three short steps before the first full-length cue. Handling
        // one step at a time left the second step short, which produced a 0.12 s cue at the
        // very start of the film.
        var steps = new[]
        {
            Event("s1", 0, 2_000, 0),
            Event("s2", 2_000, 4_000, 1),
            Event("s3", 4_000, 6_000, 2),
            Event("real", 6_000, 90_000, 3),
        };

        var regions = new Dictionary<string, List<SubtitleRegion>>
        {
            ["s1"] = new() { Region("s1", 0, Shape(0)) },
            ["s2"] = new() { Region("s2", 1, Shape(1)) },
            ["s3"] = new() { Region("s3", 2, Shape(2)) },
            ["real"] = new() { Region("real", 3, Shape(3)) },
        };

        var merged = EventMerger.Merge(steps, regions, out int mergedAway);

        var single = Assert.Single(merged);
        Assert.Equal("real", single.Primary.EventId);
        Assert.Equal(0, single.Primary.StartPts);
        Assert.Equal(90_000, single.Primary.EndPts);
        Assert.Equal(3, mergedAway);
    }

    [Fact]
    public void ALeadingFragmentSeparatedByAGapDoesNotClaimAnEarlierSpot()
    {
        // Two seconds of nothing between the fragment and the next cue means they are not
        // the same subtitle; moving the later start back would claim text that was not there.
        var a = Event("a", 0, 3_600, 0);
        var b = Event("b", 180_000, 270_000, 1);

        var regions = new Dictionary<string, List<SubtitleRegion>>
        {
            ["a"] = new() { Region("a", 0, Shape(0)) },
            ["b"] = new() { Region("b", 1, Shape(1)) },
        };

        var merged = EventMerger.Merge(new[] { a, b }, regions, out _);

        var single = Assert.Single(merged);
        Assert.Equal("b", single.Primary.EventId);
        Assert.Equal(180_000, single.Primary.StartPts);
    }

    [Fact]
    public void AMidFilmFragmentStillExtendsTheCueBeforeIt()
    {
        var a = Event("a", 0, 90_000, 0);
        var b = Event("b", 90_000, 93_600, 1);
        var c = Event("c", 93_600, 180_000, 2);

        var regions = new Dictionary<string, List<SubtitleRegion>>
        {
            ["a"] = new() { Region("a", 0, Shape(0)) },
            ["b"] = new() { Region("b", 1, Shape(1)) },
            ["c"] = new() { Region("c", 2, Shape(2)) },
        };

        var merged = EventMerger.Merge(new[] { a, b, c }, regions, out _);

        Assert.Equal(2, merged.Count);
        Assert.Equal("a", merged[0].Primary.EventId);
        Assert.Equal(93_600, merged[0].Primary.EndPts);
        Assert.Equal("c", merged[1].Primary.EventId);
        Assert.Equal(93_600, merged[1].Primary.StartPts);
    }

    private static SubtitleRegion Region(string eventId, int index, ShapeSignature shape) => new()
    {
        EventId = eventId,
        RegionIndex = index,
        Bounds = new Rect(0, 0, 40, 20),
        ImageHash = "h" + eventId + index,
        Shape = shape,
        Width = 40,
        Height = 20,
        EstimatedGlyphHeight = 16,
    };
}
