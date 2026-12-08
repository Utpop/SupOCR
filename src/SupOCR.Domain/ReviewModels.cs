namespace SupOCR.Domain;

/// <summary>Where a piece of text came from. Kept separate so a suggestion never looks like a fact.</summary>
public enum TextOrigin
{
    None,
    Ocr,
    AiSuggestion,
    Manual,
}

/// <summary>Review state of one event. Drives filtering in the review UI.</summary>
public enum ReviewState
{
    Pending,
    OcrFailed,
    OcrUncertain,
    SuggestionProposed,
    NoChange,
    Confirmed,
    Rejected,
}

/// <summary>
/// The three texts that must never be collapsed into one:
/// what OCR read, what a model proposed, and what a human accepted.
/// </summary>
public sealed class ReviewItem
{
    public required string EventId { get; init; }

    /// <summary>
    /// Which visual block of the event this row carries. Zero for a normal subtitle; a
    /// non-zero value for the second block of an event that holds two (a top note above a
    /// dialogue line). Each block is reviewed separately and joined back into one cue.
    /// </summary>
    public int RegionIndex { get; init; }

    /// <summary>Stable row key. Region 0 keeps the plain event id for backward compatibility.</summary>
    public string Key => RegionIndex <= 0 ? EventId : EventId + "^" + RegionIndex;

    public required long StartPts { get; init; }
    public required long EndPts { get; init; }
    public required int SourceOrder { get; init; }

    /// <summary>Text returned by the OCR pass, untouched by review.</summary>
    public string OcrText { get; set; } = string.Empty;

    /// <summary>Text proposed by AI proofreading; empty when nothing was proposed.</summary>
    public string ProposedText { get; set; } = string.Empty;

    /// <summary>Human decision. This is the only field that reaches the SRT.</summary>
    public string FinalText { get; set; } = string.Empty;

    public TextOrigin FinalOrigin { get; set; } = TextOrigin.None;
    public ReviewState State { get; set; } = ReviewState.Pending;
    /// <summary>
    /// Relative path of this row's own crop, so the picture a reviewer checks is the block the
    /// text came from. One crop per event showed only the top block, which made the second
    /// block impossible to verify and easy to accept on faith.
    /// </summary>
    public string? CropPath { get; set; }

    /// <summary>
    /// Set when this row's text was copied from an identical bitmap belonging to another event,
    /// so the review pane can say where the picture actually is.
    /// </summary>
    public string? AliasSourceEventId { get; set; }

    public string? ChangeReason { get; set; }
    public string? UncertainCharacters { get; set; }
    public string? EvidenceType { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }

    /// <summary>Text an export would write: human decision if present, else OCR text.</summary>
    public string EffectiveText => FinalOrigin == TextOrigin.Manual && FinalText.Length > 0
        ? FinalText
        : OcrText;

    /// <summary>True when a human explicitly accepted or edited this row.</summary>
    public bool IsConfirmed => FinalOrigin == TextOrigin.Manual;

    public void AcceptSuggestion()
    {
        if (ProposedText.Length == 0) return;
        FinalText = ProposedText;
        FinalOrigin = TextOrigin.Manual;
        State = ReviewState.Confirmed;
        DecidedAt = DateTimeOffset.UtcNow;
    }

    public void RejectSuggestion()
    {
        ProposedText = string.Empty;
        ChangeReason = null;
        FinalText = OcrText;
        FinalOrigin = TextOrigin.Manual;
        State = ReviewState.Rejected;
        DecidedAt = DateTimeOffset.UtcNow;
    }

    public void EditManually(string text)
    {
        // An empty edit is not a confirmation: it would quietly authorise a blank cue.
        if (string.IsNullOrWhiteSpace(text))
        {
            ResetToOcr();
            return;
        }

        FinalText = text;
        FinalOrigin = TextOrigin.Manual;
        State = ReviewState.Confirmed;
        DecidedAt = DateTimeOffset.UtcNow;
    }

    public void ResetToOcr()
    {
        FinalText = string.Empty;
        FinalOrigin = TextOrigin.None;
        State = ReviewState.Pending;
        DecidedAt = null;
    }
}

/// <summary>Progress counters used by both the UI and the export gate.</summary>
public readonly record struct ReviewSummary(
    int Total,
    int Confirmed,
    int Pending,
    int OcrFailed,
    int OcrUncertain,
    int WithSuggestion,
    int MissingText)
{
    public double CompletionRatio => Total == 0 ? 1 : (double)Confirmed / Total;
}
