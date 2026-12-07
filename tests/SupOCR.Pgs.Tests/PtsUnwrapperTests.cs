using SupOCR.Pgs;
using Xunit;

namespace SupOCR.Pgs.Tests;

public class PtsUnwrapperTests
{
    [Fact]
    public void PassesThroughMonotonicValues()
    {
        var u = new PtsUnwrapper();
        Assert.Equal(100, u.Unwrap(100));
        Assert.Equal(200, u.Unwrap(200));
    }

    [Fact]
    public void UnwrapsAfterWrapPoint()
    {
        var u = new PtsUnwrapper();
        long nearMax = (1L << 32) - 100;
        u.Unwrap(nearMax);
        long after = u.Unwrap(50);
        Assert.Equal((1L << 32) + 50, after);
    }

    [Fact]
    public void HandlesRepeatedWrap()
    {
        var u = new PtsUnwrapper();
        u.Unwrap((1L << 32) - 10);
        u.Unwrap(10);
        u.Unwrap((1L << 32) - 10);
        long v = u.Unwrap(10);
        Assert.Equal(2L * (1L << 32) + 10, v);
    }
}
