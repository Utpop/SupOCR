using SupOCR.Domain;

namespace SupOCR.Pgs;

/// <summary>One complete display set: a PCS with the palette, windows and objects it needs.</summary>
public sealed class DisplaySet
{
    public required PgsComposition Composition { get; init; }
    public PgsPalette? Palette { get; init; }
    public required IReadOnlyDictionary<int, Rect> Windows { get; init; }
    public required IReadOnlyDictionary<int, PgsObject> Objects { get; init; }
    public required long Pts { get; init; }

    public bool IsEmpty => Composition.Objects.Count == 0;
}
