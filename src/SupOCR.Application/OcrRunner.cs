using SupOCR.Ocr;

namespace SupOCR.Application;

public sealed record OcrRunOptions
{
    /// <summary>Pages processed in parallel. Kept low: page images are large and the
    /// endpoint is usually rate limited before it is CPU limited.</summary>
    public int Concurrency { get; init; } = 2;

    /// <summary>Hard stop after this many pages, so a misconfiguration cannot spend
    /// an unbounded amount before anyone notices.</summary>
    public int MaxPages { get; init; } = 500;

    /// <summary>Optional page limit for a trial run.</summary>
    public int? LimitPages { get; init; }

    /// <summary>Stop the run when this fraction of the last pages produced no lines.</summary>
    public double AbortBelowLineCoverage { get; init; } = 0.2;
}

public sealed record OcrRunProgress(int PagesDone, int PagesTotal, int EventsFilled, int EventsEmpty);

public sealed record OcrRunResult(
    int PagesProcessed,
    int EventsFilled,
    int EventsEmpty,
    int PagesFailed,
    IReadOnlyList<string> Failures);

/// <summary>
/// Runs the direct API path over pending pages.
///
/// This is the fallback when no agent is driving the task. It takes the same lease the
/// agent would, so both channels can interleave on one task without fighting over pages,
/// and it records results through the same service call, so nothing downstream can tell
/// which channel produced a line.
/// </summary>
public sealed class OcrRunner
{
    private readonly TaskService _service;
    private readonly IOcrEngine _engine;

    public OcrRunner(TaskService service, IOcrEngine engine)
    {
        _service = service;
        _engine = engine;
    }

    public async Task<OcrRunResult> RunAsync(
        string taskId,
        OcrRunOptions? options,
        IProgress<OcrRunProgress>? progress,
        CancellationToken cancellationToken)
    {
        options ??= new OcrRunOptions();

        var task = _service.GetTask(taskId);
        int total = task.Pages.Count;
        int budget = Math.Min(options.MaxPages, options.LimitPages ?? options.MaxPages);
        int window = Math.Max(1, options.Concurrency);

        int processed = 0, filled = 0, empty = 0, failed = 0;
        var failures = new List<string>();

        // A failed page goes back to pending so a later run can retry it, but inside this
        // run it must not be handed out again: one broken page would otherwise consume the
        // whole budget and starve every page after it.
        var attempted = new HashSet<int>();

        // Pages are leased a window at a time and read in parallel. Leasing stays sequential
        // because it mutates the task document; only the network calls overlap, which is
        // where the time actually goes.
        while (processed < budget)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var chunk = new List<PageHandout>();

            // Pages already counted against the budget are excluded from leasing; pages merely
            // in flight are not, because a page released at the budget boundary has to be
            // readable by the next run of this loop.
            while (chunk.Count < window && processed + chunk.Count < budget)
            {
                var handout = _service.LeaseNextPage(taskId, "direct-api", TimeSpan.FromMinutes(10), attempted);
                if (handout is null) break;
                chunk.Add(handout);
            }

            if (chunk.Count == 0) break;

            var results = await Task.WhenAll(chunk.Select(h => ReadOneAsync(taskId, h.Page, cancellationToken)));

            bool stop = false;
            bool cancelled = false;

            // The token of the composition this chunk was leased from travels with every
            // submit, so a page set replaced mid-run is refused instead of mislabelled.
            string compositionToken = chunk[0].CompositionToken;

            foreach (var (page, result, error) in results)
            {
                if (error is OperationCanceledException)
                {
                    // The page goes back to pending and is NOT marked attempted: a cancelled
                    // run did not handle it, and a later run must be free to read it.
                    _service.ReleasePage(taskId, page.PageNumber);
                    cancelled = true;
                    continue;
                }

                if (error is not null)
                {
                    // A failed page goes back to pending so a later run retries it; it is not
                    // marked done, because a silent skip would leave a hole in the SRT. It IS
                    // marked attempted, or this loop would lease it again immediately and
                    // burn the entire budget on one broken page.
                    _service.ReleasePage(taskId, page.PageNumber);
                    attempted.Add(page.PageNumber);
                    failed++;
                    failures.Add($"page {page.PageNumber}: {error.Message}");
                    processed++;
                    continue;
                }

                var rows = result!.Lines.Select(l => (l.Label, l.Text, l.Uncertain)).ToList();
                var outcome = _service.SubmitPageOcr(taskId, page.PageNumber, rows,
                    result.EngineName, result.ModelName, compositionToken);

                attempted.Add(page.PageNumber);
                filled += outcome.Accepted;
                empty += page.Slots.Count - outcome.Accepted;
                processed++;

                progress?.Report(new OcrRunProgress(processed, total, filled, empty));

                // Coverage floor: a page that returns nothing usually means the endpoint is
                // returning an error body or the prompt lost the image, not that it is blank.
                double coverage = page.Slots.Count == 0 ? 1 : (double)outcome.Accepted / page.Slots.Count;
                if (page.Slots.Count > 0 && coverage < options.AbortBelowLineCoverage)
                {
                    failures.Add($"page {page.PageNumber}: only {outcome.Accepted}/{page.Slots.Count} lines came back; stopping");
                    stop = true;
                }
            }

            if (cancelled) cancellationToken.ThrowIfCancellationRequested();
            if (stop) break;
        }

        return new OcrRunResult(processed, filled, empty, failed, failures);
    }

    /// <summary>
    /// Reads one leased page. Failures are returned rather than thrown so a whole window of
    /// pages is not abandoned because one of them failed.
    /// </summary>
    private async Task<(PageRecord Page, OcrPageResult? Result, Exception? Error)> ReadOneAsync(
        string taskId, PageRecord page, CancellationToken cancellationToken)
    {
        try
        {
            var doc = _service.GetTask(taskId);
            var path = _service.GetPageImagePath(doc, page);
            var bytes = await File.ReadAllBytesAsync(path, cancellationToken);

            var result = await _engine.ReadPageAsync(new OcrPageRequest
            {
                PageNumber = page.PageNumber,
                ImageBytes = bytes,
                MimeType = "image/png",
                Width = page.Width,
                Height = page.Height,
                Labels = page.Slots.Select(s => s.Label).ToList(),
                Slots = SlotHints(page),
            }, cancellationToken);

            return (page, result, null);
        }
        // Cancellation is reported as a value, not thrown: a page that was cancelled inside
        // a window must not abandon the pages beside it that already came back.
        catch (Exception ex)
        {
            return (page, null, ex);
        }
    }

    /// <summary>
    /// Slot geometry for a layout-aware engine.
    ///
    /// A task built before geometry was recorded reports zero extents; handing those to a
    /// box mapper would put every line on the first slot. Returning nothing makes the
    /// engine fall back to its order check, which refuses a page instead of miscasting it.
    /// </summary>
    private static IReadOnlyList<OcrSlotHint> SlotHints(PageRecord page)
    {
        if (page.Slots.Count == 0) return Array.Empty<OcrSlotHint>();
        if (page.Slots.Any(s => s.BottomPx <= s.TopPx)) return Array.Empty<OcrSlotHint>();

        return page.Slots.Select(s => new OcrSlotHint(s.Label, s.TopPx, s.BottomPx)).ToList();
    }
}
