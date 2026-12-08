namespace SupOCR.Domain;

/// <summary>One region placed on an OCR page, with the label the model must echo back.</summary>
public sealed class PlacedSlot
{
    /// <summary>Label printed next to the slot, e.g. "#012". This is the mapping key.</summary>
    public required string Label { get; init; }

    /// <summary>1-based position inside the page; pages are numbered independently.</summary>
    public required int SlotNumber { get; init; }

    public required string EventId { get; init; }
    public required int RegionIndex { get; init; }
    public required string ImageHash { get; init; }

    /// <summary>Where the slot's pixels ended up on the page, in page coordinates.</summary>
    public required Rect PageRect { get; init; }

    /// <summary>Rectangle the text was drawn into, excluding the label column.</summary>
    public required Rect TextRect { get; init; }

    /// <summary>Scale actually applied to the source region.</summary>
    public required double Scale { get; init; }

    /// <summary>
    /// Lines of text this slot's picture actually holds, measured from its ink.
    ///
    /// Recorded at composition time because it is the only independent evidence that a
    /// transcription belongs to the picture it claims: a one-band slot cannot hold two lines,
    /// so a two-line reading for it came from somewhere else.
    /// </summary>
    public int InkBands { get; init; }
}

/// <summary>A composed page of stacked schedule-ready subtitle regions.</summary>
public sealed class OcrPage
{
    public required int PageNumber { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required string ImageHash { get; init; }
    public required IReadOnlyList<PlacedSlot> Slots { get; init; }

    /// <summary>Relative path of the composed PNG.</summary>
    public required string ImagePath { get; init; }
}
