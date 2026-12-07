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
    public required IReadOnlyDictionary<int, Rect> Windows { get; init; }
    public required long SourceOrder { get; init; }

    public bool IsEmpty => Objects.Count == 0;
}
