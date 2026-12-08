using System.Security.Cryptography;
using System.Text;
using SupOCR.Domain;

namespace SupOCR.Rendering;

/// <summary>Composition settings for OCR pages. Every value here changes the page hash.</summary>
public sealed record PageLayoutOptions
{
    public int CanvasWidth { get; init; } = 1920;

    /// <summary>
    /// Page height in pixels. The two reading modes want very different values, so pick a
    /// preset rather than editing this: see <see cref="PageLayoutPresets"/>.
    /// </summary>
    public int CanvasHeight { get; init; } = 1280;
    public int GlyphTargetHeight { get; init; } = 60;
    public double MaxScale { get; init; } = 2.5;

    /// <summary>
    /// Lower bound when fitting an oversized region. Title cards legitimately carry glyphs
    /// far above the target, and refusing to shrink them wastes a whole page per card.
    /// </summary>
    public double MinScale { get; init; } = 0.3;
    /// <summary>Width reserved for the printed label column, including its gap.</summary>
    public int LabelColumnWidth { get; init; } = 120;

    /// <summary>
    /// Glyph size used to draw `#NNN`. Large enough to stay legible after a model-side
    /// downscale, small enough that four glyphs plus a gap fit the label column.
    /// At size 28 the cell is 4 px, so `#NNN` spans 8 + 3*24 + 20 = 100 px and leaves
    /// a 20 px gap before the text origin.
    /// </summary>
    public int LabelGlyphSize { get; init; } = 28;

    /// <summary>Gap between the label column and the left edge of the subtitle text.</summary>
    public int LabelGap { get; init; } = 16;
    public int PaddingTop { get; init; } = 10;
    public int PaddingBottom { get; init; } = 10;
    public int SeparatorThickness { get; init; } = 2;
    /// <summary>Slots per page. Must stay under CanvasHeight / slot height or it is moot.</summary>
    public int MaxSlots { get; init; } = 12;

    public byte BackgroundR { get; init; } = 26;
    public byte BackgroundG { get; init; } = 26;
    public byte BackgroundB { get; init; } = 26;

    /// <summary>Bumped by hand whenever rendering changes; it is part of every page hash.</summary>
    public int LayoutVersion { get; init; } = 2;

    public string CacheKey()
    {
        var sb = new StringBuilder();
        sb.Append(CanvasWidth).Append('|').Append(CanvasHeight).Append('|')
          .Append(GlyphTargetHeight).Append('|').Append(MaxScale.ToString("F2")).Append('|')
          .Append(MinScale.ToString("F2")).Append('|')
          .Append(LabelColumnWidth).Append('|').Append(LabelGlyphSize).Append('|')
          .Append(LabelGap).Append('|').Append(MaxSlots).Append('|')
          .Append(PaddingTop).Append('|').Append(PaddingBottom).Append('|')
          .Append(BackgroundR).Append(',').Append(BackgroundG).Append(',').Append(BackgroundB).Append('|')
          .Append(LayoutVersion);
        return sb.ToString();
    }
}

/// <summary>Result of laying out a page: the image plus the slot table that maps labels to events.</summary>
public sealed class ComposedPage
{
    public required OcrPage Page { get; init; }
    public required RgbaImage Image { get; init; }
}

/// <summary>
/// Packs many subtitle regions into one tall page image with a left-hand label column.
///
/// The label column is the load-bearing part: the model echoes "#NNN" back, so event
/// mapping is a lookup, never a guess about row order. Regions that do not fit fall to
/// the next page rather than being shrunk below the glyph target.
/// </summary>
public static class PageComposer
{
    public static IReadOnlyList<ComposedPage> Compose(
        IEnumerable<RegionCrop> crops,
        PageLayoutOptions options,
        string imageDirectory,
        string relativePrefix = "pages")
        => Compose(crops, options, imageDirectory, relativePrefix, out _);

    /// <summary>
    /// Packs regions into pages and reports which events reuse an earlier slot's bitmap.
    ///
    /// Identical bitmaps (a title card fading in, a repeated sign) are recognised once:
    /// they occupy one slot, and the remaining events are returned in <paramref name="aliases"/>
    /// so their OCR text can be copied without re-submitting the same picture. The events
    /// themselves stay separate, which is what keeps repeated displays from collapsing.
    /// </summary>
    public static IReadOnlyList<ComposedPage> Compose(
        IEnumerable<RegionCrop> crops,
        PageLayoutOptions options,
        string imageDirectory,
        string relativePrefix,
        out IReadOnlyDictionary<string, (string eventId, int regionIndex, string label, int pageNumber)> aliases)
    {
        var unique = new List<RegionCrop>();
        var seen = new HashSet<string>();

        foreach (var crop in crops)
        {
            if (!seen.Add(crop.Region.ImageHash)) continue;
            unique.Add(crop);
        }

        var pages = ComposeUnique(unique, options, imageDirectory, relativePrefix);

        // Resolve aliases now that every unique hash has a label.
        var hashToSlot = new Dictionary<string, (string eventId, int regionIndex, string label, int pageNumber)>();
        foreach (var page in pages)
        {
            foreach (var slot in page.Page.Slots)
            {
                hashToSlot[slot.ImageHash] = (slot.EventId, slot.RegionIndex, slot.Label, page.Page.PageNumber);
            }
        }

        var resolved = new Dictionary<string, (string, int, string, int)>();
        foreach (var crop in crops)
        {
            if (hashToSlot.TryGetValue(crop.Region.ImageHash, out var target) &&
                !(target.eventId == crop.Region.EventId && target.regionIndex == crop.Region.RegionIndex))
            {
                resolved[$"{crop.Region.EventId}|{crop.Region.RegionIndex}"] = target;
            }
        }

        aliases = resolved;
        return pages;
    }

    private static IReadOnlyList<ComposedPage> ComposeUnique(
        List<RegionCrop> crops,
        PageLayoutOptions options,
        string imageDirectory,
        string relativePrefix)
    {
        var pages = new List<ComposedPage>();
        var pending = crops;
        int pageNumber = 1;
        int index = 0;

        while (index < pending.Count)
        {
            var page = ComposeOne(pending, index, pageNumber, options, imageDirectory, relativePrefix, out int consumed);
            if (page is null)
            {
                // A single region taller than the canvas: emit it alone at minimum scale so
                // it is never silently dropped.
                page = ComposeOversized(pending[index], pageNumber, options, imageDirectory, relativePrefix);
                consumed = 1;
            }

            pages.Add(page);
            index += Math.Max(1, consumed);
            pageNumber++;

            if (pages.Count > 10_000) break;
        }

        return pages;
    }

    private static ComposedPage? ComposeOne(
        List<RegionCrop> crops,
        int start,
        int pageNumber,
        PageLayoutOptions o,
        string imageDirectory,
        string relativePrefix,
        out int consumed)
    {
        consumed = 0;
        int usableWidth = o.CanvasWidth - o.LabelColumnWidth - o.LabelGap - 16;
        int y = o.PaddingTop;
        var placed = new List<PlacedSlot>();
        var scaled = new List<(RegionCrop crop, double scale, int w, int h)>();

        int i = start;
        while (i < crops.Count && placed.Count < o.MaxSlots)
        {
            var crop = crops[i];
            double scale = ComputeScale(crop.Region, o);

            int w = Math.Max(1, (int)Math.Round(crop.Image.Width * scale));
            int h = Math.Max(1, (int)Math.Round(crop.Image.Height * scale));

            if (w > usableWidth)
            {
                double shrink = (double)usableWidth / w;
                scale *= shrink;
                w = usableWidth;
                h = Math.Max(1, (int)Math.Round(h * shrink));
            }

            int slotHeight = h + o.PaddingTop + o.PaddingBottom + o.SeparatorThickness;
            if (y + slotHeight > o.CanvasHeight) break;

            scaled.Add((crop, scale, w, h));
            placed.Add(null!);
            y += slotHeight;
            i++;
        }

        if (scaled.Count == 0) return null;

        var canvas = new RgbaImage(o.CanvasWidth, o.CanvasHeight);
        FillBackground(canvas, o);

        y = o.PaddingTop;
        var slots = new List<PlacedSlot>(scaled.Count);
        int slotNumber = 0;

        foreach (var (crop, scale, sw, sh) in scaled)
        {
            slotNumber++;
            int textX = o.LabelColumnWidth + o.LabelGap;
            int textY = y + o.PaddingTop;

            var resized = Resize(crop.Image, sw, sh);
            Blend(canvas, resized, textX, textY);

            var label = $"#{slotNumber:000}";

            // Centre the label inside ONE glyph line, not the whole slot. A two-line slot
            // is twice as tall, and centring across it drops the label between the lines,
            // where it reads as belonging to whichever line happens to be beside it.
            int slotCentre = Math.Max(0, (sh - o.LabelGlyphSize) / 2);
            int lineCentre = Math.Max(0, (o.GlyphTargetHeight - o.LabelGlyphSize) / 2);
            int labelY = textY + Math.Min(lineCentre, slotCentre);

            DrawLabel(canvas, label, 8, labelY, o.LabelGlyphSize);

            int lineY = y + sh + o.PaddingTop + o.PaddingBottom;
            if (lineY < o.CanvasHeight)
            {
                for (int t = 0; t < o.SeparatorThickness && lineY + t < o.CanvasHeight; t++)
                {
                    int row = (lineY + t) * o.CanvasWidth * 4;
                    for (int x = 0; x < o.CanvasWidth; x++)
                    {
                        canvas.Pixels[row + x * 4] = 48;
                        canvas.Pixels[row + x * 4 + 1] = 48;
                        canvas.Pixels[row + x * 4 + 2] = 48;
                        canvas.Pixels[row + x * 4 + 3] = 255;
                    }
                }
            }

            slots.Add(new PlacedSlot
            {
                Label = label,
                SlotNumber = slotNumber,
                EventId = crop.Region.EventId,
                RegionIndex = crop.Region.RegionIndex,
                ImageHash = crop.Region.ImageHash,
                PageRect = new Rect(0, y, o.CanvasWidth, sh),
                TextRect = new Rect(textX, textY, sw, sh),
                Scale = scale,
                // Counted from the source crop, before scaling: resampling can bridge the gap
                // between two lines and turn a two-line block into one band.
                InkBands = crop.Image.CountInkBands(),
            });

            y += sh + o.PaddingTop + o.PaddingBottom + o.SeparatorThickness;
        }

        consumed = scaled.Count;
        return Finish(canvas, slots, pageNumber, o, imageDirectory, relativePrefix);
    }

    private static ComposedPage ComposeOversized(
        RegionCrop crop,
        int pageNumber,
        PageLayoutOptions o,
        string imageDirectory,
        string relativePrefix)
    {
        var canvas = new RgbaImage(o.CanvasWidth, o.CanvasHeight);
        FillBackground(canvas, o);

        int usableWidth = o.CanvasWidth - o.LabelColumnWidth - o.LabelGap - 16;
        int usableHeight = o.CanvasHeight - o.PaddingTop * 2 - 60;

        double scale = Math.Min((double)usableWidth / crop.Image.Width, (double)usableHeight / crop.Image.Height);
        int w = Math.Max(1, (int)Math.Round(crop.Image.Width * scale));
        int h = Math.Max(1, (int)Math.Round(crop.Image.Height * scale));

        var resized = Resize(crop.Image, w, h);
        int textX = o.LabelColumnWidth + o.LabelGap;
        int textY = o.PaddingTop + 20;
        Blend(canvas, resized, textX, textY);
        DrawLabel(canvas, "#001", 8, textY + 10, o.LabelGlyphSize);

        var slots = new List<PlacedSlot>
        {
            new()
            {
                Label = "#001",
                SlotNumber = 1,
                EventId = crop.Region.EventId,
                RegionIndex = crop.Region.RegionIndex,
                ImageHash = crop.Region.ImageHash,
                PageRect = new Rect(0, textY, o.CanvasWidth, h),
                TextRect = new Rect(textX, textY, w, h),
                Scale = scale,
                InkBands = crop.Image.CountInkBands(),
            },
        };

        return Finish(canvas, slots, pageNumber, o, imageDirectory, relativePrefix);
    }

    private static ComposedPage Finish(
        RgbaImage canvas,
        List<PlacedSlot> slots,
        int pageNumber,
        PageLayoutOptions o,
        string imageDirectory,
        string relativePrefix)
    {
        var hash = Convert.ToHexString(SHA256.HashData(canvas.Pixels)).ToLowerInvariant()[..32];
        var fileName = $"page_{pageNumber:00000}_{hash[..16]}.png";
        Directory.CreateDirectory(imageDirectory);
        PngWriter.Write(Path.Combine(imageDirectory, fileName), canvas);

        return new ComposedPage
        {
            Image = canvas,
            Page = new OcrPage
            {
                PageNumber = pageNumber,
                Width = o.CanvasWidth,
                Height = o.CanvasHeight,
                ImageHash = hash,
                Slots = slots,
                ImagePath = $"{relativePrefix}/{fileName}",
            },
        };
    }

    public static double ComputeScale(SubtitleRegion region, PageLayoutOptions o)
    {
        int glyph = region.EstimatedGlyphHeight;
        if (glyph <= 0) glyph = region.Height;
        double scale = (double)o.GlyphTargetHeight / Math.Max(1, glyph);
        return Math.Clamp(scale, o.MinScale, o.MaxScale);
    }

    private static void FillBackground(RgbaImage canvas, PageLayoutOptions o)
    {
        var px = canvas.Pixels;
        for (int i = 0; i < px.Length; i += 4)
        {
            px[i] = o.BackgroundR;
            px[i + 1] = o.BackgroundG;
            px[i + 2] = o.BackgroundB;
            px[i + 3] = 255;
        }
    }

    /// <summary>Nearest-neighbour keep-shape resize; sharp edges matter more than smoothness here.</summary>
    private static RgbaImage Resize(RgbaImage src, int w, int h)
    {
        if (w == src.Width && h == src.Height) return src;

        var dst = new RgbaImage(w, h);
        for (int y = 0; y < h; y++)
        {
            int sy = (int)((long)y * src.Height / h);
            for (int x = 0; x < w; x++)
            {
                int sx = (int)((long)x * src.Width / w);
                int s = (sy * src.Width + sx) * 4;
                int d = (y * w + x) * 4;
                dst.Pixels[d] = src.Pixels[s];
                dst.Pixels[d + 1] = src.Pixels[s + 1];
                dst.Pixels[d + 2] = src.Pixels[s + 2];
                dst.Pixels[d + 3] = src.Pixels[s + 3];
            }
        }
        return dst;
    }

    /// <summary>Source-over alpha blend onto an opaque page.</summary>
    private static void Blend(RgbaImage canvas, RgbaImage src, int ox, int oy)
    {
        for (int y = 0; y < src.Height; y++)
        {
            int dy = oy + y;
            if (dy < 0 || dy >= canvas.Height) continue;

            for (int x = 0; x < src.Width; x++)
            {
                int dx = ox + x;
                if (dx < 0 || dx >= canvas.Width) continue;

                int s = (y * src.Width + x) * 4;
                byte a = src.Pixels[s + 3];
                if (a == 0) continue;

                int d = (dy * canvas.Width + dx) * 4;
                if (a == 255)
                {
                    canvas.Pixels[d] = src.Pixels[s];
                    canvas.Pixels[d + 1] = src.Pixels[s + 1];
                    canvas.Pixels[d + 2] = src.Pixels[s + 2];
                    continue;
                }

                int inv = 255 - a;
                canvas.Pixels[d] = (byte)((src.Pixels[s] * a + canvas.Pixels[d] * inv) / 255);
                canvas.Pixels[d + 1] = (byte)((src.Pixels[s + 1] * a + canvas.Pixels[d + 1] * inv) / 255);
                canvas.Pixels[d + 2] = (byte)((src.Pixels[s + 2] * a + canvas.Pixels[d + 2] * inv) / 255);
            }
        }
    }

    /// <summary>
    /// Compact 5x7 bitmap digits for the label column. A font dependency is not worth it
    /// for four characters, and these stay legible after model-side downscaling.
    /// </summary>
    private static readonly byte[][] DigitGlyphs =
    {
        new byte[] { 0b01110, 0b10001, 0b10011, 0b10101, 0b11001, 0b10001, 0b01110 }, // 0
        new byte[] { 0b00100, 0b01100, 0b00100, 0b00100, 0b00100, 0b00100, 0b01110 }, // 1
        new byte[] { 0b01110, 0b10001, 0b00001, 0b00010, 0b00100, 0b01000, 0b11111 }, // 2
        new byte[] { 0b11111, 0b00010, 0b00100, 0b00010, 0b00001, 0b10001, 0b01110 }, // 3
        new byte[] { 0b00010, 0b00110, 0b01010, 0b10010, 0b11111, 0b00010, 0b00010 }, // 4
        new byte[] { 0b11111, 0b10000, 0b11110, 0b00001, 0b00001, 0b10001, 0b01110 }, // 5
        new byte[] { 0b00110, 0b01000, 0b10000, 0b11110, 0b10001, 0b10001, 0b01110 }, // 6
        new byte[] { 0b11111, 0b00001, 0b00010, 0b00100, 0b01000, 0b01000, 0b01000 }, // 7
        new byte[] { 0b01110, 0b10001, 0b10001, 0b01110, 0b10001, 0b10001, 0b01110 }, // 8
        new byte[] { 0b01110, 0b10001, 0b10001, 0b01111, 0b00001, 0b00010, 0b01100 }, // 9
    };

    private static readonly byte[] HashGlyph = { 0b01010, 0b11111, 0b01010, 0b01010, 0b11111, 0b01010, 0b00000 };

    private static void DrawLabel(RgbaImage canvas, string label, int x, int y, int size)
    {
        int cell = Math.Max(4, size / 7);
        int cursor = x;

        foreach (char ch in label)
        {
            byte[] glyph = ch == '#' ? HashGlyph : (ch >= '0' && ch <= '9' ? DigitGlyphs[ch - '0'] : DigitGlyphs[0]);

            for (int gy = 0; gy < 7; gy++)
            {
                for (int gx = 0; gx < 5; gx++)
                {
                    if ((glyph[gy] & (1 << (4 - gx))) == 0) continue;

                    for (int py = 0; py < cell; py++)
                    {
                        int dy = y + gy * cell + py;
                        if (dy < 0 || dy >= canvas.Height) continue;

                        for (int px = 0; px < cell; px++)
                        {
                            int dx = cursor + gx * cell + px;
                            if (dx < 0 || dx >= canvas.Width) continue;

                            int p = (dy * canvas.Width + dx) * 4;
                            canvas.Pixels[p] = 235;
                            canvas.Pixels[p + 1] = 235;
                            canvas.Pixels[p + 2] = 235;
                            canvas.Pixels[p + 3] = 255;
                        }
                    }
                }
            }

            cursor += 6 * cell;
        }
    }
}
