using SupOCR.Domain;

namespace SupOCR.Application;

public enum PageState
{
    Pending,
    Leased,
    Submitted,
    Failed,
}

public sealed class PageSlot
{
    public required string Label { get; init; }
    public required string EventId { get; init; }
    public required int RegionIndex { get; init; }
    public required string ImageHash { get; init; }

    /// <summary>
    /// Vertical extent of this slot's text on the page, in page pixels.
    ///
    /// A layout-aware engine answers with boxes instead of echoing labels, and a box is
    /// only usable if we know where the page's slots were. Zero means the geometry was
    /// never recorded, which is how a task written by an older build looks.
    /// </summary>
    public int TopPx { get; init; }
    public int BottomPx { get; init; }

    /// <summary>
    /// Lines of text this slot's own picture holds, measured from its ink at composition time.
    ///
    /// Zero means the geometry was never recorded, which is how a task written by an older
    /// build looks. A stored reading with more lines than the picture has bands did not come
    /// from that picture, and saying so at submit time is the only point where the mismatch is
    /// still cheap to fix.
    /// </summary>
    public int InkBands { get; init; }
}

public sealed class PageRecord
{
    public required int PageNumber { get; init; }
    public required string ImagePath { get; init; }
    public required string ImageHash { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required List<PageSlot> Slots { get; init; }
    public PageState State { get; set; } = PageState.Pending;
    public DateTimeOffset? LeaseExpiresAt { get; set; }
    public string? LeaseOwner { get; set; }
}

/// <summary>One event as stored on disk. Separate from <see cref="ReviewItem"/> so the
/// review model can grow without rewriting old task files.</summary>
public sealed class EventRecord
{
    public required string EventId { get; init; }
    public required long StartPts { get; init; }
    public required long EndPts { get; init; }
    public required int SourceOrder { get; init; }
    public required int VideoWidth { get; init; }
    public required int VideoHeight { get; init; }

    /// <summary>Region crop path relative to the task directory, for the review image pane.</summary>
    public string? CropPath { get; init; }
    public int CropWidth { get; init; }
    public int CropHeight { get; init; }
}

public sealed class OcrRecord
{
    public required string EventId { get; init; }
    public required string Text { get; init; }
    public required int PageNumber { get; init; }
    public required string Label { get; init; }
    public required string EngineName { get; init; }
    public string? ModelName { get; init; }
    public string? Uncertain { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// Which visual block of the event this text came from.
    ///
    /// One event can hold a top note and a bottom line as two separate objects. They are
    /// split so OCR sees them separately, and keying storage by event id alone made the
    /// second block overwrite the first -- the subtitle silently lost a line.
    /// </summary>
    public int RegionIndex { get; init; }

    /// <summary>
    /// Storage key: event plus region. Region 0 keeps the plain event id so a task written
    /// before regions were keyed still loads and its single-block rows still match.
    /// </summary>
    public static string Key(string eventId, int regionIndex)
        => regionIndex <= 0 ? eventId : eventId + "^" + regionIndex;

    public static string KeyOf(OcrRecord record) => Key(record.EventId, record.RegionIndex);
}

public sealed class SuggestionRecord
{
    public required string EventId { get; init; }
    public required string ProposedText { get; init; }
    public int RegionIndex { get; init; }
    public string? ChangeReason { get; init; }
    public required string EvidenceType { get; init; }
    public required string EngineName { get; init; }
    public string? ModelName { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
}

public sealed class ManualRecord
{
    public required string EventId { get; init; }
    public required string FinalText { get; init; }
    public int RegionIndex { get; init; }
    public required TextOrigin Origin { get; init; }
    public string? Note { get; init; }
    public DateTimeOffset DecidedAt { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>The whole persisted task. One document per task directory.</summary>
public sealed class TaskDocument
{
    public required string TaskId { get; init; }
    public required string SourcePath { get; init; }
    public required string WorkDirectory { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public required int VideoWidth { get; init; }
    public required int VideoHeight { get; init; }
    public required double FrameRate { get; init; }
    public required string LayoutKey { get; init; }

    /// <summary>
    /// Identity of the composition that produced these pages.
    ///
    /// Pages and labels only mean something relative to the task document they were composed
    /// from. Two runs of this tool over the same film share a task id, and the second one
    /// replaces every page image and every label while the first run's leases, label maps and
    /// half-finished batches still point at the old ones. Submitting a page number alone then
    /// writes text that was read from a different picture onto whatever slot now holds that
    /// number — which is indistinguishable from correct work and impossible to spot later.
    ///
    /// A token is generated per composition and carried back by the caller, so a submission
    /// built against a replaced page set is refused instead of stored.
    /// </summary>
    public string CompositionToken { get; init; } = string.Empty;

    public int MergedFrames { get; init; }
    public int Warnings { get; init; }

    public List<PageRecord> Pages { get; init; } = new();
    public List<EventRecord> Events { get; init; } = new();
    public Dictionary<string, OcrRecord> Ocr { get; init; } = new();
    public Dictionary<string, SuggestionRecord> Suggestions { get; init; } = new();
    public Dictionary<string, ManualRecord> Manual { get; init; } = new();

    /// <summary>Events whose bitmap was already recognised under another event's label.</summary>
    public Dictionary<string, string> Aliases { get; init; } = new();

    public int PendingPages => Pages.Count(p => p.State == PageState.Pending);
    public int SubmittedPages => Pages.Count(p => p.State == PageState.Submitted);

    /// <summary>
    /// The region indexes an event actually occupies on its page, in layout order.
    ///
    /// This is what says whether an event is one row or two in review. Reading it from the
    /// page rather than from the OCR rows matters: before a page is recognised there are no
    /// OCR rows, and the row count has to be right from the start or a reviewer would see
    /// one row appear out of two.
    /// </summary>
    public IReadOnlyList<int> PageSlotsFor(string eventId)
    {
        var indexes = new SortedSet<int>();

        foreach (var page in Pages)
        {
            foreach (var slot in page.Slots)
            {
                if (slot.EventId == eventId) indexes.Add(slot.RegionIndex);
            }
        }

        return indexes.ToList();
    }

    /// <summary>
    /// Where an aliased event's picture actually came from: source event plus source region.
    ///
    /// An alias means two events share one bitmap, so the second is never composed onto a page.
    /// That is why its <see cref="PageSlotsFor"/> is empty, and why a caller that treats "no
    /// page slot" as "nothing to read" reports a healthy task as having orphan rows.
    /// </summary>
    public (string EventId, int RegionIndex)? AliasSourceOf(string eventId)
    {
        foreach (var (key, target) in Aliases)
        {
            int sep = key.IndexOf('|');
            if (sep <= 0) continue;
            if (!string.Equals(key[..sep], eventId, StringComparison.Ordinal)) continue;

            var parts = target.Split('|');
            if (parts.Length < 3) return null;

            int region = parts.Length > 3 && int.TryParse(parts[3], out var parsed) ? parsed : 0;
            return (parts[2], region);
        }

        return null;
    }

    /// <summary>
    /// The region indexes an event occupies through an alias.
    ///
    /// An event can be an alias for one block and a page slot for another, so this is a
    /// separate set from <see cref="PageSlotsFor"/> rather than a replacement.
    /// </summary>
    public IReadOnlyList<int> AliasRegionsFor(string eventId)
    {
        var indexes = new SortedSet<int>();

        foreach (var key in Aliases.Keys)
        {
            int sep = key.IndexOf('|');
            if (sep <= 0) continue;
            if (!string.Equals(key[..sep], eventId, StringComparison.Ordinal)) continue;

            indexes.Add(int.TryParse(key[(sep + 1)..], out var region) ? region : 0);
        }

        return indexes.ToList();
    }

    /// <summary>
    /// Every region of an event that has to be read, whether it sits on a page or is borrowed
    /// from an identical bitmap. Reading only the page slots dropped the second block of a
    /// duplicated two-block subtitle with no error.
    /// </summary>
    public IReadOnlyList<int> RegionsFor(string eventId)
    {
        var indexes = new SortedSet<int>(PageSlotsFor(eventId));
        foreach (int region in AliasRegionsFor(eventId)) indexes.Add(region);
        return indexes.ToList();
    }

    /// <summary>
    /// Relative path of one region's crop image, or null when the task stored none.
    ///
    /// Region 0 keeps the original file name so older tasks and the review pane still resolve.
    /// Every further block gets its own file, because a single crop per event showed only the
    /// first block and made the second one impossible to proofread.
    /// </summary>
    public string? RegionCropPath(string eventId, int regionIndex)
    {
        var rel = RegionCropRelativePath(eventId, regionIndex);
        return File.Exists(Path.Combine(WorkDirectory, rel)) ? rel : null;
    }

    public static string RegionCropRelativePath(string eventId, int regionIndex)
        => Path.Combine("regions", regionIndex <= 0 ? eventId + ".png" : eventId + "^" + regionIndex + ".png");

    /// <summary>Events the task would export without ever having read them.</summary>
    public IReadOnlyList<string> EventsWithoutAnyRegion()
    {
        var covered = new HashSet<string>(StringComparer.Ordinal);

        foreach (var page in Pages)
            foreach (var slot in page.Slots)
                covered.Add(slot.EventId);

        foreach (var key in Aliases.Keys)
        {
            int sep = key.IndexOf('|');
            if (sep > 0) covered.Add(key[..sep]);
        }

        return Events.Where(e => !covered.Contains(e.EventId)).Select(e => e.EventId).ToList();
    }
}
