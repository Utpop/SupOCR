using SupOCR.Domain;
using Xunit;

namespace SupOCR.Pgs.Tests;

public class EventMergerTests
{
    private static SubtitleEvent Event(long start, long end, int order = 0) => new()
    {
        EventId = $"e{start}",
        StartPts = start,
        EndPts = end,
        CompositionNumber = order,
        SourceOrder = order,
        State = CompositionState.Normal,
        VideoWidth = 1920,
        VideoHeight = 1080,
    };

    private static ShapeSignature Shape(SupOCR.Rendering.RgbaImage img)
        => SupOCR.Rendering.ShapeHasher.Build(img);

    private static SupOCR.Rendering.RgbaImage Box(int w, int h, int filled)
    {
        var img = new SupOCR.Rendering.RgbaImage(w, h);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < Math.Min(filled, w); x++)
                img.Pixels[(y * w + x) * 4 + 3] = 255;
        return img;
    }

    private static SubtitleRegion Region(ShapeSignature shape, int index = 0) => new()
    {
        EventId = "x",
        RegionIndex = index,
        Bounds = default,
        ImageHash = "h",
        Shape = shape,
        Width = 10,
        Height = 10,
    };

    [Fact]
    public void MergesConsecutiveIdenticalFrames()
    {
        var shape = Shape(Box(60, 30, 40));
        var events = new[] { Event(0, 90000, 0), Event(90000, 180000, 1), Event(180000, 450000, 2) };
        var regions = events.ToDictionary(
            e => e.EventId,
            e => new List<SubtitleRegion> { Region(shape) });

        var merged = EventMerger.Merge(events, regions, out var away);

        Assert.Single(merged);
        Assert.Equal(2, away);
        Assert.Equal(0, merged[0].Primary.StartPts);
        Assert.Equal(450000, merged[0].Primary.EndPts);
        Assert.Equal(3, merged[0].Sources.Count);
    }

    [Fact]
    public void KeepsDifferentTextApart()
    {
        var wide = Shape(Box(60, 30, 55));
        var narrow = Shape(Box(60, 30, 10));
        var events = new[] { Event(0, 90000, 0), Event(90000, 180000, 1) };
        var regions = new Dictionary<string, List<SubtitleRegion>>
        {
            ["e0"] = new() { Region(wide) },
            ["e90000"] = new() { Region(narrow) },
        };

        var merged = EventMerger.Merge(events, regions, out _);
        Assert.Equal(2, merged.Count);
    }

    [Fact]
    public void DoesNotMergeRepeatedTextSeparatedByAnotherLine()
    {
        var a = Shape(Box(60, 30, 50));
        var b = Shape(Box(60, 30, 8));
        var events = new[] { Event(0, 90000, 0), Event(90000, 180000, 1), Event(180000, 270000, 2) };
        var regions = new Dictionary<string, List<SubtitleRegion>>
        {
            ["e0"] = new() { Region(a) },
            ["e90000"] = new() { Region(b) },
            ["e180000"] = new() { Region(a) },
        };

        var merged = EventMerger.Merge(events, regions, out _);
        Assert.Equal(3, merged.Count);
    }

    [Fact]
    public void AbsorbsTransientFrameIntoPreviousCue()
    {
        var a = Shape(Box(60, 30, 50));
        var b = Shape(Box(60, 30, 8));
        // 0-1s real line, 1.0-1.1s flash, then 1.1-3s the next line.
        var events = new[] { Event(0, 9000, 0), Event(9000, 9900, 1), Event(9900, 27000, 2) };
        var regions = new Dictionary<string, List<SubtitleRegion>>
        {
            ["e0"] = new() { Region(a) },
            ["e9000"] = new() { Region(b) },
            ["e9900"] = new() { Region(b) },
        };

        var merged = EventMerger.Merge(events, regions, out _);

        // The 0.1s event is a transition, so it does not become its own cue.
        Assert.DoesNotContain(merged, m => m.Primary.EndPts - m.Primary.StartPts == 900);
        Assert.All(merged, m => Assert.True(m.Primary.EndPts - m.Primary.StartPts >= EventMerger.TransientThresholdPts));
    }

    [Fact]
    public void SimilarityToleranceAcceptsEdgeDrift()
    {
        var a = Box(60, 30, 30);
        var drifted = Box(60, 30, 31);
        var sa = ShapeHasherRef(a);
        var sb = ShapeHasherRef(drifted);
        Assert.True(sa.Similarity(sb) >= EventMerger.SimilarityThreshold);
    }

    [Fact]
    public void SimilarityRejectsDifferentShapes()
    {
        var sa = ShapeHasherRef(Box(60, 30, 10));
        var sb = ShapeHasherRef(Box(60, 30, 55));
        Assert.True(sa.Similarity(sb) < EventMerger.SimilarityThreshold);
    }

    private static ShapeSignature ShapeHasherRef(SupOCR.Rendering.RgbaImage img)
        => SupOCR.Rendering.ShapeHasher.Build(img);
}
