using SupOCR.Pgs;
using Xunit;

namespace SupOCR.Pgs.Tests;

/// <summary>
/// Boundaries the RLE format allows and real encoders emit: a run that ends exactly on the
/// last pixel of the last row, a payload that stops without a trailing end-of-line, and a run
/// longer than the remaining row (some encoders pad). Each has to end in a defined state, not
/// an exception or a silently half-decoded bitmap.
/// </summary>
public class RleBoundaryTests
{
    [Fact]
    public void AColourRunSpanningTheLastRowSucceeds()
    {
        // 4x2 object filled entirely by one run: no end-of-line at all before the data ends.
        byte[] data = { 0x00, 0x88, 0x07 };
        Assert.True(PgsRleDecoder.TryDecode(data, 8, 1, out var px, out var error));
        Assert.Null(error);
        Assert.All(px, b => Assert.Equal(7, b));
    }

    [Fact]
    public void APayloadEndingWithoutEndOfLineStillDecodesWhatItHas()
    {
        // Two pixels on a four-wide row, then the payload stops.
        byte[] data = { 0x01, 0x02 };
        Assert.True(PgsRleDecoder.TryDecode(data, 4, 1, out var px, out _));
        Assert.Equal(new byte[] { 1, 2, 0, 0 }, px);
    }

    [Fact]
    public void ARunLongerThanTheRowIsClippedNotRejected()
    {
        // A short colour run of 30 on a 10-wide row: some encoders pad the final run. Clipping
        // keeps the rest of the object usable; failing the whole object loses the subtitle.
        byte[] data = { 0x00, 0x9E, 0x05, 0x00, 0x00 };
        Assert.True(PgsRleDecoder.TryDecode(data, 10, 1, out var px, out _));
        Assert.All(px, b => Assert.Equal(5, b));
    }

    [Fact]
    public void AnObjectWithFewerRowsThanDeclaredKeepsTheRowsItHas()
    {
        // Three rows declared, two delivered. The missing row stays transparent and the object
        // is still usable: rejecting it would drop a subtitle because the encoder was terse.
        byte[] data = { 0x09, 0x00, 0x00, 0x08, 0x00, 0x00 };
        Assert.True(PgsRleDecoder.TryDecode(data, 1, 3, out var px, out _));
        Assert.Equal(new byte[] { 9, 8, 0 }, px);
    }

    [Fact]
    public void APaddedFinalRunIsSilentBecauseItIsNormal()
    {
        // Cutting mid-row is how an encoder pads; warning about it would fire on healthy files.
        byte[] data = { 0x01, 0x02 };
        Assert.True(PgsRleDecoder.TryDecode(data, 4, 2, out _, out var error));
        Assert.Null(error);
    }

    [Fact]
    public void AZeroLengthRunIsIgnoredRatherThanLooping()
    {
        // 0x00 0x80 0x00 is a "short colour run" with length 0. Treating it as a no-op keeps
        // the decoder moving; treating it as data would stall or corrupt the row.
        byte[] data = { 0x00, 0x80, 0x00, 0x03, 0x00, 0x00 };
        Assert.True(PgsRleDecoder.TryDecode(data, 1, 1, out var px, out _));
        Assert.Equal(new byte[] { 3 }, px);
    }

    [Fact]
    public void ATrailingPartialTripleDoesNotThrow()
    {
        // 0x00 0xC0 with no length low byte: a long colour run cut short.
        byte[] data = { 0x00, 0xC0 };
        Assert.False(PgsRleDecoder.TryDecode(data, 4, 1, out _, out var error));
        Assert.NotNull(error);
    }

    [Fact]
    public void AnAllTransparentObjectDecodesToZeroes()
    {
        // A legal object with no ink: the extractor must be able to tell "empty" from "failed".
        // 0x00 0x04 is a short zero run of four, then end of line.
        byte[] data = { 0x00, 0x04, 0x00, 0x00 };
        Assert.True(PgsRleDecoder.TryDecode(data, 4, 1, out var px, out _));
        Assert.All(px, b => Assert.Equal(0, b));
    }
}
