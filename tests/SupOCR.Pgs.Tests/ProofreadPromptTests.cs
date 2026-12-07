using SupOCR.Ocr;
using Xunit;

namespace SupOCR.Pgs.Tests;

public class ProofreadPromptTests
{
    private static readonly ProofreadItem[] Asked =
    {
        new("e1", 0, "他说道", null),
        new("e2", 0, "第一行\n第二行", "某某"),
        new("e3", 0, "没有问题", null),
    };

    [Fact]
    public void NoChangeTokenProducesNoProposal()
    {
        var result = ProofreadPrompt.Parse("e1|他说到\ne2|=\ne3|=", Asked);

        Assert.Single(result);
        Assert.Equal("e1", result[0].EventId);
        Assert.Equal("他说到", result[0].ProposedText);
    }

    [Fact]
    public void ProposedTextThatMatchesOriginalIsDropped()
    {
        // Repeating the input is not a change; storing it would create a suggestion row
        // that looks like a decision the reviewer still has to make.
        var result = ProofreadPrompt.Parse("e3|没有问题", Asked);
        Assert.Empty(result);
    }

    [Fact]
    public void UnknownIdIsDropped()
    {
        var result = ProofreadPrompt.Parse("e9|凭空造出来的一行\ne1|他说到", Asked);

        Assert.Single(result);
        Assert.Equal("e1", result[0].EventId);
    }

    [Fact]
    public void EscapeSequenceBecomesARealLineBreak()
    {
        var result = ProofreadPrompt.Parse("e2|第一行\\n第二行改", Asked);

        Assert.Single(result);
        Assert.Equal("第一行\n第二行改", result[0].ProposedText);
    }

    [Fact]
    public void FencedOutputIsTolerated()
    {
        var raw = "```\n*e1|他说道了*\n```";
        var result = ProofreadPrompt.Parse(raw, Asked);

        Assert.Single(result);
        Assert.Equal("他说道了", result[0].ProposedText);
    }

    [Fact]
    public void PromptCarriesIdsAndEscapesLineBreaks()
    {
        var prompt = ProofreadPrompt.BuildUserPrompt(Asked);

        Assert.Contains("e1|他说道", prompt);
        Assert.Contains("e2|第一行\\n第二行", prompt);
        Assert.Contains("uncertain characters: 某某", prompt);
    }
}
