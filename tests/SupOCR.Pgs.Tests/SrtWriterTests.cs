using SupOCR.Domain;
using SupOCR.Subtitles;
using Xunit;

namespace SupOCR.Pgs.Tests;

public class SrtWriterTests
{
    private static SubtitleEvent E(string id, long start, long end, int order = 0) => new()
    {
        EventId = id,
        StartPts = start,
        EndPts = end,
        CompositionNumber = 0,
        SourceOrder = order,
        State = CompositionState.Normal,
    };

    [Fact]
    public void FormatsTimestampsAndKeepsOrder()
    {
        var lines = new List<FinalLine>
        {
            new(E("a", 90_000, 180_000), "first", true),
            new(E("b", 180_000, 270_000), "second", true),
        };

        var srt = SrtWriter.Build(lines);
        Assert.Contains("00:00:01,000 --> 00:00:02,000", srt);
        Assert.Contains("00:00:02,000 --> 00:00:03,000", srt);
        Assert.StartsWith("1", srt);
    }

    [Fact]
    public void SortsByTimestampNotInputOrder()
    {
        var lines = new List<FinalLine>
        {
            new(E("late", 180_000, 270_000, 0), "late", true),
            new(E("early", 90_000, 180_000, 1), "early", true),
        };

        var srt = SrtWriter.Build(lines);
        Assert.True(srt.IndexOf("early", StringComparison.Ordinal) < srt.IndexOf("late", StringComparison.Ordinal));
    }

    [Fact]
    public void SkipsEmptyTextWithoutConsumingACueNumber()
    {
        var lines = new List<FinalLine>
        {
            new(E("a", 90_000, 180_000, 0), "one", true),
            new(E("b", 180_000, 270_000, 1), "   ", true),
            new(E("c", 270_000, 360_000, 2), "three", true),
        };

        var srt = SrtWriter.Build(lines);
        Assert.StartsWith("1\n", srt);
        Assert.Contains("\n2\n", srt);
        Assert.DoesNotContain("\n3\n", srt);
    }

    [Fact]
    public void ValidateFlagsInvertedTimes()
    {
        var lines = new List<FinalLine> { new(E("a", 180_000, 90_000), "x", true) };
        var issues = SrtWriter.Validate(lines);
        Assert.Contains(issues, i => i.Kind == "inverted-time");
    }

    [Fact]
    public void ValidateFlagsUnconfirmed()
    {
        var lines = new List<FinalLine> { new(E("a", 0, 90_000), "x", false) };
        var issues = SrtWriter.Validate(lines);
        Assert.Contains(issues, i => i.Kind == "unconfirmed");
    }

    [Fact]
    public void KeepsLineBreaksInsideCue()
    {
        var lines = new List<FinalLine> { new(E("a", 0, 90_000), "line one\nline two", true) };
        var srt = SrtWriter.Build(lines);
        Assert.Contains("line one\nline two", srt);
    }
}
