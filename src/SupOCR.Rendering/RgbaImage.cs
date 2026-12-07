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
