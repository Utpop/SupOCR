namespace SupOCR.Domain;

/// <summary>One event after merging, with the events it absorbed.</summary>
public sealed class MergedEvent
{
    public required SubtitleEvent Primary { get; init; }
    public required IReadOnlyList<SubtitleEvent> Sources { get; init; }
    public required IReadOnlyList<ShapeSignature> Shapes { get; init; }
    public required string ImageHash { get; init; }
}

/// <summary>
/// Collapses consecutive frames that show the same text.
///
/// A PGS fade-in emits one display set per step, each a valid composition with a valid
/// timestamp. Treating those as separate subtitles produces cues a few milliseconds long.
/// They are the same subtitle, so they are merged into one event spanning the whole run.
///
/// Matching uses shape <em>similarity</em>, not hash equality: anti-aliased edges drift by
/// a pixel between fade steps, so an exact mask hash would keep them apart. Only
/// consecutive events merge, so a genuinely repeated line separated by another subtitle
/// stays two events.
/// </summary>
public static class EventMerger
{
    /// <summary>Overlap at or above which two frames are considered the same text.</summary>
    public const double SimilarityThreshold = 0.82;

    /// <summary>Longest gap between frames that can still belong to one run.</summary>
    public const long MaxGapPts = 90_000 / 2;

    /// <summary>
    /// An event shorter than this is treated as a transition frame, not a cue. Real
    /// subtitles do not flash for a third of a second; a cross-fade between two lines does.
    /// </summary>
    public const long TransientThresholdPts = 90_000 * 3 / 10;

    public static IReadOnlyList<MergedEvent> Merge(
        IReadOnlyList<SubtitleEvent> events,
        IReadOnlyDictionary<string, List<SubtitleRegion>> regionsByEvent,
        out int mergedAway)
    {
        var ordered = events.OrderBy(e => e.StartPts).ThenBy(e => e.SourceOrder).ToList();
        var result = new List<MergedEvent>();
        var run = new List<SubtitleEvent>();
        var runShapes = new List<IReadOnlyList<ShapeSignature>>();
        int away = 0;

        foreach (var evt in ordered)
        {
            if (!regionsByEvent.TryGetValue(evt.EventId, out var regions) || regions.Count == 0)
            {
                Flush();
                continue;
            }

            var shapes = regions.OrderBy(r => r.RegionIndex).Select(r => r.Shape).ToList();

            bool continues = run.Count > 0
                && evt.StartPts - run[^1].EndPts <= MaxGapPts
                && SameText(runShapes[^1], shapes);

            if (!continues) Flush();

            run.Add(evt);
            runShapes.Add(shapes);
        }

        Flush();

        // Second pass: a very short event squeezed between two neighbours is a cross-fade
        // artefact. Its span belongs to the previous cue, and its text is discarded rather
        // than turned into a stutter of one-frame cues.
        var absorbed = 0;
        var cleaned = new List<MergedEvent>(result.Count);
        foreach (var item in result)
        {
            long span = item.Primary.EndPts - item.Primary.StartPts;

            if (span < TransientThresholdPts && cleaned.Count > 0)
            {
                var prev = cleaned[^1];
                prev.Primary.EndPts = Math.Max(prev.Primary.EndPts, item.Primary.EndPts);
                prev.Primary.EndTimeSource = item.Primary.EndTimeSource;
                absorbed++;
                continue;
            }

            cleaned.Add(item);
        }

        mergedAway = away + absorbed;
        return cleaned;

        void Flush()
        {
            if (run.Count == 0) return;

            var first = run[0];
            var last = run[^1];
            if (run.Count > 1) away += run.Count - 1;

            result.Add(new MergedEvent
            {
                Primary = new SubtitleEvent
                {
                    EventId = first.EventId,
                    StartPts = first.StartPts,
                    EndPts = last.EndPts,
                    EndTimeSource = last.EndTimeSource,
                    CompositionNumber = first.CompositionNumber,
                    SourceOrder = first.SourceOrder,
                    State = first.State,
                    ObjectCount = first.ObjectCount,
                    VideoWidth = first.VideoWidth,
                    VideoHeight = first.VideoHeight,
                    Bounds = first.Bounds,
                    ImageHash = first.ImageHash,
                    Status = first.Status,
                    StatusDetail = first.StatusDetail,
                },
                Sources = run.ToList(),
                Shapes = runShapes[^1],
                ImageHash = first.ImageHash ?? string.Empty,
            });

            run.Clear();
            runShapes.Clear();
        }
    }

    /// <summary>Same region count and every region similar enough to its counterpart.</summary>
    public static bool SameText(IReadOnlyList<ShapeSignature> a, IReadOnlyList<ShapeSignature> b)
    {
        if (a.Count != b.Count) return false;
        if (a.Count == 0) return false;

        for (int i = 0; i < a.Count; i++)
        {
            if (a[i].Similarity(b[i]) < SimilarityThreshold) return false;
        }
        return true;
    }
}
