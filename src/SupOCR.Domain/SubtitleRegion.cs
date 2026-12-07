namespace SupOCR.Domain;

/// <summary>
/// A contiguous piece of visible text inside one subtitle event.
/// A single event can carry several regions (a top note and a bottom dialogue line,
/// for example); OCR must see them separately or the two blocks get glued together.
/// </summary>
public sealed class SubtitleRegion
{
    public required string EventId { get; init; }
    public required int RegionIndex { get; init; }

    /// <summary>Bounding box in video coordinates.</summary>
    public required Rect Bounds { get; init; }

    /// <summary>SHA-256 of this region's cropped RGBA pixels.</summary>
    public required string ImageHash { get; init; }

    /// <summary>
    /// Tolerant ink-shape identity. Used to recognise that two frames show the same text
    /// (a fade-in, a repeated sign) even when colour and alpha differ.
    /// </summary>
    public required ShapeSignature Shape { get; init; }

    public required int Width { get; init; }
    public required int Height { get; init; }

    /// <summary>Estimated glyph height in pixels, used to normalise page scaling.</summary>
    public int EstimatedGlyphHeight { get; init; }

    public override string ToString() => $"{EventId}#{RegionIndex} {Bounds}";
}
