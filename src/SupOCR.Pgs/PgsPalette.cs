namespace SupOCR.Pgs;

/// <summary>ITU-R BT.601 studio-range Y'CbCr entry expanded to 8-bit RGBA.</summary>
public readonly record struct PaletteEntry(byte R, byte G, byte B, byte A);

/// <summary>
/// A PDS palette. Entry ids address object pixel values directly (0-255), so the
/// table is sparse and indexed by entry id.
/// </summary>
public sealed class PgsPalette
{
    public int PaletteId { get; }
    public int Version { get; }

    private readonly PaletteEntry[] _entries = new PaletteEntry[256];
    private readonly bool[] _used = new bool[256];

    public PgsPalette(int paletteId, int version)
    {
        PaletteId = paletteId;
        Version = version;
    }

    public void Set(int entryId, byte y, byte cr, byte cb, byte alpha)
    {
        if (entryId is < 0 or > 255) return;
        _entries[entryId] = YCbCrToRgba(y, cr, cb, alpha);
        _used[entryId] = true;
    }

    public bool TryGet(int entryId, out PaletteEntry entry)
    {
        if (entryId is >= 0 and <= 255 && _used[entryId])
        {
            entry = _entries[entryId];
            return true;
        }
        entry = default;
        return false;
    }

    /// <summary>Parses a PDS payload. Returns null when the payload is too short.</summary>
    public static PgsPalette? Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length < 2) return null;
        var palette = new PgsPalette(data[0], data[1]);

        int offset = 2;
        while (offset + 5 <= data.Length)
        {
            int entryId = data[offset];
            byte y = data[offset + 1];
            byte cr = data[offset + 2];
            byte cb = data[offset + 3];
            byte alpha = data[offset + 4];
            palette.Set(entryId, y, cr, cb, alpha);
            offset += 5;
        }

        return palette;
    }

    /// <summary>
    /// BT.601 Y'CbCr (full-range 8-bit recovery) to RGBA.
    /// PGS stores studio-range 16-235 luma; expanding it keeps white text at 255 and
    /// stops the composited text from looking greyed out.
    /// </summary>
    public static PaletteEntry YCbCrToRgba(byte y, byte cr, byte cb, byte alpha)
    {
        double yy = y is >= 16 and <= 235 ? (y - 16) * 255.0 / 219.0 : y;
        double cbD = cb - 128.0;
        double crD = cr - 128.0;

        double r = yy + 1.402 * crD;
        double g = yy - 0.344_136 * cbD - 0.714_136 * crD;
        double b = yy + 1.772 * cbD;

        return new PaletteEntry(Clamp(r), Clamp(g), Clamp(b), alpha);
    }

    private static byte Clamp(double v) => (byte)Math.Clamp((int)Math.Round(v), 0, 255);
}
