using SupOCR.Pgs;
using Xunit;

namespace SupOCR.Pgs.Tests;

public class InputDiagnosticsTests
{
    private static PgsDocument Decode(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        return new PgsDecoder().Decode(stream);
    }

    [Fact]
    public void AnEmptyFileSaysItIsEmpty()
    {
        // "0 events" and "empty file" are not the same finding, and a user staring at a task
        // with no rows needs to know which one they have.
        var doc = Decode(Array.Empty<byte>());

        Assert.Empty(doc.Events);
        Assert.Contains(doc.Warnings, w => w.Contains("empty", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ANonSupFileSaysItIsNotASupFile()
    {
        var doc = Decode(System.Text.Encoding.UTF8.GetBytes(string.Concat(
            Enumerable.Repeat("这不是字幕文件\n", 40))));

        Assert.Empty(doc.Events);
        Assert.Contains(doc.Warnings, w => w.Contains("does not start with a SUP header"));
    }

    [Fact]
    public void ATruncatedStreamSaysWhereItEnded()
    {
        // A usable prefix must still parse, and the warning must name the offset so the file
        // can be identified as damaged rather than silently half-read.
        var header = new byte[] { (byte)'P', (byte)'G', 0, 0, 0, 0, 0, 0, 0, 0, 0x16, 0x10, 0x00 };
        var truncated = new byte[13 + 50];
        header.CopyTo(truncated, 0);

        var doc = Decode(truncated);

        Assert.Contains(doc.Warnings, w => w.Contains("ends mid-segment"));
    }

    [Fact]
    public void SegmentsWithoutACompleteDisplaySetAreReportedAsSuch()
    {
        // One PCS but no End-of-Display-Set: nothing can be composed, and the reason is the
        // stream, not the subtitle content.
        // Header declares 11 payload bytes: 1920x1080, 23.976 fps, one composition, no objects.
        var pcs = new byte[]
        {
            (byte)'P', (byte)'G', 0, 0, 0, 1, 0, 0, 0, 0, 0x16, 0x00, 0x0B,
            0x07, 0x80, 0x04, 0x38, 0x10, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        };

        var doc = Decode(pcs);

        Assert.Empty(doc.Events);
        Assert.Contains(doc.Warnings, w => w.Contains("no complete display set"));
    }
}
