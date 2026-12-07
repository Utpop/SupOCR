using SupOCR.Domain;

namespace SupOCR.Pgs;

/// <summary>One entry of the PCS composition object list.</summary>
public readonly record struct CompositionObject(
    int ObjectId,
    int WindowId,
    bool Cropped,
    Rect Crop)
{
    /// <summary>Placement origin: crop origin when cropped, otherwise the window origin.</summary>
    public static int OriginX(CompositionObject o, Rect window) => o.Cropped ? o.Crop.X : window.X;
    public static int OriginY(CompositionObject o, Rect window) => o.Cropped ? o.Crop.Y : window.Y;
}
