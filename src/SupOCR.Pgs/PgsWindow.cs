using SupOCR.Domain;

namespace SupOCR.Pgs;

/// <summary>A display window declared by a WDS.</summary>
public readonly record struct PgsWindow(int WindowId, Rect Bounds);
