using SupOCR.Ocr;
using Xunit;

namespace SupOCR.Pgs.Tests;

public class DeepSeekBoxMapperTests
{
    // Three slots on a 3000 px page: 0..1000, 1000..2000, 2000..3000
    private static readonly OcrSlotHint[] Slots =
    {
        new("#001", 0, 1000),
        new("#002", 1000, 2000),
        new("#003", 2000, 3000),
    };

    private const int PageHeight = 3000;

    // DeepSeek reports box coordinates normalised to 0..1000 of the page, so a y of 400
    // on a 3000 px page means 1200 px. Writing pixel values here made every slot lookup
    // fall off the page and hid a real mapper bug behind a broken fixture.

    [Fact]
    public void MapsRefToTheBoxThatFollowsIt()
    {
        var text =
            "<|ref|>alpha<|/ref|><|box|>[[10, 100, 900, 200]]<|/box|>" +
            "<|ref|>beta<|/ref|><|box|>[[10, 400, 900, 466]]<|/box|>";

        var lines = DeepSeekBoxMapper.Map(text, PageHeight, Slots);

        Assert.Equal(2, lines.Count);
        Assert.Equal("#001", lines[0].Label);
        Assert.Equal("alpha", lines[0].Text);
        Assert.Equal("#002", lines[1].Label);
        Assert.Equal("beta", lines[1].Text);
    }

    [Fact]
    public void MissingBoxDoesNotShiftLaterText()
    {
        // A ref with no box, then a later ref WITH a box. Index-based pairing would
        // attach the second text to the first slot.
        var text =
            "<|ref|>orphan<|/ref|>" +
            "<|ref|>third<|/ref|><|box|>[[10, 733, 900, 800]]<|/box|>";

        var lines = DeepSeekBoxMapper.Map(text, PageHeight, Slots);

        Assert.Single(lines);
        Assert.Equal("#003", lines[0].Label);
        Assert.Equal("third", lines[0].Text);
    }

    [Fact]
    public void BoxOutsideEverySlotIsDropped()
    {
        var text = "<|ref|>watermark<|/ref|><|box|>[[10, 4000, 900, 4200]]<|/box|>";
        var lines = DeepSeekBoxMapper.Map(text, PageHeight, Slots);
        Assert.Empty(lines);
    }

    [Fact]
    public void InvertedBoxIsNormalised()
    {
        // y1 below y2: centre must still land in the middle slot.
        var text = "<|ref|>flipped<|/ref|><|box|>[[10, 466, 900, 400]]<|/box|>";
        var lines = DeepSeekBoxMapper.Map(text, PageHeight, Slots);

        Assert.Single(lines);
        Assert.Equal("#002", lines[0].Label);
    }

    [Fact]
    public void TwoLineBlockStaysOneLine()
    {
        var text = "<|ref|>好的\n待会你同我一道去<|/ref|><|box|>[[10, 100, 900, 900]]<|/box|>";
        var lines = DeepSeekBoxMapper.Map(text, PageHeight, Slots);

        Assert.Single(lines);
        Assert.Contains("\n", lines[0].Text);
    }

    [Fact]
    public void OrderFallbackRefusesUnevenCounts()
    {
        var lines = DeepSeekBoxMapper.MapByOrder("a\nb", Slots, out var truncated);

        Assert.Empty(lines);
        Assert.False(truncated);
    }

    [Fact]
    public void OrderFallbackFlagsTruncation()
    {
        var lines = DeepSeekBoxMapper.MapByOrder("a\nb\nc\nd", Slots, out var truncated);

        Assert.Empty(lines);
        Assert.True(truncated);
    }

    [Fact]
    public void OrderFallbackAcceptsExactMatch()
    {
        var lines = DeepSeekBoxMapper.MapByOrder("a\nb\nc", Slots, out var truncated);

        Assert.Equal(3, lines.Count);
        Assert.Equal("#001", lines[0].Label);
        Assert.Equal("c", lines[2].Text);
        Assert.False(truncated);
    }

    [Fact]
    public void HasMarkersDetectsLayoutOutput()
    {
        Assert.True(DeepSeekBoxMapper.HasMarkers("<|ref|>x<|/ref|><|box|>[[0,0,1,1]]<|/box|>"));
        Assert.False(DeepSeekBoxMapper.HasMarkers("plain text only"));
    }
}
