using SupOCR.Domain;

namespace SupOCR.Rendering;

/// <summary>Builds tolerant text identities from a region bitmap.</summary>
public static class ShapeHasher
{
    /// <summary>Block size in pixels. Large enough to absorb edge drift, small enough to keep strokes.</summary>
    public const int BlockSize = 6;

    /// <summary>Alpha above which a pixel counts as ink; ignores faint anti-aliasing fringes.</summary>
    public const byte InkThreshold = 64;

    public static ShapeSignature Build(RgbaImage img)
    {
        int gw = Math.Max(1, (img.Width + BlockSize - 1) / BlockSize);
        int gh = Math.Max(1, (img.Height + BlockSize - 1) / BlockSize);
        int bytesPerRow = (gw + 7) / 8;
        var bits = new byte[bytesPerRow * gh];

        for (int by = 0; by < gh; by++)
        {
            for (int bx = 0; bx < gw; bx++)
            {
                bool ink = false;
                int y0 = by * BlockSize, y1 = Math.Min(img.Height, y0 + BlockSize);
                int x0 = bx * BlockSize, x1 = Math.Min(img.Width, x0 + BlockSize);

                for (int y = y0; y < y1 && !ink; y++)
                {
                    int row = y * img.Width * 4;
                    for (int x = x0; x < x1; x++)
                    {
                        if (img.Pixels[row + x * 4 + 3] >= InkThreshold) { ink = true; break; }
                    }
                }

                if (ink) bits[by * bytesPerRow + (bx >> 3)] |= (byte)(1 << (bx & 7));
            }
        }

        return new ShapeSignature
        {
            GridWidth = gw,
            GridHeight = gh,
            Bits = bits,
            Key = $"{gw}x{gh}:{Convert.ToHexString(bits)}",
        };
    }
}
