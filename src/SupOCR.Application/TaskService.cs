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
}

public sealed record TaskCreationResult(
    string TaskId,
    int RawEvents,
    int MergedEvents,
    int MergedFrames,
    int Regions,
    int Pages,
    int Warnings);

public sealed record PageHandout(PageRecord Page, IReadOnlyDictionary<string, string> Labels);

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
                    var rel = Path.Combine("regions", $"{primary.EventId}.png");
                    var abs = Path.Combine(workDir, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(abs)!);
                    PngWriter.Write(abs, crops[0].Image);
                    cropPath = rel.Replace('\\', '/');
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
                }).ToList(),
            }).ToList(),
            Events = eventRecords,
            Aliases = aliases.ToDictionary(kv => kv.Key, kv => $"{kv.Value.label}|{kv.Value.pageNumber}|{kv.Value.eventId}"),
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

    public TaskDocument GetTask(string taskId)
        => _store.Load(taskId) ?? throw new InvalidOperationException($"task not found: {taskId}");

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
            return new PageHandout(page, labels);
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
        string? modelName)
    {
        return _store.Update(taskId, doc =>
        {
            var page = doc.Pages.FirstOrDefault(p => p.PageNumber == pageNumber)
                ?? throw new InvalidOperationException($"page not found: {pageNumber}");

            var byLabel = page.Slots.ToDictionary(s => s.Label, s => s.EventId, StringComparer.OrdinalIgnoreCase);
            var accepted = new List<string>();
            var rejected = new List<string>();

            foreach (var (rawLabel, text, uncertain) in rows)
            {
                var label = NormaliseLabel(rawLabel);
                if (!byLabel.TryGetValue(label, out var eventId))
                {
                    rejected.Add(label);
                    continue;
                }

                doc.Ocr[eventId] = new OcrRecord
                {
                    EventId = eventId,
                    Text = text ?? string.Empty,
                    PageNumber = pageNumber,
                    Label = label,
                    EngineName = engineName,
                    ModelName = modelName,
                    Uncertain = uncertain,
                };
                accepted.Add(label);
            }

            // Aliased events share this page's bitmap: copy the text instead of re-reading it.
            int aliasFilled = FillAliases(doc);

            page.State = PageState.Submitted;
            page.LeaseOwner = null;
            page.LeaseExpiresAt = null;

            return new SubmitOutcome(pageNumber, accepted.Count, rejected, aliasFilled, doc.Pages.Count(p => p.State == PageState.Pending));
        });
    }

    /// <summary>Copies text from an already-recognised event to events sharing its bitmap.</summary>
    private static int FillAliases(TaskDocument doc)
    {
        int filled = 0;
        foreach (var (key, target) in doc.Aliases)
        {
            var parts = target.Split('|');
            if (parts.Length < 3) continue;

            var sourceEventId = parts[2];
            var sep = key.IndexOf('|');
            if (sep <= 0) continue;
            var aliasEventId = key[..sep];

            if (doc.Ocr.ContainsKey(aliasEventId)) continue;
            if (!doc.Ocr.TryGetValue(sourceEventId, out var source)) continue;

            doc.Ocr[aliasEventId] = new OcrRecord
            {
                EventId = aliasEventId,
                Text = source.Text,
                PageNumber = source.PageNumber,
                Label = source.Label,
                EngineName = source.EngineName + "+alias",
                ModelName = source.ModelName,
                Uncertain = source.Uncertain,
            };
            filled++;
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
            doc.Suggestions[suggestion.EventId] = suggestion;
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

    /// <summary>Builds the review view of one event, joining OCR, suggestion and manual text.</summary>
    public ReviewItem BuildReviewItem(TaskDocument doc, EventRecord evt)
    {
        var item = new ReviewItem
        {
            EventId = evt.EventId,
            StartPts = evt.StartPts,
            EndPts = evt.EndPts,
            SourceOrder = evt.SourceOrder,
        };

        if (doc.Ocr.TryGetValue(evt.EventId, out var ocr))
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

        if (doc.Suggestions.TryGetValue(evt.EventId, out var suggestion))
        {
            item.ProposedText = suggestion.ProposedText;
            item.ChangeReason = suggestion.ChangeReason;
            item.EvidenceType = suggestion.EvidenceType;
            if (!string.Equals(suggestion.ProposedText, item.OcrText, StringComparison.Ordinal))
                item.State = ReviewState.SuggestionProposed;
            else
                item.State = ReviewState.NoChange;
        }

        if (doc.Manual.TryGetValue(evt.EventId, out var manual))
        {
            item.FinalText = manual.FinalText;
            item.FinalOrigin = manual.Origin;
            item.DecidedAt = manual.DecidedAt;
            item.State = ReviewState.Confirmed;
        }

        return item;
    }

    public IReadOnlyList<ReviewItem> BuildReviewItems(TaskDocument doc)
        => doc.Events.OrderBy(e => e.SourceOrder).Select(e => BuildReviewItem(doc, e)).ToList();

    public ReviewSummary Summarise(string taskId)
        => ReviewSummariser.Summarise(BuildReviewItems(GetTask(taskId)));

    /// <summary>Records a human decision. This is the only path that writes final text.</summary>
    public void ApplyReviewDecision(string taskId, string eventId, ReviewDecision decision)
    {
        _store.Update(taskId, doc =>
        {
            if (decision.Kind == ReviewDecisionKind.Reset)
            {
                doc.Manual.Remove(eventId);
                return true;
            }

            // A decision records the text as it stood when the human made it. Accepting a
            // row that has no proposal therefore snapshots the OCR text instead of storing
            // an empty string: an empty FinalText only looks correct because the effective
            // text falls back to OCR, and that fallback would change the meaning of the
            // decision as soon as the OCR row is rewritten.
            var text = decision.Kind switch
            {
                ReviewDecisionKind.Accept => doc.Suggestions.TryGetValue(eventId, out var s)
                    ? s.ProposedText
                    : doc.Ocr.TryGetValue(eventId, out var accepted) ? accepted.Text : string.Empty,
                ReviewDecisionKind.Reject => doc.Ocr.TryGetValue(eventId, out var o) ? o.Text : string.Empty,
                ReviewDecisionKind.Edit => decision.Text ?? string.Empty,
                _ => string.Empty,
            };

            doc.Manual[eventId] = new ManualRecord
            {
                EventId = eventId,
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
                if (!doc.Suggestions.TryGetValue(eventId, out var suggestion)) continue;
                doc.Manual[eventId] = new ManualRecord
                {
                    EventId = eventId,
                    FinalText = suggestion.ProposedText,
                    Origin = TextOrigin.Manual,
                    Note = "bulk-accept",
                    DecidedAt = DateTimeOffset.UtcNow,
                };
                applied++;
            }
            return applied;
        });
    }

    /// <summary>
    /// Writes the SRT. With <paramref name="allowUnconfirmed"/> false a row that no human
    /// has decided on is refused rather than silently exported: the whole review model
    /// exists so that unreviewed text cannot pass for reviewed text.
    /// </summary>
    public ExportOutcome ExportSrt(string taskId, string? outputPath = null, bool allowUnconfirmed = true)
    {
        var doc = GetTask(taskId);
        var items = BuildReviewItems(doc);

        if (!allowUnconfirmed)
        {
            int pending = items.Count(i => !i.IsConfirmed && !string.IsNullOrWhiteSpace(i.EffectiveText));
            if (pending > 0)
                throw new InvalidOperationException(
                    $"{pending} rows have no human decision; confirm them or export with allowUnconfirmed");
        }

        var lines = new List<FinalLine>();
        int skipped = 0, unconfirmed = 0;

        foreach (var item in items)
        {
            var text = item.EffectiveText;
            if (string.IsNullOrWhiteSpace(text)) { skipped++; continue; }
            if (!item.IsConfirmed) unconfirmed++;

            lines.Add(new FinalLine(
                new SubtitleEvent
                {
                    EventId = item.EventId,
                    StartPts = item.StartPts,
                    EndPts = item.EndPts,
                    CompositionNumber = 0,
                    SourceOrder = item.SourceOrder,
                    State = CompositionState.Normal,
                    VideoWidth = doc.VideoWidth,
                    VideoHeight = doc.VideoHeight,
                },
                text,
                item.IsConfirmed));
        }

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

        // CreateTask writes a fresh document, which briefly loses the OCR rows. A crash in
        // that window would discard reviewed text, so the old document stays on disk as a
        // backup until the restore has landed.
        var taskFile = Path.Combine(before.WorkDirectory, "task.json");
        var backup = Path.Combine(before.WorkDirectory, "task.json.before-rebuild");
        if (File.Exists(taskFile)) File.Copy(taskFile, backup, overwrite: true);

        // Compose into the same task directory: the old page images are rewritten, and any
        // page file whose hash is unchanged keeps its bytes.
        var created = CreateTask(before.SourcePath, taskId,
            new TaskBuildOptions { Layout = layout, WriteRegionImages = before.Events.Any(e => e.CropPath is not null) });

        int kept = 0;
        _store.Update(taskId, doc =>
        {
            var live = doc.Events.Select(e => e.EventId).ToHashSet(StringComparer.Ordinal);

            foreach (var (eventId, ocr) in before.Ocr)
            {
                if (!live.Contains(eventId)) continue;
                doc.Ocr[eventId] = new OcrRecord
                {
                    EventId = eventId,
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

        if (File.Exists(backup)) File.Delete(backup);

        return new RebuildResult(taskId, created.Pages, created.Regions, DescribeLayout(layout), kept);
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
        var byEvent = doc.Ocr.Values.ToDictionary(o => o.EventId, o => o, StringComparer.Ordinal);

        var result = new List<PageCoverage>();

        foreach (var page in doc.Pages.OrderBy(p => p.PageNumber))
        {
            int slots = page.Slots.Count;
            if (slots == 0) continue;

            int filled = page.Slots.Count(s => byEvent.ContainsKey(s.EventId) && !string.IsNullOrWhiteSpace(byEvent[s.EventId].Text));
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

    /// <summary>Pages where not one slot has text: work that has not been started.</summary>
    public int CountUnreadPages(string taskId)
    {
        var doc = GetTask(taskId);
        var withText = doc.Ocr.Values
            .Where(o => !string.IsNullOrWhiteSpace(o.Text))
            .Select(o => o.EventId)
            .ToHashSet(StringComparer.Ordinal);

        return doc.Pages.Count(p => p.Slots.Count > 0 && !p.Slots.Any(s => withText.Contains(s.EventId)));
    }

    /// <summary>Removes a task and everything it wrote. Used by the task list, not by review.</summary>
    public void DeleteTask(string taskId)
    {
        if (!_store.Exists(taskId)) throw new InvalidOperationException($"task not found: {taskId}");
        _store.Delete(taskId);
    }

    public string PreviewSrt(string taskId)
    {
        var doc = GetTask(taskId);
        var items = BuildReviewItems(doc);
        var lines = items
            .Where(i => !string.IsNullOrWhiteSpace(i.EffectiveText))
            .Select(i => new FinalLine(
                new SubtitleEvent
                {
                    EventId = i.EventId,
                    StartPts = i.StartPts,
                    EndPts = i.EndPts,
                    CompositionNumber = 0,
                    SourceOrder = i.SourceOrder,
                    State = CompositionState.Normal,
                    VideoWidth = doc.VideoWidth,
                    VideoHeight = doc.VideoHeight,
                },
                i.EffectiveText,
                i.IsConfirmed))
            .ToList();
        return SrtWriter.Build(lines);
    }
}

public sealed record PageCoverage(int PageNumber, int Slots, int Filled, double Coverage, string State);

public sealed record RebuildResult(string TaskId, int Pages, int Slots, string LayoutName, int EventsKept);

public sealed record SubmitOutcome(int PageNumber, int Accepted, IReadOnlyList<string> Rejected, int AliasesFilled, int RemainingPages);

public sealed record ExportOutcome(string Path, int Cues, int Skipped, int Unconfirmed, int Issues);

public enum ReviewDecisionKind
{
    Accept,
    Reject,
    Edit,
    Reset,
}

public sealed record ReviewDecision(ReviewDecisionKind Kind, string? Text = null, string? Note = null);
