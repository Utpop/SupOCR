using SupOCR.Pgs;
using Xunit;

namespace SupOCR.Pgs.Tests;

public class PtsWrapReportingTests
{
    [Fact]
    public void AWrapIsCounted()
    {
        var unwrapper = new PtsUnwrapper();

        unwrapper.Unwrap(4_000_000_000);
        unwrapper.Unwrap(1_000);            // wrapped past 2^32

        Assert.Equal(1, unwrapper.WrapCount);
    }

    [Fact]
    public void NoWrapMeansNoCount()
    {
        var unwrapper = new PtsUnwrapper();

        for (long pts = 0; pts < 10_000_000; pts += 90_000) unwrapper.Unwrap(pts);

        Assert.Equal(0, unwrapper.WrapCount);
    }

    [Fact]
    public void AStreamThatWrapsIsReportedButStillParses()
    {
        // A 13-hour stream is legitimate; the file has to parse and the wrap has to be said
        // out loud, because a reader of the exported SRT will otherwise wonder why the times
        // continue past the counter's range.
        var unwrapper = new PtsUnwrapper();
        long first = unwrapper.Unwrap(4_294_000_000);
        long second = unwrapper.Unwrap(90_000);

        Assert.True(second > first, "the timeline must stay monotonic across a wrap");
        Assert.Equal(1, unwrapper.WrapCount);
    }
}
