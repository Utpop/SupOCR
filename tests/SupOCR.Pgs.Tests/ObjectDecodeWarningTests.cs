using SupOCR.Pgs;
using Xunit;

namespace SupOCR.Pgs.Tests;

/// <summary>
/// An object whose RLE stream cannot be decoded used to be dropped in silence: the subtitle it
/// carried vanished from every page and the file still reported zero warnings.
/// </summary>
public class ObjectDecodeWarningTests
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

    private static byte[] Pcs(int objects)
    {
        var body = new List<byte> { 0x07, 0x80, 0x04, 0x38, 0x10, 0x00, 0x01, 0x00, 0x00, 0x00, (byte)objects };
        for (int i = 0; i < objects; i++)
            body.AddRange(new byte[] { 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 });
        return Seg(0x16, body.ToArray());
    }

    private static byte[] Wds() => Seg(0x17, new byte[] { 1, 0, 0, 100, 0, 100, 0, 8, 0, 1 });
    private static byte[] Pds() => Seg(0x14, new byte[] { 0, 0, 1, 235, 128, 128, 255 });
    private static byte[] End() => Seg(0x80, Array.Empty<byte>());

    /// <summary>
    /// An ODS whose RLE payload stops in the middle of a run: the decoder reports a truncated
    /// long zero run and no pixels are produced.
    /// </summary>
    private static byte[] BrokenOds()
    {
        var body = new List<byte>();
        // objectId(2) version(1) flags(1) dataLength(3) width(2) height(2)
        body.AddRange(new byte[] { 0x00, 0x00, 0x00, 0xC0, 0x00, 0x00, 0x02 });
        body.AddRange(new byte[] { 0x00, 0x08, 0x00, 0x01 });          // 8x1
        body.AddRange(new byte[] { 0x00, 0x40 });                      // run prefix, no length
        return Seg(0x15, body.ToArray());
    }

    private static byte[] GoodOds()
    {
        var body = new List<byte>();
        // objectId(2) version(1) flags(1) dataLength(3) width(2) height(2)
        body.AddRange(new byte[] { 0x00, 0x00, 0x00, 0xC0, 0x00, 0x00, 0x0A });
        body.AddRange(new byte[] { 0x00, 0x08, 0x00, 0x01 });
        for (int i = 0; i < 8; i++) body.Add(0x01);   // 8 pixels of colour 1
        body.AddRange(new byte[] { 0x00, 0x00 });     // end of line
        return Seg(0x15, body.ToArray());
    }

    private static PgsDocument Decode(params byte[][] segments)
    {
        using var stream = new MemoryStream(segments.SelectMany(s => s).ToArray());
        return new PgsDecoder().Decode(stream);
    }

    /// <summary>One display set carrying an object whose RLE stream cannot be decoded.</summary>
    public static byte[] BuildBrokenStream()
        => new[] { Pcs(1), Wds(), Pds(), BrokenOds(), End(), Pcs(0), End() }.SelectMany(s => s).ToArray();

    [Fact]
    public void AFailedObjectDecodeIsReported()
    {
        var doc = Decode(Pcs(1), Wds(), Pds(), BrokenOds(), End(), Pcs(0), End());

        Assert.Contains(doc.Warnings, w => w.Contains("could not be decoded"));
    }

    [Fact]
    public void AHealthyObjectProducesNoWarning()
    {
        var doc = Decode(Pcs(1), Wds(), Pds(), GoodOds(), End(), Pcs(0), End());

        Assert.DoesNotContain(doc.Warnings, w => w.Contains("could not be decoded"));
    }

    [Fact]
    public void ManyBrokenObjectsAreSummarised()
    {
        // A badly damaged file must not produce one warning per object.
        var segments = new List<byte[]>();
        for (int i = 0; i < 8; i++) segments.Add(Pcs(1));
        segments.InsertRange(1, new[] { Wds(), Pds(), BrokenOds(), End() });

        var doc = Decode(segments.ToArray());

        Assert.True(doc.Warnings.Count(w => w.Contains("could not be decoded")) <= 5);
    }
}
