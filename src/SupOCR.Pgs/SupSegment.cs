using SupOCR.Domain;

namespace SupOCR.Pgs;

/// <summary>One raw SUP segment. The SUP container is simply a flat sequence of these.</summary>
public readonly struct SupSegment
{
    public required long RawPts { get; init; }
    public required long RawDts { get; init; }
    public required SegmentType Type { get; init; }
    public required int DeclaredSize { get; init; }
    public required byte[] Data { get; init; }
    public required long FileOffset { get; init; }

    public override string ToString() => $"{Type} pts={RawPts} size={DeclaredSize}";
}
