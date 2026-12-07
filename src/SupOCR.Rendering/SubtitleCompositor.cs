using SupOCR.Domain;
using SupOCR.Pgs;

namespace SupOCR.Rendering;

/// <summary>
/// Composites one display set into a single RGBA bitmap in video coordinates.
/// This is what makes "object" and "subtitle event" different things: many objects
/// (and many windows) can land on one screen at the same time.
/// </summary>
public static class SubtitleCompositor
{
    public static RgbaImage Render(DisplaySet set, out IReadOnlyList<string> issues)
    {
        var problems = new List<string>();
        var comp = set.Composition;

        int w = Math.Max(1, comp.VideoWidth);
        int h = Math.Max(1, comp.VideoHeight);
        var canvas = new RgbaImage(w, h);

        foreach (var co in comp.Objects)
        {
            if (!set.Objects.TryGetValue(co.ObjectId, out var obj))
            {
                problems.Add($"object {co.ObjectId} referenced but not defined");
                continue;
            }

            if (!set.Windows.TryGetValue(co.WindowId, out var window) && !co.Cropped)
            {
                problems.Add($"window {co.WindowId} referenced but not defined");
                continue;
            }

            int originX = co.Cropped ? co.Crop.X : window.X;
            int originY = co.Cropped ? co.Crop.Y : window.Y;

            for (int y = 0; y < obj.Height; y++)
            {
                int dy = originY + y;
                if (dy < 0 || dy >= h) continue;

                for (int x = 0; x < obj.Width; x++)
                {
                    int dx = originX + x;
                    if (dx < 0 || dx >= w) continue;

                    byte entry = obj.Pixels[y * obj.Width + x];
                    if (entry == 0) continue;
                    if (set.Palette is null || !set.Palette.TryGet(entry, out var colour)) continue;
                    if (colour.A == 0) continue;

                    int p = (dy * w + dx) * 4;
                    canvas.Pixels[p] = colour.R;
                    canvas.Pixels[p + 1] = colour.G;
                    canvas.Pixels[p + 2] = colour.B;
                    canvas.Pixels[p + 3] = colour.A;
                }
            }
        }

        issues = problems;
        return canvas;
    }

    /// <summary>Render + crop to visible content in one step, which is what OCR wants.</summary>
    public static (RgbaImage image, Rect bounds, IReadOnlyList<string> issues) RenderCropped(DisplaySet set)
    {
        var full = Render(set, out var issues);
        var bounds = full.GetContentBounds();
        if (bounds.IsEmpty) return (new RgbaImage(1, 1), default, issues);
        return (full.Crop(bounds), bounds, issues);
    }
}
