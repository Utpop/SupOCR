namespace SupOCR.Ocr;

/// <summary>
/// One line handed to proofreading. A row is a region of an event, not the whole event: a
/// two-block subtitle is proofread as two lines and joined back only at export.
/// </summary>
public sealed record ProofreadItem(string EventId, int RegionIndex, string Text, string? Uncertain)
{
    /// <summary>Row key, matching how the text is stored.</summary>
    public string Key => RegionIndex <= 0 ? EventId : EventId + "^" + RegionIndex;
}

/// <summary>What a proofreader proposes for one row. An empty proposal means "no change".</summary>
public sealed record ProofreadSuggestion(string EventId, int RegionIndex, string ProposedText, string? Reason);

/// <summary>
/// A text-only or vision-assisted proofreading engine.
///
/// It never touches timestamps and never writes final text: it can only propose. That is
/// the whole reason the review model keeps three separate texts, and the reason an engine
/// that wanted to overwrite OCR would have to go through a human decision instead.
/// </summary>
public interface IProofreadingEngine
{
    string Name { get; }

    /// <summary>Events per request. Batching is the entire cost lever for a token-billed channel.</summary>
    int PreferredBatchSize { get; }

    Task<IReadOnlyList<ProofreadSuggestion>> ProofreadAsync(
        IReadOnlyList<ProofreadItem> items,
        CancellationToken cancellationToken);
}

/// <summary>
/// Prompt and reply shape for proofreading.
///
/// The reply is line-oriented and keyed by event id for the same reason OCR is keyed by
/// label: an answer that is only ordered cannot be trusted once one row is dropped, and a
/// proofreader that silently shifts rows would rewrite the wrong subtitle.
/// </summary>
public static class ProofreadPrompt
{
    public const string SystemPrompt =
        "You proofread subtitle text that was read from pictures by an OCR pass. " +
        "You fix only what is clearly wrong: misread characters, broken punctuation, " +
        "obvious OCR garbage. You never translate, never rewrite style, never merge or " +
        "split cues, and never add information that is not already implied by the text. " +
        "When a line is already correct you repeat it unchanged.";

    public const string NoChangeToken = "=";

    public static string BuildUserPrompt(IReadOnlyList<ProofreadItem> items)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("Fix OCR errors in the subtitle lines below.");
        sb.AppendLine();
        sb.AppendLine("Rules:");
        sb.AppendLine("1. Answer one line per input line, formatted exactly as <eventId>|<corrected text>.");
        sb.AppendLine("2. Copy the event id exactly. Do not renumber, reorder, merge or drop lines.");
        sb.AppendLine($"3. If a line needs no change, write the id followed by |{NoChangeToken} and nothing else.");
        sb.AppendLine("4. Do not translate. Keep the original language, punctuation style and any bracketed speaker notes.");
        sb.AppendLine("5. A literal backslash-n inside the text is a line break; keep line breaks where they are.");
        sb.AppendLine("6. Never invent text for a line you cannot judge; repeat it or use the no-change token.");
        sb.AppendLine();
        sb.AppendLine("Lines:");

        foreach (var item in items)
        {
            var text = item.Text.Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", "\\n");
            sb.Append(item.Key).Append('|').Append(text);

            if (!string.IsNullOrWhiteSpace(item.Uncertain))
                sb.Append("   (uncertain characters: ").Append(item.Uncertain).Append(')');

            sb.AppendLine();
        }

        return sb.ToString();
    }

    /// <summary>
    /// Parses a reply into suggestions. Ids that were not asked about are dropped: a model
    /// that invents an id is not answering the question, and storing that proposal would
    /// put a correction on an event nobody reviewed.
    /// </summary>
    public static IReadOnlyList<ProofreadSuggestion> Parse(
        string raw,
        IReadOnlyList<ProofreadItem> asked,
        bool ignoreUnchanged = true)
    {
        var result = new List<ProofreadSuggestion>();
        if (string.IsNullOrWhiteSpace(raw)) return result;

        // Keyed by row key so a two-block event's two lines stay distinct; accepting the id
        // alone would attach every correction to the block that happened to be parsed first.
        var originals = asked.ToDictionary(i => i.Key, i => i, StringComparer.OrdinalIgnoreCase);
        var normalised = raw.Replace("\r\n", "\n").Replace("\r", "\n");

        foreach (var rawLine in normalised.Split('\n'))
        {
            var line = rawLine.Trim().Trim('*', '`', ' ').Trim();
            if (line.Length == 0) continue;

            int bar = line.IndexOf('|');
            if (bar <= 0) continue;

            var id = line[..bar].Trim().Trim('-', '*', ' ').TrimEnd(':', '.');
            var text = line[(bar + 1)..].Trim();

            if (!originals.TryGetValue(id, out var item)) continue;
            if (text.Length == 0) continue;

            if (text == NoChangeToken || text == "=" || text.Equals("unchanged", StringComparison.OrdinalIgnoreCase))
            {
                if (!ignoreUnchanged)
                    result.Add(new ProofreadSuggestion(item.EventId, item.RegionIndex, item.Text, null));
                continue;
            }

            var proposed = text.Replace("\\n", "\n");
            if (proposed == item.Text) continue;

            result.Add(new ProofreadSuggestion(item.EventId, item.RegionIndex, proposed, null));
        }

        return result;
    }
}
