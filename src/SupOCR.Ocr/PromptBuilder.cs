using System.Text;

namespace SupOCR.Ocr;

/// <summary>
/// Builds the instruction sent alongside a page image.
///
/// The contract is deliberately narrow: answer per printed label, do not invent rows, do
/// not translate. The label is what makes the answer mappable; without it a shifted row
/// silently corrupts every following subtitle.
/// </summary>
public static class PromptBuilder
{
    public const string SystemPrompt =
        "You transcribe text from subtitle images. You answer only with the requested lines " +
        "and nothing else. You never translate, summarise, explain or add commentary.";

    public const string LineBreakToken = @"\n";

    public static string BuildUserPrompt(IReadOnlyList<string> labels, string? extra = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine("The image contains subtitle lines. Each line begins with a label such as #001 in the left column.");
        sb.AppendLine();
        sb.AppendLine("Rules:");
        sb.AppendLine("1. Output one line per label, formatted exactly as <label>|<text>.");
        sb.AppendLine("2. Copy the label exactly as printed. Do not renumber and do not reorder.");
        sb.AppendLine("3. Transcribe in the original language. Keep punctuation and spacing.");
        sb.AppendLine("4. If a subtitle occupies two lines, separate them with a literal backslash-n and keep one output line.");
        sb.AppendLine("5. Do not translate, polish, or add words that are not in the picture.");
        sb.AppendLine("6. If a label is unreadable, omit that line entirely. Never invent text for it.");
        sb.AppendLine("7. If nothing is legible, reply with the single word NONE.");
        sb.AppendLine();
        sb.Append("Expected labels on this image: ");
        sb.Append(string.Join(", ", labels));
        sb.AppendLine(".");

        if (!string.IsNullOrWhiteSpace(extra))
        {
            sb.AppendLine();
            sb.AppendLine(extra);
        }

        return sb.ToString();
    }

    /// <summary>
    /// Parses an engine reply into label/text pairs. Tolerant of fences and stray prose,
    /// strict about the label: rows without a known label are dropped, never guessed.
    /// </summary>
    public static IReadOnlyList<OcrLine> Parse(string raw, IReadOnlyList<string> knownLabels)
    {
        var result = new List<OcrLine>();
        if (string.IsNullOrWhiteSpace(raw)) return result;

        var known = new HashSet<string>(knownLabels, StringComparer.OrdinalIgnoreCase);
        var normalised = raw.Replace("\r\n", "\n").Replace("\r", "\n");

        foreach (var rawLine in normalised.Split('\n'))
        {
            var line = rawLine.Trim().Trim('*', '`', ' ').Trim();
            if (line.Length == 0) continue;
            if (line.Equals("NONE", StringComparison.OrdinalIgnoreCase)) continue;

            int bar = line.IndexOf('|');
            if (bar <= 0) continue;

            var label = line[..bar].Trim().Trim('-', '*', ' ').TrimEnd(':', '.');
            var text = line[(bar + 1)..].Trim();

            if (label.Length == 0) continue;
            if (!label.StartsWith('#')) label = "#" + label;
            if (!known.Contains(label)) continue;

            result.Add(new OcrLine(label, text.Replace(LineBreakToken, "\n")));
        }

        return result;
    }
}
