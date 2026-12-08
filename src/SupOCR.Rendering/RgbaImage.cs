using SupOCR.Domain;

namespace SupOCR.Rendering;

/// <summary>Straight (non-premultiplied) RGBA8 image, row-major.</summary>
public sealed class RgbaImage
{
    public int Width { get; }
    public int Height { get; }
    public byte[] Pixels { get; }

    public RgbaImage(int width, int height)
    {
        Width = width;
        Height = height;
        Pixels = new byte[width * height * 4];
    }

    public RgbaImage(int width, int height, byte[] pixels)
    {
        Width = width;
        Height = height;
        Pixels = pixels;
    }

    public bool IsOpaqueAt(int x, int y) => Pixels[(y * Width + x) * 4 + 3] != 0;

    /// <summary>Bounding box of every pixel with a non-zero alpha; empty when fully transparent.</summary>
    public Rect GetContentBounds()
    {
        int minX = Width, minY = Height, maxX = -1, maxY = -1;
        for (int y = 0; y < Height; y++)
        {
            int row = y * Width * 4;
            for (int x = 0; x < Width; x++)
            {
                if (Pixels[row + x * 4 + 3] == 0) continue;
                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }
        }

        return maxX < 0 ? default : Rect.FromBounds(minX, minY, maxX + 1, maxY + 1);
    }

    /// <summary>
    /// Number of separate horizontal ink bands: the lines of text the picture actually holds.
    ///
    /// This is the cheapest independent check that a transcription belongs to its picture. A
    /// crop with one band cannot contain two lines, so a row that arrives with two lines for a
    /// one-band slot was not read from that picture -- which is exactly what happens when two
    /// runs share a task and one run's text lands on the other run's page. It is a report, not
    /// a verdict: a dense bilingual line can merge into a single band and raise a false alarm,
    /// so the count is recorded and the reader decides.
    /// </summary>
    public int CountInkBands(int minimumBandHeight = 6)
    {
        var ink = new bool[Height];
        for (int y = 0; y < Height; y++)
        {
            int row = y * Width * 4;
            for (int x = 0; x < Width; x++)
            {
                if (Pixels[row + x * 4 + 3] > 8) { ink[y] = true; break; }
            }
        }

        int bands = 0, run = 0, gap = 0;
        var heights = new List<int>();

        foreach (bool hasInk in ink)
        {
            if (hasInk)
            {
                run++;
                gap = 0;
                continue;
            }

            if (run == 0) continue;

            // A one-pixel gap inside a glyph is not a line break; two is the widest gap that
            // still sits inside a character.
            gap++;
            if (gap <= 2) { run++; continue; }

            heights.Add(run - gap);
            run = 0;
            gap = 0;
        }

        if (run > 0) heights.Add(run - gap);

        foreach (int h in heights)
            if (h >= minimumBandHeight) bands++;

        return bands;
    }

    public RgbaImage Crop(Rect r)
    {
        r = r.Intersect(new Rect(0, 0, Width, Height));
        if (r.IsEmpty) return new RgbaImage(1, 1);

        var outPixels = new byte[r.Width * r.Height * 4];
        for (int y = 0; y < r.Height; y++)
        {
            int src = ((r.Y + y) * Width + r.X) * 4;
            int dst = y * r.Width * 4;
            Buffer.BlockCopy(Pixels, src, outPixels, dst, r.Width * 4);
        }
        return new RgbaImage(r.Width, r.Height, outPixels);
    }
}
