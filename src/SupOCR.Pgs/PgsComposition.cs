using SupOCR.Domain;

namespace SupOCR.Pgs;

/// <summary>A parsed PCS plus the palette/window/object state that display set established.</summary>
public sealed record PgsComposition
{
    public required long Pts { get; init; }
    public required int CompositionNumber { get; init; }
    public required CompositionState State { get; init; }
    public required int VideoWidth { get; init; }
    public required int VideoHeight { get; init; }
    public required double FrameRate { get; init; }
    public required bool PaletteUpdateOnly { get; init; }
    public required int PaletteId { get; init; }
    public required IReadOnlyList<CompositionObject> Objects { get; init; }

    /// <summary>
    /// Window rectangles live on <see cref="DisplaySet"/>, which is what the compositor and
    /// the region extractor read. A second copy here was never read and only served as a
    /// chance for the two to disagree.
    /// </summary>
    public required long SourceOrder { get; init; }

    public bool IsEmpty => Objects.Count == 0;
}
