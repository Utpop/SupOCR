namespace SupOCR.Pgs;

/// <summary>
/// Decoder for the PGS run-length encoding defined by US 7912305 B1.
///
/// Code table (as used by Blu-ray PGS):
///   1 byte  C != 0x00          -> one pixel of colour C
///   0x00 0x00                  -> end of line
///   0x00 00LLLLLL              -> L pixels of colour 0        (L = 1..63)
///   0x00 01LLLLLL LLLLLLLL     -> L pixels of colour 0        (L = 64..16383)
///   0x00 10LLLLLL C            -> L pixels of colour C        (L = 3..63)
///   0x00 11LLLLLL LLLLLLLL C   -> L pixels of colour C        (L = 64..16383)
/// </summary>
public static class PgsRleDecoder
{
    public static bool TryDecode(
        ReadOnlySpan<byte> data,
        int width,
        int height,
        out byte[] pixels,
        out string? error)
    {
        pixels = new byte[Math.Max(0, width * height)];
        error = null;

        if (width <= 0 || height <= 0)
        {
            error = $"invalid object size {width}x{height}";
            return false;
        }

        int x = 0, y = 0;
        int i = 0;

        while (i < data.Length && y < height)
        {
            byte b = data[i++];

            if (b != 0x00)
            {
                if (x >= width)
                {
                    error = $"row overrun at y={y}";
                    return false;
                }
                pixels[y * width + x] = b;
                x++;
                continue;
            }

            if (i >= data.Length)
            {
                error = "truncated run after 0x00";
                return false;
            }

            byte b1 = data[i++];

            if (b1 == 0x00)
            {
                x = 0;
                y++;
                continue;
            }

            int length;
            byte colour = 0;
            int kind = b1 & 0xC0;

            if (kind == 0x00)
            {
                length = b1;
            }
            else if (kind == 0x40)
            {
                if (i >= data.Length) { error = "truncated long zero run"; return false; }
                length = ((b1 & 0x3F) << 8) | data[i++];
            }
            else if (kind == 0x80)
            {
                if (i >= data.Length) { error = "truncated short colour run"; return false; }
                length = b1 & 0x3F;
                colour = data[i++];
            }
            else
            {
                if (i + 1 >= data.Length) { error = "truncated long colour run"; return false; }
                length = ((b1 & 0x3F) << 8) | data[i++];
                colour = data[i++];
            }

            if (length <= 0) continue;

            if (x + length > width)
            {
                // Clip rather than abort: some encoders pad the final run.
                length = width - x;
                if (length <= 0)
                {
                    error = $"row overrun at y={y}";
                    return false;
                }
            }

            var row = pixels.AsSpan(y * width + x, length);
            if (colour == 0) row.Clear();
            else row.Fill(colour);
            x += length;
        }

        if (y < height - 1 && x == 0)
        {
            // Remaining rows stay transparent; record but accept.
            error = $"decoded {y} of {height} rows";
        }

        return true;
    }
}
