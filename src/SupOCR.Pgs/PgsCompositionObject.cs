using SupOCR.Domain;

namespace SupOCR.Pgs;

/// <summary>One entry of the PCS composition object list.</summary>
public readonly record struct CompositionObject(
    int ObjectId,
    int WindowId,
    bool Cropped,
    Rect Crop)
{
    /// <summary>
    /// Placement origin in video coordinates.
    ///
    /// A cropped object's rectangle is an offset inside its window, so the two add up. An
    /// uncropped object is placed at the window origin; the PCS x/y fields exist there too,
    /// but every stream seen so far carries zero and the window is authoritative.
    /// </summary>
    public static int OriginX(CompositionObject o, Rect window) => window.X + (o.Cropped ? o.Crop.X : 0);

    public static int OriginY(CompositionObject o, Rect window) => window.Y + (o.Cropped ? o.Crop.Y : 0);
}
