using System.Security.Cryptography;
using System.Text;
using SupOCR.Domain;
using SupOCR.Pgs;
using SupOCR.Rendering;
using SupOCR.Subtitles;

namespace SupOCR.Application;

/// <summary>Options that shape a new task. Part of the page cache identity.</summary>
public sealed record TaskBuildOptions
{
    /// <summary>
    /// Page geometry. Defaults to the agent preset because that is the channel the app
    /// ships with; pass the document-OCR preset when reading through a per-page billed
    /// endpoint, where a taller page is strictly cheaper.
    /// </summary>
    public PageLayoutOptions Layout { get; init; } = PageLayoutPresets.Agent;

    /// <summary>Write per-event crop PNGs, which the review pane needs.</summary>
    public bool WriteRegionImages { get; init; } = true;

    /// <summary>
    /// Allow replacing a task that already holds recognised text.
    ///
    /// Off by default. The task id comes from the source path, so opening the same file twice
    /// lands on the same task; before this guard the second import silently discarded every
    /// OCR row, proposal and human decision, with no prompt and no warning anywhere.
    /// </summary>
    public bool AllowOverwrite { get; init; }
}

public sealed record TaskCreationResult(
    string TaskId,
    int RawEvents,
    int MergedEvents,
    int MergedFrames,
    int Regions,
    int Pages,
    int Warnings);

/// <summary>
/// One leased page plus the identity of the composition it belongs to.
///
/// The token travels with the page so the submit that follows can prove it is answering about
/// this picture and not about the page that held the same number before a rebuild.
/// </summary>
public sealed record PageHandout(
    PageRecord Page,
    IReadOnlyDictionary<string, string> Labels,
    string CompositionToken);

/// <summary>
/// The one implementation of task work. Both the MCP server and the desktop app call this;
/// neither is allowed to reach into <see cref="TaskStore"/> for business decisions.
/// </summary>
public sealed class TaskService
{
    private readonly TaskStore _store;

    public TaskService(TaskStore store) => _store = store;

    public TaskStore Store => _store;

    public static string MakeTaskId(string sourcePath)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(sourcePath)));
        return Convert.ToHexString(hash)[..12].ToLowerInvariant();
    }

    public TaskCreationResult CreateTask(string supPath, string? taskId = null, TaskBuildOptions? options = null)
    {
        options ??= new TaskBuildOptions();
        var full = Path.GetFullPath(supPath);
        if (!File.Exists(full)) throw new FileNotFoundException($"not found: {full}", full);
        if (!full.EndsWith(".sup", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("only .sup files are accepted");

        taskId ??= MakeTaskId(full);
        var workDir = _store.TaskDirectory(taskId);

        if (!options.AllowOverwrite)
        {
            var existing = _store.Load(taskId);
            if (existing is not null)
            {
                int kept = existing.Ocr.Count + existing.Manual.Count;
                throw new InvalidOperationException(
                    kept > 0
                        ? $"task {taskId} already holds {existing.Ocr.Count} recognised rows and "
                          + $"{existing.Manual.Count} human decisions; re-importing would discard them. "
                          + "Use supocr_rebuild_pages to change the page layout, or pass allowOverwrite to start over."
                        : $"task {taskId} already exists; pass allowOverwrite to recreate it.");
            }
        }

        Directory.CreateDirectory(workDir);

        var doc = new PgsDecoder().DecodeFile(full);

        var eventsByPts = doc.Events.GroupBy(e => e.StartPts).ToDictionary(g => g.Key, g => g.First());
        var regionsByEvent = new Dictionary<string, List<SubtitleRegion>>();
        var cropsByEvent = new Dictionary<string, List<RegionCrop>>();

        foreach (var set in doc.DisplaySets)
        {
            if (set.IsEmpty) continue;
            if (!eventsByPts.TryGetValue(set.Pts, out var evt)) continue;

            var found = RegionExtractor.Extract(set, out _);
            if (found.Count == 0) continue;

            var regions = new List<SubtitleRegion>();
            var crops = new List<RegionCrop>();
            foreach (var crop in found)
            {
                var tagged = new SubtitleRegion
                {
                    EventId = evt.EventId,
                    RegionIndex = crop.Region.RegionIndex,
                    Bounds = crop.Region.Bounds,
                    ImageHash = crop.Region.ImageHash,
                    Shape = crop.Region.Shape,
                    Width = crop.Region.Width,
                    Height = crop.Region.Height,
                    EstimatedGlyphHeight = crop.Region.EstimatedGlyphHeight,
                };
                regions.Add(tagged);
                crops.Add(new RegionCrop { Region = tagged, Image = crop.Image });
            }

            regionsByEvent[evt.EventId] = regions;
            cropsByEvent[evt.EventId] = crops;
        }

        var merged = EventMerger.Merge(doc.Events, regionsByEvent, out int mergedAway);

        var orderedCrops = new List<RegionCrop>();
        var eventRecords = new List<EventRecord>();

        foreach (var m in merged.OrderBy(m => m.Primary.StartPts))
        {
            var primary = m.Primary;
            string? cropPath = null;
            int cropW = 0, cropH = 0;

            if (cropsByEvent.TryGetValue(primary.EventId, out var crops) && crops.Count > 0)
            {
                orderedCrops.AddRange(crops);

                if (options.WriteRegionImages)
                {
                    // One file per region, not per event. Writing only crops[0] meant a
                    // two-block subtitle could be proofread against its top line alone, so the
                    // block that carried the dialogue had no picture to check against at all.
                    Directory.CreateDirectory(Path.Combine(workDir, "regions"));
                    foreach (var crop in crops)
                    {
                        var rel = TaskDocument.RegionCropRelativePath(primary.EventId, crop.Region.RegionIndex);
                        PngWriter.Write(Path.Combine(workDir, rel), crop.Image);
                    }

                    // The review pane's single-image field keeps pointing at region 0.
                    cropPath = TaskDocument.RegionCropRelativePath(primary.EventId, 0).Replace('\\', '/');
                    cropW = crops[0].Image.Width;
                    cropH = crops[0].Image.Height;
                }
            }

            eventRecords.Add(new EventRecord
            {
                EventId = primary.EventId,
                StartPts = primary.StartPts,
                EndPts = primary.EndPts,
                SourceOrder = primary.SourceOrder,
                VideoWidth = primary.VideoWidth,
                VideoHeight = primary.VideoHeight,
                CropPath = cropPath,
                CropWidth = cropW,
                CropHeight = cropH,
            });
        }

        var pageDir = Path.Combine(workDir, "pages");
        var pages = PageComposer.Compose(orderedCrops, options.Layout, pageDir, "pages", out var aliases);

        var document = new TaskDocument
        {
            TaskId = taskId,
            SourcePath = full,
            WorkDirectory = workDir,
            CreatedAt = DateTimeOffset.UtcNow,
            VideoWidth = doc.VideoWidth,
            VideoHeight = doc.VideoHeight,
            FrameRate = doc.FrameRate,
            LayoutKey = options.Layout.CacheKey(),
            CompositionToken = Guid.NewGuid().ToString("N")[..16],
            MergedFrames = mergedAway,
            Warnings = doc.Warnings.Count,
            Pages = pages.Select(p => new PageRecord
            {
                PageNumber = p.Page.PageNumber,
                ImagePath = p.Page.ImagePath,
                ImageHash = p.Page.ImageHash,
                Width = p.Page.Width,
                Height = p.Page.Height,
                Slots = p.Page.Slots.Select(s => new PageSlot
                {
                    Label = s.Label,
                    EventId = s.EventId,
                    RegionIndex = s.RegionIndex,
                    ImageHash = s.ImageHash,
                    TopPx = s.TextRect.Y,
                    BottomPx = s.TextRect.Bottom,
                    InkBands = s.InkBands,
                }).ToList(),
            }).ToList(),
            Events = eventRecords,
            // The alias target records which REGION of the source event the picture came
            // from. Storing only the event id made a two-block event fill both of its blocks
            // from the first block's text, which is a wrong subtitle rather than a missing
            // one -- harder to notice and worse to ship.
            Aliases = aliases.ToDictionary(
                kv => kv.Key,
                kv => $"{kv.Value.label}|{kv.Value.pageNumber}|{kv.Value.eventId}|{kv.Value.regionIndex}"),
        };

        _store.Save(document);

        return new TaskCreationResult(
            taskId,
            doc.Events.Count,
            merged.Count,
            mergedAway,
            orderedCrops.Count,
            pages.Count,
            doc.Warnings.Count);
    }

    public IReadOnlyList<TaskDocument> ListTasks()
    {
        var result = new List<TaskDocument>();
        foreach (var id in _store.ListTaskIds())
        {
            var doc = _store.Load(id);
            if (doc is not null) result.Add(doc);
        }
        return result.OrderByDescending(d => d.CreatedAt).ToList();
    }

    /// <summary>
    /// Task directories that exist but cannot be read, with the reason.
    ///
    /// Reported separately from <see cref="ListTasks"/> so one damaged directory cannot hide
    /// every healthy task. The user needs to know both that the others are fine and that
    /// this one needs attention.
    /// </summary>
    public IReadOnlyList<DamagedTask> ListDamagedTasks()
    {
        var damaged = new List<DamagedTask>();

        // Every directory, not only the openable ones: a crash can leave a directory whose
        // document is gone, and that one is invisible to ListTaskIds.
        foreach (var id in _store.ListAllTaskDirectories())
        {
            if (_store.TryLoad(id, out var error) is null)
                damaged.Add(new DamagedTask(id, _store.TaskDirectory(id), error ?? "unreadable"));
        }

        return damaged;
    }

    public TaskDocument GetTask(string taskId)
    {
        var document = _store.TryLoad(taskId, out var error);

        // "not found" and "found but unreadable" need different fixes: delete and re-import
        // versus repair or delete. Saying only "not found" for a corrupted file sends the
        // user looking for the wrong problem.
        return document ?? throw new InvalidOperationException(
            error == "document missing"
                ? $"task not found: {taskId}"
                : $"task {taskId} exists but its document cannot be read ({error})");
    }

    /// <summary>
    /// Hands out one page and reserves it. An expired lease is reclaimable so a dead
    /// agent cannot wedge the task; a live lease keeps two callers off the same page.
    /// </summary>
    public PageHandout? LeaseNextPage(string taskId, string owner, TimeSpan lease)
        => LeaseNextPage(taskId, owner, lease, null);

    /// <summary>
    /// Leases the next page, skipping any page number in <paramref name="exclude"/>.
    ///
    /// A failed page is released back to pending so a later run can retry it. Without an
    /// exclusion set that same page is the next one the lease finds, so a systematically
    /// broken page would be handed out until the run budget was gone and every page after
    /// it never got a turn.
    /// </summary>
    public PageHandout? LeaseNextPage(string taskId, string owner, TimeSpan lease, ISet<int>? exclude)
    {
        return _store.Update(taskId, doc =>
        {
            var now = DateTimeOffset.UtcNow;
            var page = doc.Pages.FirstOrDefault(p =>
                (exclude is null || !exclude.Contains(p.PageNumber)) &&
                (p.State == PageState.Pending ||
                 (p.State == PageState.Leased && p.LeaseExpiresAt is not null && p.LeaseExpiresAt < now)));

            if (page is null) return null;

            page.State = PageState.Leased;
            page.LeaseOwner = owner;
            page.LeaseExpiresAt = now + lease;

            var labels = page.Slots.ToDictionary(s => s.Label, s => s.EventId);
            return new PageHandout(page, labels, doc.CompositionToken);
        });
    }

    public PageRecord GetPage(string taskId, int pageNumber)
    {
        var doc = GetTask(taskId);
        return doc.Pages.FirstOrDefault(p => p.PageNumber == pageNumber)
            ?? throw new InvalidOperationException($"page not found: {pageNumber}");
    }

    public string GetPageImagePath(TaskDocument doc, PageRecord page)
        => Path.Combine(doc.WorkDirectory, page.ImagePath.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>
    /// Stores OCR text for one page. Labels that are not on that page are rejected rather
    /// than guessed; the caller gets the list back so it can correct itself.
    /// </summary>
    public SubmitOutcome SubmitPageOcr(
        string taskId,
        int pageNumber,
        IReadOnlyList<(string Label, string Text, string? Uncertain)> rows,
        string engineName,
        string? modelName,
        string? compositionToken = null)
    {
        return _store.Update(taskId, doc =>
        {
            // Two runs over one film share a task id, so the second replaces every page and
            // every label while the first still holds leases and label maps from the old
            // composition. Page 7 of run A and page 7 of run B are different pictures, and
            // storing A's reading under B's label is a wrong subtitle that looks like work.
            // A caller that names the composition it read is told to re-read instead.
            if (!string.IsNullOrEmpty(compositionToken) &&
                !string.IsNullOrEmpty(doc.CompositionToken) &&
                !string.Equals(compositionToken, doc.CompositionToken, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"page {pageNumber} was composed by a different run of this task "
                  + $"(token {compositionToken}, current {doc.CompositionToken}); "
                  + "its labels no longer describe the picture that was read. Fetch the page again.");
            }

            var page = doc.Pages.FirstOrDefault(p => p.PageNumber == pageNumber)
                ?? throw new InvalidOperationException($"page not found: {pageNumber}");

            // A page can hold two slots for the SAME event: one subtitle with a top note and
            // a dialogue line is split into two regions, and both are recognised separately.
            // Keying by label keeps them apart; keying by event id let the second overwrite
            // the first, which silently deleted a line of the subtitle.
            var byLabel = page.Slots.ToDictionary(s => s.Label, s => s, StringComparer.OrdinalIgnoreCase);
            var accepted = new List<string>();
            var rejected = new List<string>();
            var suspects = new List<string>();

            foreach (var (rawLabel, text, uncertain) in rows)
            {
                var label = NormaliseLabel(rawLabel);
                if (!byLabel.TryGetValue(label, out var slot))
                {
                    rejected.Add(label);
                    continue;
                }

                // Whitespace is not a transcription. Storing it would mark the row as read
                // and hide it behind an "accepted" count while the export still has nothing
                // to write.
                if (string.IsNullOrWhiteSpace(text))
                {
                    rejected.Add(label);
                    continue;
                }

                doc.Ocr[OcrRecord.Key(slot.EventId, slot.RegionIndex)] = new OcrRecord
                {
                    EventId = slot.EventId,
                    RegionIndex = slot.RegionIndex,
                    Text = text ?? string.Empty,
                    PageNumber = pageNumber,
                    Label = label,
                    EngineName = engineName,
                    ModelName = modelName,
                    Uncertain = uncertain,
                };
                accepted.Add(label);

                // The picture holds a fixed number of text lines. A reading with more lines
                // than the picture has bands was not read from this picture -- the shape of a
                // batch built against a page set that has since been replaced. Recorded rather
                // than refused: a dense bilingual line can merge into one band, so the count
                // is evidence for a human to check, not a verdict to act on.
                if (slot.InkBands > 0)
                {
                    int lines = text!.Split('\n').Count(l => !string.IsNullOrWhiteSpace(l));
                    if (lines > slot.InkBands)
                        suspects.Add($"{label}: {lines} lines for a {slot.InkBands}-band picture");
                }
            }

            // Aliased events share this page's bitmap: copy the text instead of re-reading it.
            // This also re-copies text onto rows that were filled earlier, because an alias
            // resolved before its source was read is a guess that later became wrong: a whole
            // run of rows kept one film's dialogue after its own page had been transcribed.
            int aliasFilled = FillAliases(doc);

            // A page that produced nothing usable stays pending. Marking it Submitted made the
            // task report "no pages left" while every row on it was still empty, so the work
            // disappeared from the queue without ever being done.
            bool anyText = page.Slots.Any(s =>
                doc.Ocr.TryGetValue(OcrRecord.Key(s.EventId, s.RegionIndex), out var rec) &&
                !string.IsNullOrWhiteSpace(rec.Text));

            if (anyText)
            {
                page.State = PageState.Submitted;
                page.LeaseOwner = null;
                page.LeaseExpiresAt = null;
            }
            else
            {
                page.State = PageState.Pending;
                page.LeaseOwner = null;
                page.LeaseExpiresAt = null;
            }

            return new SubmitOutcome(pageNumber, accepted.Count, rejected, aliasFilled,
                doc.Pages.Count(p => p.State == PageState.Pending), doc.CompositionToken, suspects);
        });
    }

    /// <summary>
    /// Copies text from an already-recognised event to events sharing its bitmap.
    ///
    /// A row that already holds text is overwritten only when the source has been read and
    /// disagrees. The old rule was "never touch an existing row", which is what let a stale
    /// alias survive: two identical bitmaps are recognised once, and the copy happened
    /// whenever the FIRST of them was submitted. If the source was submitted later, its own
    /// text never reached the duplicate — the duplicate kept whatever had been written there
    /// before, and no later pass could correct it. A human decision is still never touched.
    /// </summary>
    private static int FillAliases(TaskDocument doc)
    {
        int filled = 0;
        foreach (var (key, target) in doc.Aliases)
        {
            var parts = target.Split('|');
            if (parts.Length < 3) continue;

            var sourceEventId = parts[2];
            // Tasks written before regions were recorded have three parts and one region.
            int sourceRegion = parts.Length > 3 && int.TryParse(parts[3], out var parsed) ? parsed : 0;

            var sep = key.IndexOf('|');
            if (sep <= 0) continue;
            var aliasEventId = key[..sep];
            // The same rule on the alias side: third part is its region, absent means zero.
            int aliasRegion = key.Length > sep + 1 && int.TryParse(key[(sep + 1)..], out var ar) ? ar : 0;

            var aliasKey = OcrRecord.Key(aliasEventId, aliasRegion);
            if (!doc.Ocr.TryGetValue(OcrRecord.Key(sourceEventId, sourceRegion), out var source)) continue;

            // A human decision is the one text this may not replace, even with the truth.
            if (doc.Manual.ContainsKey(aliasKey)) continue;

            bool same = doc.Ocr.TryGetValue(aliasKey, out var existing) &&
                        string.Equals(existing.Text, source.Text, StringComparison.Ordinal);

            doc.Ocr[aliasKey] = new OcrRecord
            {
                EventId = aliasEventId,
                RegionIndex = aliasRegion,
                Text = source.Text,
                PageNumber = source.PageNumber,
                Label = source.Label,
                EngineName = same ? existing!.EngineName : source.EngineName + "+alias",
                ModelName = source.ModelName,
                Uncertain = source.Uncertain,
                CreatedAt = same ? existing!.CreatedAt : DateTimeOffset.UtcNow,
            };

            if (!same) filled++;
        }
        return filled;
    }

    private static string NormaliseLabel(string label)
    {
        var trimmed = label.Trim();
        if (trimmed.Length == 0) return trimmed;
        return trimmed.StartsWith('#') ? trimmed : "#" + trimmed;
    }

    public void StoreSuggestion(string taskId, SuggestionRecord suggestion)
    {
        _store.Update(taskId, doc =>
        {
            doc.Suggestions[OcrRecord.Key(suggestion.EventId, suggestion.RegionIndex)] = suggestion;
            return true;
        });
    }

    public void MarkPageFailed(string taskId, int pageNumber)
    {
        _store.Update(taskId, doc =>
        {
            var page = doc.Pages.FirstOrDefault(p => p.PageNumber == pageNumber);
            if (page is null) return false;
            page.State = PageState.Failed;
            page.LeaseOwner = null;
            page.LeaseExpiresAt = null;
            return true;
        });
    }

    public void ReleasePage(string taskId, int pageNumber)
    {
        _store.Update(taskId, doc =>
        {
            var page = doc.Pages.FirstOrDefault(p => p.PageNumber == pageNumber);
            if (page is null || page.State != PageState.Leased) return false;
            page.State = PageState.Pending;
            page.LeaseOwner = null;
            page.LeaseExpiresAt = null;
            return true;
        });
    }

    /// <summary>
    /// Builds one review row per visual region of an event.
    ///
    /// A normal subtitle is one row. An event that holds two blocks -- a top note above a
    /// dialogue line -- is two rows, because the two are read separately and one of them
    /// being wrong should not be hidden by the other being right. The export joins them
    /// back into a single cue.
    /// </summary>
    public IReadOnlyList<ReviewItem> BuildReviewItemsFor(TaskDocument doc, EventRecord evt)
    {
        // Regions, not page slots: an aliased event has no slot of its own (its picture is
        // another event's), and reading only the slots reported a read row as missing.
        var regions = doc.RegionsFor(evt.EventId);

        // A task written before region keying exists has exactly one row per event, and may
        // carry an ocr row under the plain event id; region 0 matches both.
        if (regions.Count == 0) regions = new List<int> { 0 };

        var rows = new List<ReviewItem>(regions.Count);

        foreach (int regionIndex in regions)
        {
            var item = new ReviewItem
            {
                EventId = evt.EventId,
                RegionIndex = regionIndex,
                StartPts = evt.StartPts,
                EndPts = evt.EndPts,
                SourceOrder = evt.SourceOrder,
            };

            if (doc.Ocr.TryGetValue(OcrRecord.Key(evt.EventId, regionIndex), out var ocr))
            {
                item.OcrText = ocr.Text;
                item.UncertainCharacters = ocr.Uncertain;
                item.State = string.IsNullOrWhiteSpace(ocr.Text) ? ReviewState.OcrFailed
                    : ocr.Uncertain is { Length: > 0 } ? ReviewState.OcrUncertain
                    : ReviewState.Pending;
            }
            else
            {
                item.State = ReviewState.Pending;
            }

            if (doc.Suggestions.TryGetValue(OcrRecord.Key(evt.EventId, regionIndex), out var suggestion))
            {
                item.ProposedText = suggestion.ProposedText;
                item.ChangeReason = suggestion.ChangeReason;
                item.EvidenceType = suggestion.EvidenceType;
                item.State = !string.Equals(suggestion.ProposedText, item.OcrText, StringComparison.Ordinal)
                    ? ReviewState.SuggestionProposed
                    : ReviewState.NoChange;
            }

            if (doc.Manual.TryGetValue(OcrRecord.Key(evt.EventId, regionIndex), out var manual))
            {
                item.FinalText = manual.FinalText;
                item.FinalOrigin = manual.Origin;
                item.DecidedAt = manual.DecidedAt;
                item.State = ReviewState.Confirmed;
            }

            item.CropPath = doc.RegionCropPath(evt.EventId, regionIndex);
            item.AliasSourceEventId = doc.AliasSourceOf(evt.EventId)?.EventId;

            rows.Add(item);
        }

        return rows;
    }

    public IReadOnlyList<ReviewItem> BuildReviewItems(TaskDocument doc)
        => doc.Events
            .OrderBy(e => e.SourceOrder)
            .SelectMany(e => BuildReviewItemsFor(doc, e))
            .ToList();

    public ReviewSummary Summarise(string taskId)
        => ReviewSummariser.Summarise(BuildReviewItems(GetTask(taskId)));

    /// <summary>Records a human decision. This is the only path that writes final text.</summary>
    public void ApplyReviewDecision(string taskId, string eventId, ReviewDecision decision)
        => ApplyReviewDecision(taskId, eventId, 0, decision);

    /// <summary>
    /// Records a human decision for one region of one event.
    ///
    /// The decision is stored under the same key the text it refers to uses, so confirming
    /// the second block of an event cannot overwrite the first block's decision.
    /// </summary>
    public void ApplyReviewDecision(string taskId, string eventId, int regionIndex, ReviewDecision decision)
    {
        var key = OcrRecord.Key(eventId, regionIndex);

        _store.Update(taskId, doc =>
        {
            if (decision.Kind == ReviewDecisionKind.Reset)
            {
                doc.Manual.Remove(key);
                return true;
            }

            // A decision records the text as it stood when the human made it. Accepting a
            // row that has no proposal therefore snapshots the OCR text instead of storing
            // an empty string: an empty FinalText only looks correct because the effective
            // text falls back to OCR, and that fallback would change the meaning of the
            // decision as soon as the OCR row is rewritten.
            var text = decision.Kind switch
            {
                ReviewDecisionKind.Accept => doc.Suggestions.TryGetValue(key, out var s)
                    ? s.ProposedText
                    : doc.Ocr.TryGetValue(key, out var accepted) ? accepted.Text : string.Empty,
                ReviewDecisionKind.Reject => doc.Ocr.TryGetValue(key, out var o) ? o.Text : string.Empty,
                ReviewDecisionKind.Edit => decision.Text ?? string.Empty,
                _ => string.Empty,
            };

            doc.Manual[key] = new ManualRecord
            {
                EventId = eventId,
                RegionIndex = regionIndex,
                FinalText = text,
                Origin = TextOrigin.Manual,
                Note = decision.Note,
                DecidedAt = DateTimeOffset.UtcNow,
            };
            return true;
        });
    }

    /// <summary>Bulk accept that never touches rows without a proposal.</summary>
    public int AcceptSuggestions(string taskId, IEnumerable<string> eventIds)
    {
        return _store.Update(taskId, doc =>
        {
            int applied = 0;
            foreach (var eventId in eventIds)
            {
                // Accepting an event accepts the proposal of every one of its regions,
                // including blocks borrowed from an identical bitmap that have no slot.
                foreach (var regionIndex in doc.RegionsFor(eventId).DefaultIfEmpty(0))
                {
                    var key = OcrRecord.Key(eventId, regionIndex);
                    if (!doc.Suggestions.TryGetValue(key, out var found)) continue;

                    doc.Manual[key] = new ManualRecord
                    {
                        EventId = eventId,
                        RegionIndex = regionIndex,
                        FinalText = found.ProposedText,
                        Origin = TextOrigin.Manual,
                        Note = "bulk-accept",
                        DecidedAt = DateTimeOffset.UtcNow,
                    };
                    applied++;
                }
            }

            return applied;
        });
    }

    /// <summary>
    /// Writes the SRT. With <paramref name="allowUnconfirmed"/> false a row that no human
    /// has decided on is refused rather than silently exported: the whole review model
    /// exists so that unreviewed text cannot pass for reviewed text.
    ///
    /// An existing non-empty file at <paramref name="outputPath"/> is not replaced unless
    /// <paramref name="allowOverwrite"/> is set. Picking a path is the user's decision about
    /// where a file goes, not permission to destroy what is already there.
    /// </summary>
    public ExportOutcome ExportSrt(
        string taskId,
        string? outputPath = null,
        bool allowUnconfirmed = true,
        bool allowOverwrite = false)
    {
        var doc = GetTask(taskId);
        var items = BuildReviewItems(doc);

        if (!allowOverwrite && outputPath is not null && File.Exists(outputPath))
        {
            var info = new FileInfo(outputPath);
            if (info.Length > 0)
                throw new InvalidOperationException(
                    $"{outputPath} already exists ({info.Length} bytes); pass allowOverwrite to replace it");
        }

        if (!allowUnconfirmed)
        {
            int pending = items.Count(i => !i.IsConfirmed && !string.IsNullOrWhiteSpace(i.EffectiveText));
            if (pending > 0)
                throw new InvalidOperationException(
                    $"{pending} rows have no human decision; confirm them or export with allowUnconfirmed");
        }

        var (lines, skipped, unconfirmed) = BuildFinalLines(doc, items);

        var path = outputPath ?? Path.ChangeExtension(doc.SourcePath, ".srt");
        SrtWriter.Write(path, lines);
        var issues = SrtWriter.Validate(lines);

        return new ExportOutcome(path, lines.Count, skipped, unconfirmed, issues.Count);
    }

    /// <summary>
    /// Recomposes a task's pages with a different layout, keeping the text already stored.
    ///
    /// Slot count is baked into the page images and cannot be changed in place, but opening
    /// the SUP again would throw away every OCR row and human decision. Event ids are
    /// derived from PTS and composition number, so they survive a rebuild; only the page
    /// numbering changes, which is why the stored page number and label are cleared rather
    /// than left pointing at a page that no longer exists.
    /// </summary>
    public RebuildResult RebuildPages(string taskId, PageLayoutOptions layout)
    {
        var before = GetTask(taskId);
        if (!File.Exists(before.SourcePath))
            throw new FileNotFoundException($"source SUP is gone: {before.SourcePath}");

        // CreateTask writes a fresh document, which briefly loses the OCR rows. A crash or a
        // failed composition in that window would discard reviewed text, so the old document
        // is snapshotted first and put back if anything throws.
        //
        // The backup name is unique per call: a fixed "task.json.before-rebuild" made two
        // concurrent rebuilds overwrite each other's snapshot, and the one that failed then
        // restored the other's document.
        var taskFile = Path.Combine(before.WorkDirectory, "task.json");
        var backup = taskFile + "." + Guid.NewGuid().ToString("N")[..8] + ".before-rebuild";
        bool hasBackup = File.Exists(taskFile);
        if (hasBackup) File.Copy(taskFile, backup, overwrite: true);

        TaskCreationResult created;

        try
        {
            // Compose into the same task directory: the old page images are rewritten, and any
            // page file whose hash is unchanged keeps its bytes.
            created = CreateTask(before.SourcePath, taskId, new TaskBuildOptions
            {
                Layout = layout,
                WriteRegionImages = before.Events.Any(e => e.CropPath is not null),
                // Rebuild is the one caller allowed to replace a task: it snapshots the
                // document first and restores every row afterwards, which is the point.
                AllowOverwrite = true,
            });
        }
        catch
        {
            // Put the snapshot back. createTask may already have replaced the document, and a
            // task left holding a fresh, empty one looks like "all work lost" to the user.
            if (hasBackup)
            {
                try { File.Copy(backup, taskFile, overwrite: true); }
                catch { /* the original failure is the one worth reporting */ }
            }

            TryDelete(backup);
            throw;
        }

        int kept = 0;
        _store.Update(taskId, doc =>
        {
            var live = doc.Events.Select(e => e.EventId).ToHashSet(StringComparer.Ordinal);

            foreach (var (key, ocr) in before.Ocr)
            {
                if (!live.Contains(ocr.EventId)) continue;
                doc.Ocr[key] = new OcrRecord
                {
                    EventId = ocr.EventId,
                    RegionIndex = ocr.RegionIndex,
                    Text = ocr.Text,
                    // The page this came from no longer exists; recording the old number
                    // would be a false statement about where the text is.
                    PageNumber = 0,
                    Label = string.Empty,
                    EngineName = ocr.EngineName,
                    ModelName = ocr.ModelName,
                    Uncertain = ocr.Uncertain,
                    CreatedAt = ocr.CreatedAt,
                };
                kept++;
            }

            foreach (var (eventId, suggestion) in before.Suggestions)
                if (live.Contains(eventId)) doc.Suggestions[eventId] = suggestion;

            foreach (var (eventId, manual) in before.Manual)
                if (live.Contains(eventId)) doc.Manual[eventId] = manual;

            return true;
        });

        TryDelete(backup);

        return new RebuildResult(taskId, created.Pages, created.Regions, DescribeLayout(layout), kept);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private static string DescribeLayout(PageLayoutOptions layout)
        => $"{layout.MaxSlots} 槽 / {layout.CanvasWidth}x{layout.CanvasHeight}";

    /// <summary>
    /// Pages that were read but came back with far fewer lines than they carry slots.
    ///
    /// This is the observable symptom of the one failure a page size can fix: a reader that
    /// skips rows on a crowded page. A page with 39 slots and 12 lines is not "mostly done",
    /// it is a page whose remaining 27 rows will silently export as missing text.
    ///
    /// A page with no lines at all is deliberately excluded: it has not been read yet, and
    /// calling that "low coverage" makes an untouched task look like a broken one. Use
    /// <see cref="CountUnreadPages"/> for that.
    /// </summary>
    public IReadOnlyList<PageCoverage> FindLowCoveragePages(string taskId, double threshold = 0.8)
    {
        var doc = GetTask(taskId);

        var result = new List<PageCoverage>();

        foreach (var page in doc.Pages.OrderBy(p => p.PageNumber))
        {
            int slots = page.Slots.Count;
            if (slots == 0) continue;

            // Counted per slot, not per event: a two-region event occupies two slots, and
            // counting it once would make a half-read page look complete.
            int filled = page.Slots.Count(s =>
                doc.Ocr.TryGetValue(OcrRecord.Key(s.EventId, s.RegionIndex), out var ocr) &&
                !string.IsNullOrWhiteSpace(ocr.Text));

            if (filled == 0) continue;

            double ratio = (double)filled / slots;

            if (ratio < threshold)
            {
                result.Add(new PageCoverage(page.PageNumber, slots, filled,
                    Math.Round(ratio, 3), page.State.ToString()));
            }
        }

        return result;
    }

    /// <summary>
    /// Pages whose image file is gone.
    ///
    /// Reported rather than thrown so a broken task can be diagnosed in one call: the fix is
    /// always the same — recompose — and the caller needs the full list to decide whether to.
    /// </summary>
    public IReadOnlyList<int> FindPagesWithoutImages(string taskId)
    {
        var doc = GetTask(taskId);

        return doc.Pages
            .Where(p => !File.Exists(GetPageImagePath(doc, p)))
            .Select(p => p.PageNumber)
            .OrderBy(n => n)
            .ToList();
    }

    /// <summary>
    /// Events with neither a page slot nor an alias.
    ///
    /// Such an event cannot be read at all: there is no picture to send to a reader, yet the
    /// export still writes its row. Counting them is the difference between "nothing left to
    /// do" and "these lines were never looked at", and a run that ends without saying which is
    /// a run that quietly ships missing text.
    ///
    /// Aliased events are not orphans. Their bitmap is another event's, they are recognised
    /// once and copied, so they have no slot by design — reporting them as unreachable rows
    /// sends the reader looking for a hole that is not there.
    /// </summary>
    public IReadOnlyList<string> FindEventsWithoutRegions(string taskId)
        => GetTask(taskId).EventsWithoutAnyRegion();

    /// <summary>Pages where not one slot has text: work that has not been started.</summary>
    public int CountUnreadPages(string taskId)
    {
        var doc = GetTask(taskId);
        var withText = doc.Ocr
            .Where(kv => !string.IsNullOrWhiteSpace(kv.Value.Text))
            .Select(kv => kv.Key)
            .ToHashSet(StringComparer.Ordinal);

        return doc.Pages.Count(p => p.Slots.Count > 0 &&
            !p.Slots.Any(s => withText.Contains(OcrRecord.Key(s.EventId, s.RegionIndex))));
    }

    /// <summary>Removes a task and everything it wrote. Used by the task list, not by review.</summary>
    public void DeleteTask(string taskId)
    {
        if (!_store.Exists(taskId)) throw new InvalidOperationException($"task not found: {taskId}");
        _store.Delete(taskId);
    }

    /// <summary>
    /// Turns review rows into cues.
    ///
    /// Shared by export and preview on purpose. The preview is what a reviewer checks before
    /// writing the file; if it grouped rows differently from the export, the preview would
    /// be a second, subtly different product — and it was: it emitted each region as its own
    /// cue, so one two-block subtitle appeared twice at the same timestamp.
    /// </summary>
    private static (List<FinalLine> Lines, int Skipped, int Unconfirmed) BuildFinalLines(
        TaskDocument doc, IReadOnlyList<ReviewItem> items)
    {
        var lines = new List<FinalLine>();
        int skipped = 0, unconfirmed = 0;

        // Region rows are joined back into one cue per event, top block first. An event is
        // one subtitle; the fact that OCR had to see its two blocks separately is an
        // implementation detail of reading, not something the viewer should see as two cues
        // in the same instant.
        foreach (var group in items.GroupBy(i => i.EventId))
        {
            var parts = group.OrderBy(i => i.RegionIndex).ToList();
            var joined = string.Join("\n", parts.Select(p => p.EffectiveText.TrimEnd())
                .Where(t => !string.IsNullOrWhiteSpace(t)));

            if (string.IsNullOrWhiteSpace(joined)) { skipped++; continue; }

            bool confirmed = parts.All(p => p.IsConfirmed);
            if (!confirmed) unconfirmed++;

            var first = parts[0];
            lines.Add(new FinalLine(
                new SubtitleEvent
                {
                    EventId = first.EventId,
                    StartPts = first.StartPts,
                    EndPts = first.EndPts,
                    CompositionNumber = 0,
                    SourceOrder = first.SourceOrder,
                    State = CompositionState.Normal,
                    VideoWidth = doc.VideoWidth,
                    VideoHeight = doc.VideoHeight,
                },
                joined,
                confirmed));
        }

        // Timestamps belong to the container and no model may change them, but a file with
        // an overlapping or zero-length cue is not playable: players flicker, drop a line, or
        // show the next one over the current one. Resolved here rather than flagged, because
        // the flag was already being ignored and the file was written anyway.
        lines.Sort((a, b) => a.Event.StartPts != b.Event.StartPts
            ? a.Event.StartPts.CompareTo(b.Event.StartPts)
            : a.Event.SourceOrder.CompareTo(b.Event.SourceOrder));

        for (int i = 0; i < lines.Count; i++)
        {
            var current = lines[i];

            if (i + 1 < lines.Count)
            {
                long nextStart = lines[i + 1].Event.StartPts;
                if (current.Event.EndPts > nextStart) current.Event.EndPts = nextStart;
            }

            // A cue with no duration cannot be shown at all; give it the smallest span the
            // format can express (1 ms) rather than emitting "X --> X".
            if (current.Event.EndPts <= current.Event.StartPts)
                current.Event.EndPts = current.Event.StartPts + 90;
        }

        return (lines, skipped, unconfirmed);
    }

    public string PreviewSrt(string taskId)
    {
        var doc = GetTask(taskId);
        var (lines, _, _) = BuildFinalLines(doc, BuildReviewItems(doc));
        return SrtWriter.Build(lines);
    }
}

public sealed record DamagedTask(string TaskId, string Directory, string Reason);

public sealed record PageCoverage(int PageNumber, int Slots, int Filled, double Coverage, string State);

public sealed record RebuildResult(string TaskId, int Pages, int Slots, string LayoutName, int EventsKept);

public sealed record SubmitOutcome(
    int PageNumber,
    int Accepted,
    IReadOnlyList<string> Rejected,
    int AliasesFilled,
    int RemainingPages,
    string CompositionToken,
    IReadOnlyList<string> SuspectRows);

public sealed record ExportOutcome(string Path, int Cues, int Skipped, int Unconfirmed, int Issues);

public enum ReviewDecisionKind
{
    Accept,
    Reject,
    Edit,
    Reset,
}

public sealed record ReviewDecision(ReviewDecisionKind Kind, string? Text = null, string? Note = null);
