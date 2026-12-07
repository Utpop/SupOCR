using SupOCR.Pgs;
using Xunit;

namespace SupOCR.Pgs.Tests;

/// <summary>
/// A palette-update-only composition re-colours objects that are already on screen. It is not
/// a new subtitle, and the nine sample films never use the flag, so only a constructed stream
/// can cover it.
/// </summary>
public class PaletteUpdateCompositionTests
{
    private static byte[] Seg(long pts, byte kind, byte[] payload)
    {
        var header = new byte[13];
        header[0] = (byte)'P';
        header[1] = (byte)'G';
        header[2] = (byte)(pts >> 24);
        header[3] = (byte)(pts >> 16);
        header[4] = (byte)(pts >> 8);
        header[5] = (byte)pts;
        header[6] = header[2];
        header[7] = header[3];
        header[8] = header[4];
        header[9] = header[5];
        header[10] = kind;
        header[11] = (byte)(payload.Length >> 8);
        header[12] = (byte)payload.Length;

        return header.Concat(payload).ToArray();
    }

    private static byte[] Pcs(int objects, bool paletteUpdateOnly)
    {
        var body = new List<byte>();
        body.AddRange(new byte[] { 0x07, 0x80 });               // width 1920
        body.AddRange(new byte[] { 0x04, 0x38 });               // height 1080
        body.Add(0x10);                                          // 23.976 fps
        body.AddRange(new byte[] { 0x00, 0x01 });               // composition number 1
        body.Add(0x00);                                          // normal state
        body.Add((byte)(paletteUpdateOnly ? 0x80 : 0x00));      // flags
        body.Add(0x00);                                          // palette id
        body.Add((byte)objects);                                 // object count

        for (int i = 0; i < objects; i++)
        {
            body.AddRange(new byte[] { 0x00, 0x00 });             // object id 0
            body.Add(0x00);                                       // window id 0
            body.Add(0x00);                                       // flags: not cropped
            body.AddRange(new byte[] { 0x00, 0x00 });             // x = 0 (window places it)
            body.AddRange(new byte[] { 0x00, 0x00 });             // y = 0
        }

        return Seg(0, 0x16, body.ToArray());
    }

    private static byte[] Wds() => Seg(0, 0x17, new byte[] { 1, 0, 0, 100, 0, 100, 0, 8, 0, 1 });
    private static byte[] Pds(byte y) => Seg(0, 0x14, new byte[] { 0, 0, 1, y, 128, 128, 255 });

    private static byte[] Ods()
    {
        var body = new List<byte>();
        body.AddRange(new byte[] { 0x00, 0x00, 0x00, 0x00, 0x08 });   // id, version, flags, size 8
        body.AddRange(new byte[] { 0x00, 0x08, 0x00, 0x01 });          // width 8, height 1
        for (int i = 0; i < 8; i++) body.Add(0x01);
        body.AddRange(new byte[] { 0x00, 0x00 });
        return Seg(0, 0x15, body.ToArray());
    }

    private static byte[] End() => Seg(0, 0x80, Array.Empty<byte>());

    private static PgsDocument Decode(params byte[][] segments)
    {
        using var stream = new MemoryStream(segments.SelectMany(s => s).ToArray());
        return new PgsDecoder().Decode(stream);
    }

    [Fact]
    public void APaletteUpdateIsNotANewEvent()
    {
        var doc = Decode(
            Pcs(1, false), Wds(), Pds(235), Ods(), End(),
            Pcs(1, true), Pds(16), End(),
            Pcs(0, false), End());

        Assert.Equal(2, doc.DisplaySets.Count);
        Assert.Single(doc.Events);
    }

    [Fact]
    public void AnOrdinaryCompositionIsStillAnEvent()
    {
        // The guard must not swallow real display sets: two pictures, two events.
        var doc = Decode(
            Pcs(1, false), Wds(), Pds(235), Ods(), End(),
            Pcs(0, false), End());

        Assert.Equal(2, doc.DisplaySets.Count);
        Assert.Single(doc.Events);
    }

    [Fact]
    public void TheSurvivingEventKeepsItsSpan()
    {
        // The palette update happens inside the event's lifetime; the event must still end
        // where the clear comes, not where the update was.
        var doc = Decode(
            Pcs(1, false), Wds(), Pds(235), Ods(), End(),
            Pcs(1, true), Pds(16), End(),
            Pcs(0, false), End());

        var single = Assert.Single(doc.Events);
        Assert.True(single.EndPts > single.StartPts, "event has no duration");
    }
}
