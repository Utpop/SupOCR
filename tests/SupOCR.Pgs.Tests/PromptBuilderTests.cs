namespace SupOCR.Ocr;

using Xunit;

public class PromptBuilderTests
{
    private static readonly string[] Labels = { "#001", "#002", "#003" };

    [Fact]
    public void ParsesLabelPipeText()
    {
        var lines = PromptBuilder.Parse("#001|hello\n#002|world", Labels);
        Assert.Equal(2, lines.Count);
        Assert.Equal("#001", lines[0].Label);
        Assert.Equal("hello", lines[0].Text);
    }

    [Fact]
    public void RejectsUnknownLabel()
    {
        var lines = PromptBuilder.Parse("#009|not on this page", Labels);
        Assert.Empty(lines);
    }

    [Fact]
    public void ToleratesFencesAndBullets()
    {
        var raw = "```\n- #001|  first  \n* #002|second\n```";
        var lines = PromptBuilder.Parse(raw, Labels);
        Assert.Equal(2, lines.Count);
        Assert.Equal("first", lines[0].Text);
    }

    [Fact]
    public void RestoresLiteralBackslashNToNewline()
    {
        var lines = PromptBuilder.Parse("#001|line one\\nline two", Labels);
        Assert.Single(lines);
        Assert.Contains("\n", lines[0].Text);
    }

    [Fact]
    public void IgnoresNoneAndProse()
    {
        var lines = PromptBuilder.Parse("NONE", Labels);
        Assert.Empty(lines);

        var chatter = PromptBuilder.Parse("Here are the lines you asked for:\n#002|ok", Labels);
        Assert.Single(chatter);
    }

    [Fact]
    public void PromptListsEveryLabel()
    {
        var prompt = PromptBuilder.BuildUserPrompt(Labels);
        foreach (var label in Labels) Assert.Contains(label, prompt);
    }
}
