namespace SupOCR.Ocr;

/// <summary>Where a printed label sits on the page, so a coordinate answer can be mapped.</summary>
public sealed record OcrSlotHint(string Label, int TopPx, int BottomPx);

/// <summary>One page handed to an OCR engine: the image plus the labels printed on it.</summary>
public sealed class OcrPageRequest
{
    public required int PageNumber { get; init; }
    public required byte[] ImageBytes { get; init; }
    public required string MimeType { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required IReadOnlyList<string> Labels { get; init; }

    /// <summary>
    /// Vertical extent of each slot in page pixels. A layout-aware engine returns boxes
    /// instead of echoing labels, and those boxes are only usable if we know where the
    /// slots are.
    /// </summary>
    public IReadOnlyList<OcrSlotHint> Slots { get; init; } = Array.Empty<OcrSlotHint>();
}

/// <summary>One recognised line, keyed by the label printed beside it.</summary>
public sealed record OcrLine(string Label, string Text, string? Uncertain = null);

public sealed class OcrPageResult
{
    public required int PageNumber { get; init; }
    public required IReadOnlyList<OcrLine> Lines { get; init; }
    public required string EngineName { get; init; }
    public string? ModelName { get; init; }
    public string? RawResponse { get; init; }

    /// <summary>True when the engine reported the page hit an output limit.</summary>
    public bool Truncated { get; init; }
}

public sealed record OcrEngineOptions
{
    public required string Endpoint { get; init; }
    public required string Model { get; init; }
    public string? ApiKey { get; init; }
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(120);
    public int MaxRetries { get; init; } = 2;

    /// <summary>Optional extra instructions appended to the built-in prompt.</summary>
    public string? ExtraInstruction { get; init; }
}

/// <summary>
/// A vision OCR engine. Implementations receive a composed page and answer per label;
/// they never see the timeline and cannot influence it.
/// </summary>
public interface IOcrEngine
{
    string Name { get; }

    /// <summary>
    /// How many slots this engine reads reliably on one page.
    ///
    /// A chat model has to emit one row per slot and follow the label contract, so its
    /// accuracy falls as the page grows: longer answers mean more chances to skip a row,
    /// drift a label, or hit an output limit. A document OCR model returns everything on
    /// the page with coordinates and has no per-row instruction to follow. The two
    /// therefore want different page sizes, and the number lives with the engine.
    /// </summary>
    int PreferredSlotsPerPage { get; }

    Task<OcrPageResult> ReadPageAsync(OcrPageRequest page, CancellationToken cancellationToken);
}
