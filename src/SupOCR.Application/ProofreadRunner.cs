using SupOCR.Ocr;

namespace SupOCR.Application;

public sealed record ProofreadRunOptions
{
    /// <summary>Only events whose OCR text exists and has not been decided yet are sent.</summary>
    public bool OnlyUndecided { get; init; } = true;

    /// <summary>Skip events that already carry a proposal, so a rerun does not churn.</summary>
    public bool SkipAlreadyProposed { get; init; } = true;

    /// <summary>Hard stop, so a misconfiguration cannot bill an unbounded run.</summary>
    public int MaxEvents { get; init; } = 5000;

    /// <summary>Stop when this many requests in a row failed.</summary>
    public int MaxConsecutiveFailures { get; init; } = 2;
}

public sealed record ProofreadRunResult(
    int EventsConsidered,
    int RequestsSent,
    int ProposalsStored,
    int Failures,
    IReadOnlyList<string> Messages);

/// <summary>
/// Runs a proofreading engine over stored OCR text and records proposals.
///
/// It never writes final text and never touches a timestamp; it can only add rows to
/// <see cref="TaskDocument.Suggestions"/>. A run that fails midway leaves the task exactly
/// as usable as it was before, which is why proposals are stored one batch at a time rather
/// than held back until the end.
/// </summary>
public sealed class ProofreadRunner
{
    private readonly TaskService _service;
    private readonly IProofreadingEngine _engine;

    public ProofreadRunner(TaskService service, IProofreadingEngine engine)
    {
        _service = service;
        _engine = engine;
    }

    public async Task<ProofreadRunResult> RunAsync(
        string taskId,
        ProofreadRunOptions? options,
        CancellationToken cancellationToken)
    {
        options ??= new ProofreadRunOptions();

        var task = _service.GetTask(taskId);

        // One candidate per stored row, not per event. Indexing by event id threw on a
        // two-block event (its second row is keyed "id^1") and, before that, silently picked
        // whichever block happened to be stored under the plain id.
        var candidates = task.Ocr
            .Where(kv => !string.IsNullOrWhiteSpace(kv.Value.Text))
            .Select(kv => kv.Value)
            .Where(ocr => !options.OnlyUndecided || !task.Manual.ContainsKey(OcrRecord.KeyOf(ocr)))
            .Where(ocr => !options.SkipAlreadyProposed || !task.Suggestions.ContainsKey(OcrRecord.KeyOf(ocr)))
            .OrderBy(ocr => task.Events.FirstOrDefault(e => e.EventId == ocr.EventId)?.SourceOrder ?? int.MaxValue)
            .ThenBy(ocr => ocr.RegionIndex)
            .Take(Math.Max(0, options.MaxEvents))
            .Select(ocr => new ProofreadItem(ocr.EventId, ocr.RegionIndex, ocr.Text, ocr.Uncertain))
            .ToList();

        if (candidates.Count == 0)
            return new ProofreadRunResult(0, 0, 0, 0, Array.Empty<string>());

        int batchSize = Math.Max(1, _engine.PreferredBatchSize);
        int sent = 0, stored = 0, failures = 0, consecutive = 0;
        var messages = new List<string>();

        for (int start = 0; start < candidates.Count; start += batchSize)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var batch = candidates.Skip(start).Take(batchSize).ToList();
            sent++;

            IReadOnlyList<ProofreadSuggestion> suggestions;
            try
            {
                suggestions = await _engine.ProofreadAsync(batch, cancellationToken);
                consecutive = 0;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                failures++;
                consecutive++;
                messages.Add($"batch {start / batchSize + 1}: {ex.Message}");

                if (consecutive >= Math.Max(1, options.MaxConsecutiveFailures))
                {
                    messages.Add($"stopped after {consecutive} consecutive failures; {stored} proposals kept");
                    break;
                }
                continue;
            }

            foreach (var suggestion in suggestions)
            {
                _service.StoreSuggestion(taskId, new SuggestionRecord
                {
                    EventId = suggestion.EventId,
                    RegionIndex = suggestion.RegionIndex,
                    ProposedText = suggestion.ProposedText,
                    ChangeReason = suggestion.Reason ?? "proofreading",
                    EvidenceType = "TextOnlyReview",
                    EngineName = _engine.Name,
                    ModelName = null,
                });
                stored++;
            }
        }

        return new ProofreadRunResult(candidates.Count, sent, stored, failures, messages);
    }
}
