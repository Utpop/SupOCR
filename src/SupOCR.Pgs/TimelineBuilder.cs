using System.Security.Cryptography;
using SupOCR.Domain;

namespace SupOCR.Pgs;

/// <summary>
/// Turns an ordered display-set list into SubtitleEvents.
///
/// Rules enforced here:
///   * an empty composition (clear screen) closes the previous event;
///   * a non-empty composition closes the previous event and opens a new one;
///   * the final event is closed at end-of-stream unless a clear screen already did it;
///   * events are never merged, so a repeated image yields repeated events.
/// </summary>
public static class TimelineBuilder
{
    public static List<SubtitleEvent> Build(
        IReadOnlyList<DisplaySet> sets,
        int videoWidth,
        int videoHeight,
        double frameRate,
        int maxEvents,
        List<string> warnings)
    {
        var events = new List<SubtitleEvent>();
        var ordered = sets.OrderBy(s => s.Pts).ThenBy(s => s.Composition.SourceOrder).ToList();

        for (int i = 0; i < ordered.Count && events.Count < maxEvents; i++)
        {
            var set = ordered[i];
            if (set.IsEmpty) continue;

            long endPts;
            var source = EndTimeSource.Inferred;

            // The event ends when the next display set that actually changes the screen appears.
            int j = i + 1;
            while (j < ordered.Count)
            {
                var next = ordered[j];
                if (next.Pts > set.Pts) { endPts = next.Pts; source = next.IsEmpty ? EndTimeSource.ClearedByEmptyComposition : EndTimeSource.SupersededByPts; goto decided; }
                j++;
            }

            // No successor: bound by a conservative default and flag it.
            long maxFrames = (long)Math.Round(10.0 * frameRate);
            endPts = set.Pts + Math.Max(maxFrames, (long)(frameRate * 1));
            source = EndTimeSource.Inferred;
            warnings.Add($"Event at PTS {set.Pts} has no closing display set; end inferred (+{maxFrames} frames).");

        decided:
            if (endPts <= set.Pts)
            {
                endPts = set.Pts + (long)Math.Round(frameRate);
                source = EndTimeSource.Inferred;
            }

            events.Add(new SubtitleEvent
            {
                EventId = MakeEventId(set),
                StartPts = set.Pts,
                EndPts = endPts,
                EndTimeSource = source,
                CompositionNumber = set.Composition.CompositionNumber,
                SourceOrder = events.Count,
                State = set.Composition.State,
                ObjectCount = set.Composition.Objects.Count,
                VideoWidth = videoWidth,
                VideoHeight = videoHeight,
            });
        }

        if (events.Count >= maxEvents)
        {
            warnings.Add($"Event list truncated at {maxEvents}.");
        }

        return events;
    }

    /// <summary>
    /// Deterministic id: the same file parsed twice yields the same ids, and an id never
    /// depends on discovery order or a random value.
    /// </summary>
    private static string MakeEventId(DisplaySet set)
    {
        Span<byte> buf = stackalloc byte[16];
        BitConverter.TryWriteBytes(buf, set.Pts);
        BitConverter.TryWriteBytes(buf[8..], set.Composition.CompositionNumber);
        var hash = SHA256.HashData(buf);
        return Convert.ToHexString(hash.AsSpan(0, 8)).ToLowerInvariant();
    }
}
