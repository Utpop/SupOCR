using SupOCR.Pgs;
using Xunit;

namespace SupOCR.Pgs.Tests;

/// <summary>
/// A composition names the palette it renders with. A stream may define several; keeping only
/// the last one parsed means a two-palette file renders with whichever arrived second, which
/// changes colours silently.
/// </summary>
public class PaletteSelectionTests
{
    private static byte[] Seg(byte kind, byte[] payload)
    {
        var header = new byte[13];
        header[0] = (byte)'P';
        header[1] = (byte)'G';
        header[10] = kind;
        header[11] = (byte)(payload.Length >> 8);
        header[12] = (byte)payload.Length;
        return header.Concat(payload).ToArray();
    }

    private static byte[] Pcs(int objects, int paletteId)
    {
        var body = new List<byte>();
        body.AddRange(new byte[] { 0x07, 0x80, 0x04, 0x38, 0x10 });
        body.AddRange(new byte[] { 0x00, 0x01 });
        body.Add(0x00);
        body.Add(0x00);
        body.Add((byte)paletteId);
        body.Add((byte)objects);

        for (int i = 0; i < objects; i++)
        {
            // object id (2), window id (1), flags (1), x (2), y (2)
            body.AddRange(new byte[] { 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 });
        }

        return Seg(0x16, body.ToArray());
    }

    private static byte[] Wds() => Seg(0x17, new byte[] { 1, 0, 0, 100, 0, 100, 0, 8, 0, 1 });

    /// <summary>One entry: entry 1 is the given luma.</summary>
    private static byte[] Pds(int paletteId, byte luma)
        => Seg(0x14, new byte[] { (byte)paletteId, 0, 1, luma, 128, 128, 255 });

    private static byte[] Ods()
    {
        var body = new List<byte>();
        body.AddRange(new byte[] { 0x00, 0x00, 0x00, 0x00, 0x08 });
        body.AddRange(new byte[] { 0x00, 0x08, 0x00, 0x01 });
        for (int i = 0; i < 8; i++) body.Add(0x01);
        body.AddRange(new byte[] { 0x00, 0x00 });
        return Seg(0x15, body.ToArray());
    }

    private static byte[] End() => Seg(0x80, Array.Empty<byte>());

    private static PgsDocument Decode(params byte[][] segments)
    {
        using var stream = new MemoryStream(segments.SelectMany(s => s).ToArray());
        return new PgsDecoder().Decode(stream);
    }

    [Fact]
    public void TheCompositionGetsThePaletteItNamesNotTheLastOneParsed()
    {
        // Palette 0 is white, palette 1 is black, and palette 1 is defined last. The
        // composition asks for palette 0.
        var doc = Decode(
            Pds(0, 235),
            Pds(1, 16),
            Pcs(1, paletteId: 0), Wds(), Ods(), End(),
            Pcs(0, paletteId: 0), End());

        var set = doc.DisplaySets.First(s => !s.IsEmpty);
        Assert.NotNull(set.Palette);
        Assert.True(set.Palette!.TryGet(1, out var entry));

        // White, because palette 0 was named — not black, which arrived later.
        Assert.True(entry.R > 200, $"expected white from palette 0, got R={entry.R}");
    }

    [Fact]
    public void AnUnnamedPaletteFallsBackToTheLastDefined()
    {
        // A stream that asks for an id it never defined still has to render something.
        var doc = Decode(
            Pds(0, 235),
            Pcs(1, paletteId: 7), Wds(), Ods(), End(),
            Pcs(0, paletteId: 7), End());

        var set = doc.DisplaySets.First(s => !s.IsEmpty);
        Assert.NotNull(set.Palette);
        Assert.True(set.Palette!.TryGet(1, out _));
    }
}
