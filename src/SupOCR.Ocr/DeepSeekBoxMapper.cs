using System.Text.RegularExpressions;

namespace SupOCR.Ocr;

/// <summary>
/// Maps DeepSeek's rich_layout output onto the slots a page was built from.
///
/// The markers arrive in document order as `&lt;|ref|&gt;text&lt;|/ref|&gt;&lt;|box|&gt;[[x1,y1,x2,y2]]&lt;|/box|&gt;`,
/// so a ref belongs to the box that follows it. Pairing by list index instead looks
/// correct on clean output and silently misattributes every text after the first marker
/// that has no box, which is the one failure mode that must not happen: text landing on
/// the wrong event looks like a working pipeline and corrupts the subtitle.
/// </summary>
public static class DeepSeekBoxMapper
{
    private static readonly Regex MarkerPattern = new(
        // Both marker spellings appear in the wild: the documented pipe form and a plain
        // closing tag. Accepting either keeps one parser for both.
        //
        // The text group must not run past the next <|ref|> marker. With a plain lazy
        // group, a ref that has no box swallows every following marker up to the next
        // box, so "orphan" would absorb "<|/ref|><|ref|>third" and land on third's slot.
        // The box is therefore optional and the text is bounded by the next ref.
        @"<\|ref\|>(?<text>(?:(?!<\|ref\|>)[\s\S])*?)(?:<\|/ref\|>|</ref>)" +
        @"(?:\s*<\|box\|>\s*\[\[(?<x1>\d+),\s*(?<y1>\d+),\s*(?<x2>\d+),\s*(?<y2>\d+)\]\]\s*(?:<\|/box\|>|</box>))?",
        RegexOptions.Compiled);

    /// <summary>
    /// Assigns each ref/box pair to the slot whose vertical range contains the box centre.
    /// Coordinates are normalised 0..1000 of the page, so they are scaled by page height.
    /// A box outside every slot is dropped: it is page furniture, not a subtitle.
    /// </summary>
    public static IReadOnlyList<OcrLine> Map(string text, int pageHeight, IReadOnlyList<OcrSlotHint> slots)
    {
        var lines = new List<OcrLine>();
        if (string.IsNullOrEmpty(text) || slots.Count == 0 || pageHeight <= 0) return lines;

        foreach (Match match in MarkerPattern.Matches(text))
        {
            // No box means no position, and an unpositioned line cannot be attributed
            // to a slot without guessing. Drop it rather than shift the others.
            if (!match.Groups["x1"].Success) continue;

            var body = match.Groups["text"].Value.Trim();
            if (body.Length == 0) continue;

            int y1 = int.Parse(match.Groups["y1"].Value);
            int y2 = int.Parse(match.Groups["y2"].Value);

            // Guard against inverted boxes and out-of-range coordinates.
            if (y2 < y1) (y1, y2) = (y2, y1);
            double centrePx = (y1 + y2) / 2.0 / 1000.0 * pageHeight;

            var slot = slots.FirstOrDefault(s => centrePx >= s.TopPx && centrePx <= s.BottomPx);
            if (slot is null) continue;

            lines.Add(new OcrLine(slot.Label, body));
        }

        return lines;
    }

    /// <summary>True when the text carries layout markers at all.</summary>
    public static bool HasMarkers(string text) => !string.IsNullOrEmpty(text) && MarkerPattern.IsMatch(text);

    /// <summary>
    /// Fallback for output without markers: usable only when the line count matches the
    /// slot count exactly. Anything else is refused, because order is the only signal left
    /// and a mismatch would shift every following line.
    /// </summary>
    public static IReadOnlyList<OcrLine> MapByOrder(string text, IReadOnlyList<OcrSlotHint> slots, out bool truncated)
    {
        truncated = false;
        var lines = new List<OcrLine>();

        var plain = text
            .Replace("\r\n", "\n")
            .Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .ToList();

        if (slots.Count == 0 || plain.Count != slots.Count)
        {
            truncated = plain.Count > slots.Count;
            return lines;
        }

        for (int i = 0; i < plain.Count; i++)
            lines.Add(new OcrLine(slots[i].Label, plain[i]));

        return lines;
    }
}
