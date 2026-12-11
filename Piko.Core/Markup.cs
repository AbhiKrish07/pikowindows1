using System.Text.RegularExpressions;

namespace Piko.Core;

public enum MarkStyle { Title, Heading, Subheading, Bold, Italic, Code, Quote, Done, Link, Faint }

public readonly record struct Mark(int Start, int Length, MarkStyle Style);

/// Which parts of a page's text are drawn differently. The text itself is never changed.
public static class Markup
{
    static readonly (Regex Find, MarkStyle Style, int Marker)[] Inline =
    [
        (new(@"\*\*([^*\n]+)\*\*"), MarkStyle.Bold, 2),
        (new(@"(?<![*\w])\*([^*\n]+)\*(?![*\w])"), MarkStyle.Italic, 1),
        (new(@"`([^`\n]+)`"), MarkStyle.Code, 1),
        (new(@"\[\[([^\]\n]+)\]\]"), MarkStyle.Link, 2),
    ];

    public static List<Mark> Find(string text)
    {
        var found = new List<Mark>();
        var at = 0;
        var fenced = false;
        var first = true;
        foreach (var line in text.Split('\n'))
        {
            var rest = line.TrimStart();
            var indent = line.Length - rest.Length;
            if (rest.StartsWith("```", StringComparison.Ordinal)) { fenced = !fenced; found.Add(new(at, line.Length, MarkStyle.Faint)); }
            else if (fenced) found.Add(new(at, line.Length, MarkStyle.Code));
            else
            {
                var hashes = rest.StartsWith("### ", StringComparison.Ordinal) ? 3 : rest.StartsWith("## ", StringComparison.Ordinal) ? 2 : rest.StartsWith("# ", StringComparison.Ordinal) ? 1 : 0;
                if (hashes > 0)
                {
                    found.Add(new(at, line.Length, hashes == 1 ? MarkStyle.Title : hashes == 2 ? MarkStyle.Heading : MarkStyle.Subheading));
                    found.Add(new(at + indent, hashes + 1, MarkStyle.Faint));
                }
                else if (first && line.Length > 0 && !rest.StartsWith(Lists.Open, StringComparison.Ordinal)) found.Add(new(at, line.Length, MarkStyle.Title));
                else if (rest.StartsWith("> ", StringComparison.Ordinal)) found.Add(new(at, line.Length, MarkStyle.Quote));
                else if (rest.StartsWith(Lists.Done, StringComparison.Ordinal)) found.Add(new(at + indent + 2, line.Length - indent - 2, MarkStyle.Done));
                foreach (var (find, style, marker) in Inline)
                    foreach (Match m in find.Matches(line))
                    {
                        found.Add(new(at + m.Index + marker, m.Length - marker * 2, style));
                        found.Add(new(at + m.Index, marker, MarkStyle.Faint));
                        found.Add(new(at + m.Index + m.Length - marker, marker, MarkStyle.Faint));
                    }
            }
            if (line.Length > 0) first = false;
            at += line.Length + 1;
        }
        return found.Where(m => m.Length > 0).ToList();
    }

    /// The marks to leave out of sight: every one except on the line being edited (cursor -1: none is).
    /// Code fences stay, or their line would look empty.
    public static List<Mark> Hidden(string text, int cursor)
    {
        int start = -1, end = -1;
        if (cursor >= 0 && cursor <= text.Length)
        {
            start = cursor == 0 ? 0 : text.LastIndexOf('\n', cursor - 1) + 1;
            end = text.IndexOf('\n', cursor);
            if (end < 0) end = text.Length;
        }
        return Find(text).Where(m => m.Style == MarkStyle.Faint && (m.Start < start || m.Start > end)
            && !text.AsSpan(m.Start, m.Length).TrimStart().StartsWith("```")).ToList();
    }

    /// Ticks or unticks the checkbox on the line holding `cursor`; null if that line has none.
    public static Edit? Toggle(string text, int cursor)
    {
        if (cursor < 0 || cursor > text.Length) return null;
        var start = cursor == 0 ? 0 : text.LastIndexOf('\n', cursor - 1) + 1;
        var at = start;
        while (at < text.Length && text[at] is ' ' or '\t') at++;
        if (at + 2 > text.Length) return null;
        var mark = text.Substring(at, 2);
        return mark == Lists.Open ? new Edit(at, 2, Lists.Done) : mark == Lists.Done ? new Edit(at, 2, Lists.Open) : null;
    }
}
