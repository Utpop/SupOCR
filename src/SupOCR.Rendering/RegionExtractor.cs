using System.Security.Cryptography;
using SupOCR.Domain;
using SupOCR.Pgs;

namespace SupOCR.Rendering;

/// <summary>Extracted region plus its pixels, ready to be written to disk or a page.</summary>
public sealed class RegionCrop
{
    public required SubtitleRegion Region { get; init; }
    public required RgbaImage Image { get; init; }
}

/// <summary>
/// Splits a composited display set into text regions.
///
/// Strategy: render each PCS object with its own placement, take that object's visible
/// bounds, then merge bounds that belong to the same visual block (vertical gap smaller
/// than one glyph height and horizontal overlap). This keeps a two-line subtitle as one
/// region while separating a top note from a bottom dialogue line.
/// </summary>
public static class RegionExtractor
{
    public static IReadOnlyList<RegionCrop> Extract(DisplaySet set, out IReadOnlyList<string> issues)
    {
        var problems = new List<string>();
        var comp = set.Composition;
        int w = Math.Max(1, comp.VideoWidth);
        int h = Math.Max(1, comp.VideoHeight);

        var perObject = new List<Rect>();

        foreach (var co in comp.Objects)
        {
            if (!set.Objects.TryGetValue(co.ObjectId, out var obj))
            {
                problems.Add($"object {co.ObjectId} referenced but not defined");
                continue;
            }

            bool haveWindow = set.Windows.TryGetValue(co.WindowId, out var window);
            if (!haveWindow && !co.Cropped)
            {
                problems.Add($"window {co.WindowId} referenced but not defined");
                continue;
            }

            int originX = co.Cropped ? co.Crop.X : window.X;
            int originY = co.Cropped ? co.Crop.Y : window.Y;

            int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;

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
                    if (set.Palette is null || !set.Palette.TryGet(entry, out var c)) continue;
                    if (c.A == 0) continue;

                    if (dx < minX) minX = dx;
                    if (dx > maxX) maxX = dx;
                    if (dy < minY) minY = dy;
                    if (dy > maxY) maxY = dy;
                }
            }

            if (maxX < 0) continue;
            perObject.Add(Rect.FromBounds(minX, minY, maxX + 1, maxY + 1));
        }

        issues = problems;
        if (perObject.Count == 0) return Array.Empty<RegionCrop>();

        var merged = MergeBlocks(perObject.OrderBy(r => r.Y).ThenBy(r => r.X).ToList());

        var full = SubtitleCompositor.Render(set, out _);
        var result = new List<RegionCrop>(merged.Count);

        for (int i = 0; i < merged.Count; i++)
        {
            var bounds = merged[i].Intersect(new Rect(0, 0, w, h));
            if (bounds.IsEmpty) continue;

            var crop = full.Crop(bounds);
            var hash = Convert.ToHexString(SHA256.HashData(crop.Pixels)).ToLowerInvariant();
            var shape = ShapeHasher.Build(crop);

            result.Add(new RegionCrop
            {
                Region = new SubtitleRegion
                {
                    EventId = string.Empty,
                    RegionIndex = i,
                    Bounds = bounds,
                    ImageHash = hash,
                    Shape = shape,
                    Width = crop.Width,
                    Height = crop.Height,
                    EstimatedGlyphHeight = EstimateGlyphHeight(crop),
                },
                Image = crop,
            });
        }

        return result;
    }

    /// <summary>Merge rectangles that form one visual text block.</summary>
    private static List<Rect> MergeBlocks(List<Rect> boxes)
    {
        var clusters = new List<Rect>();

        foreach (var box in boxes)
        {
            int hit = -1;
            for (int i = 0; i < clusters.Count; i++)
            {
                if (ShouldMerge(clusters[i], box)) { hit = i; break; }
            }

            if (hit < 0)
            {
                clusters.Add(box);
            }
            else
            {
                var c = clusters[hit];
                clusters[hit] = Rect.FromBounds(
                    Math.Min(c.X, box.X), Math.Min(c.Y, box.Y),
                    Math.Max(c.Right, box.Right), Math.Max(c.Bottom, box.Bottom));
            }
        }

        // A merge can make a previously separate pair adjacent; repeat until stable.
        bool changed = true;
        while (changed)
        {
            changed = false;
            for (int i = 0; i < clusters.Count && !changed; i++)
            {
                for (int j = i + 1; j < clusters.Count; j++)
                {
                    if (!ShouldMerge(clusters[i], clusters[j])) continue;
                    var a = clusters[i];
                    var b = clusters[j];
                    clusters[i] = Rect.FromBounds(
                        Math.Min(a.X, b.X), Math.Min(a.Y, b.Y),
                        Math.Max(a.Right, b.Right), Math.Max(a.Bottom, b.Bottom));
                    clusters.RemoveAt(j);
                    changed = true;
                    break;
                }
            }
        }

        return clusters;
    }

    private static bool ShouldMerge(Rect a, Rect b)
    {
        int gapY = Math.Max(0, Math.Max(a.Y - b.Bottom, b.Y - a.Bottom));
        int overlapX = Math.Min(a.Right, b.Right) - Math.Max(a.X, b.X);
        int minWidth = Math.Min(a.Width, b.Width);

        if (minWidth <= 0) return false;

        // Same block when vertically close and horizontally overlapping.
        int gapLimit = Math.Max(8, Math.Min(a.Height, b.Height) / 2);
        return gapY <= gapLimit && overlapX > minWidth / 4;
    }

    /// <summary>
    /// Estimates glyph height from the row-ink profile: the tallest contiguous run of
    /// rows that carry ink is the text band; short gaps (inside a character) are bridged.
    /// </summary>
    private static int EstimateGlyphHeight(RgbaImage img)
    {
        if (img.Height <= 0) return 0;

        var ink = new bool[img.Height];
        for (int y = 0; y < img.Height; y++)
        {
            int row = y * img.Width * 4;
            for (int x = 0; x < img.Width; x++)
            {
                if (img.Pixels[row + x * 4 + 3] > 8) { ink[y] = true; break; }
            }
        }

        int best = 0, run = 0, gapBudget = 0;
        for (int y = 0; y < ink.Length; y++)
        {
            if (ink[y])
            {
                run++;
                gapBudget = 2;
                if (run > best) best = run;
            }
            else if (gapBudget > 0)
            {
                gapBudget--;
                run++;
            }
            else
            {
                run = 0;
            }
        }

        return best;
    }
}
