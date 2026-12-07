using System.Globalization;
using System.Text;
using SupOCR.Domain;

namespace SupOCR.Subtitles;

/// <summary>A text result bound to its event, ready for export.</summary>
public sealed record FinalLine(SubtitleEvent Event, string Text, bool IsConfirmed);

public sealed record SrtIssue(string EventId, string Kind, string Detail);

/// <summary>
/// Writes SRT from confirmed text plus original timestamps.
/// This module never sees images, never calls a model, and never reorders by text.
/// </summary>
public static class SrtWriter
{
    public static IReadOnlyList<SrtIssue> Validate(IEnumerable<FinalLine> lines)
    {
        var issues = new List<SrtIssue>();
        FinalLine? previous = null;

        foreach (var line in lines)
        {
            if (line.Event.StartPts < 0) issues.Add(new SrtIssue(line.Event.EventId, "negative-start", "start < 0"));
            if (line.Event.EndPts <= line.Event.StartPts)
                issues.Add(new SrtIssue(line.Event.EventId, "inverted-time", $"{line.Event.StartPts} -> {line.Event.EndPts}"));

            if (previous is not null && line.Event.StartPts < previous.Event.StartPts)
                issues.Add(new SrtIssue(line.Event.EventId, "out-of-order", "start earlier than previous event"));

            if (string.IsNullOrWhiteSpace(line.Text))
                issues.Add(new SrtIssue(line.Event.EventId, "empty-text", "event has no text"));

            if (!line.IsConfirmed)
                issues.Add(new SrtIssue(line.Event.EventId, "unconfirmed", "text not confirmed"));

            previous = line;
        }

        return issues;
    }

    public static string Build(IReadOnlyList<FinalLine> lines)
    {
        var ordered = lines.OrderBy(l => l.Event.StartPts).ThenBy(l => l.Event.SourceOrder).ToList();
        var sb = new StringBuilder();
        int index = 0;

        foreach (var line in ordered)
        {
            var text = Normalise(line.Text);
            if (string.IsNullOrWhiteSpace(text)) continue;   // empty events do not consume a cue number

            index++;
            sb.Append(index.ToString(CultureInfo.InvariantCulture)).Append('\n');
            sb.Append(Format(line.Event.Start)).Append(" --> ").Append(Format(line.Event.End)).Append('\n');
            sb.Append(text).Append('\n').Append('\n');
        }

        return sb.ToString();
    }

    public static void Write(string path, IReadOnlyList<FinalLine> lines)
        => File.WriteAllText(path, Build(lines), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

    private static string Normalise(string text)
        => text.Replace("\r\n", "\n").Replace("\r", "\n").TrimEnd();

    private static string Format(TimeSpan t)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        return string.Format(
            CultureInfo.InvariantCulture,
            "{0:00}:{1:00}:{2:00},{3:000}",
            (int)t.TotalHours, t.Minutes, t.Seconds, t.Milliseconds);
    }
}
