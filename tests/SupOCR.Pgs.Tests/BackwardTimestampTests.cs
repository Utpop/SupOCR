using SupOCR.Pgs;
using Xunit;

namespace SupOCR.Pgs.Tests;

/// <summary>
/// Segments inside one display set share a timestamp, but they drift by milliseconds, not
/// seconds. A backward jump of more than a second means the stream was spliced or carries a
/// stray segment, and the parser used to accept it in silence.
/// </summary>
public class BackwardTimestampTests
{
    private static byte[] Seg(uint pts, byte kind, byte[] payload)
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

    private static IReadOnlyList<string> Read(params byte[][] segments)
    {
        using var stream = new MemoryStream(segments.SelectMany(s => s).ToArray());
        var reader = new SupReader(stream);
        foreach (var _ in reader.ReadSegments()) { }
        return reader.Warnings;
    }

    [Fact]
    public void ASmallBackwardDriftIsNotReported()
    {
        // -1 tick between segments of one display set is normal.
        var warnings = Read(
            Seg(90_000, 0x16, new byte[11]),
            Seg(89_999, 0x17, new byte[10]),
            Seg(89_998, 0x80, Array.Empty<byte>()));

        Assert.Empty(warnings);
    }

    [Fact]
    public void ABackwardJumpOfSecondsIsReported()
    {
        var warnings = Read(
            Seg(53_999_999, 0x16, new byte[11]),
            Seg(3_753, 0x17, new byte[10]),
            Seg(3_752, 0x80, Array.Empty<byte>()));

        Assert.Contains(warnings, w => w.Contains("go backwards"));
        Assert.Contains(warnings, w => w.Contains("600.000s"));
    }

    [Fact]
    public void ForwardJumpsAreNotReported()
    {
        // A gap between subtitles is normal and must not be treated as damage.
        var warnings = Read(
            Seg(0, 0x16, new byte[11]),
            Seg(9_000_000, 0x16, new byte[11]),
            Seg(9_000_001, 0x80, Array.Empty<byte>()));

        Assert.Empty(warnings);
    }

    [Fact]
    public void ManyJumpsAreSummarisedRatherThanFlooding()
    {
        var segments = new List<byte[]>();
        for (int i = 0; i < 10; i++)
        {
            segments.Add(Seg((uint)(100_000_000 - i * 180_000), 0x16, new byte[11]));
        }
        segments.Add(Seg(0, 0x80, Array.Empty<byte>()));

        var warnings = Read(segments.ToArray());

        Assert.True(warnings.Count <= 5, "warning flood: " + warnings.Count);
        Assert.Contains(warnings, w => w.Contains("only the first three are listed"));
    }
}
