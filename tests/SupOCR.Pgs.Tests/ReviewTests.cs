using SupOCR.Domain;
using Xunit;

namespace SupOCR.Pgs.Tests;

public class ReviewTests
{
    private static ReviewItem Item(string ocr = "原文", string proposed = "") => new()
    {
        EventId = "e1",
        StartPts = 0,
        EndPts = 90_000,
        SourceOrder = 0,
        OcrText = ocr,
        ProposedText = proposed,
    };

    [Fact]
    public void EffectiveTextFallsBackToOcrWhenUnconfirmed()
    {
        var item = Item();
        Assert.Equal("原文", item.EffectiveText);
        Assert.False(item.IsConfirmed);
    }

    [Fact]
    public void AcceptingSuggestionWritesManualText()
    {
        var item = Item("原丈", "原文");
        item.AcceptSuggestion();

        Assert.Equal("原文", item.FinalText);
        Assert.Equal("原文", item.EffectiveText);
        Assert.True(item.IsConfirmed);
        Assert.Equal(ReviewState.Confirmed, item.State);
    }

    [Fact]
    public void AcceptingWithNoSuggestionChangesNothing()
    {
        var item = Item();
        item.AcceptSuggestion();

        Assert.Equal(string.Empty, item.FinalText);
        Assert.False(item.IsConfirmed);
    }

    [Fact]
    public void RejectingKeepsOcrTextAndDropsSuggestion()
    {
        var item = Item("原丈", "原文");
        item.RejectSuggestion();

        Assert.Equal("原丈", item.EffectiveText);
        Assert.Equal(string.Empty, item.ProposedText);
        Assert.True(item.IsConfirmed);
    }

    [Fact]
    public void ResetReturnsToOcrAndClearsConfirmation()
    {
        var item = Item("原丈", "原文");
        item.AcceptSuggestion();
        item.ResetToOcr();

        Assert.Equal("原丈", item.EffectiveText);
        Assert.False(item.IsConfirmed);
        Assert.Equal(ReviewState.Pending, item.State);
    }

    [Fact]
    public void ManualEditOverridesSuggestion()
    {
        var item = Item("原丈", "原文");
        item.EditManually("人工改的");

        Assert.Equal("人工改的", item.EffectiveText);
        Assert.True(item.IsConfirmed);
    }

    [Fact]
    public void EmptyManualEditIsNotConfirmed()
    {
        var item = Item("原丈");
        item.EditManually("   ");

        Assert.False(item.IsConfirmed);
    }

    [Fact]
    public void SummariserCountsEachBucket()
    {
        var a = Item("文本一");
        var b = Item("文本二", "建议");
        b.State = ReviewState.SuggestionProposed;
        var c = Item(string.Empty);
        c.State = ReviewState.OcrFailed;
        var d = Item("文本四");
        d.EditManually("人工确认");

        var s = ReviewSummariser.Summarise(new[] { a, b, c, d });

        Assert.Equal(4, s.Total);
        Assert.Equal(1, s.Confirmed);
        Assert.Equal(3, s.Pending);
        Assert.Equal(1, s.OcrFailed);
        Assert.Equal(1, s.WithSuggestion);
        Assert.Equal(1, s.MissingText);
    }
}
