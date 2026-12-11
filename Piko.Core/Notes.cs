using System.Text.RegularExpressions;

namespace Piko.Core;

// Ports of Blocks.swift, Lists.swift and Wiki.swift.

public enum BlockKind { Text, Table, Image, Board }

/// A page's Markdown cut into the parts that are drawn differently.
public sealed record Block(BlockKind Kind, string Value = "", List<List<string>>? Rows = null)
{
    public static readonly HashSet<string> Pictures = ["png", "jpg", "jpeg", "gif", "heic", "webp", "tiff"];

    static List<string> Cells(string line)
    {
        var found = new List<string>();
        var cell = "";
        var escaped = false;
        foreach (var c in line.TrimBlanks())
        {
            if (escaped) { cell += c == '|' ? "|" : "\\" + c; escaped = false; }
            else if (c == '\\') escaped = true;
            else if (c == '|') { found.Add(cell); cell = ""; }
            else cell += c;
        }
        found.Add(cell);
        if (found.Count > 0 && found[0].Length == 0) found.RemoveAt(0);
        if (found.Count > 0 && found[^1].TrimBlanks().Length == 0) found.RemoveAt(found.Count - 1);
        return found.Select(c => c.TrimBlanks()).ToList();
    }

    static bool IsRule(string line)
    {
        var t = line.TrimBlanks();
        return t.StartsWith('|') && t.Contains('-') && t.All(c => "|-: ".Contains(c));
    }

    static Block? Embed(string line)
    {
        var t = line.TrimBlanks();
        if (t.Length < 5 || !t.StartsWith("![[", StringComparison.Ordinal) || !t.EndsWith("]]", StringComparison.Ordinal)) return null;
        var name = t[3..^2];
        var ext = Core.Text.Extension(name).ToLowerInvariant();
        return Pictures.Contains(ext) ? new(BlockKind.Image, name) : ext == "canvas" ? new(BlockKind.Board, name) : null;
    }

    public static List<Block> Parse(string body)
    {
        var lines = body.Split('\n');
        var found = new List<Block>();
        var words = new List<string>();
        var fenced = false;
        void Flush()
        {
            if (words.Count == 0) return;
            found.Add(new(BlockKind.Text, string.Join('\n', words)));
            words.Clear();
        }
        for (var i = 0; i < lines.Length;)
        {
            var line = lines[i];
            if (line.StartsWith("```", StringComparison.Ordinal)) fenced = !fenced;
            if (!fenced && Embed(line) is { } embed) { Flush(); found.Add(embed); i++; continue; }
            if (!fenced && line.StartsWith('|') && i + 1 < lines.Length && IsRule(lines[i + 1]))
            {
                Flush();
                var rows = new List<List<string>> { Cells(line) };
                for (i += 2; i < lines.Length && lines[i].StartsWith('|'); i++) rows.Add(Cells(lines[i]));
                var width = Math.Max(1, rows.Max(r => r.Count));
                foreach (var row in rows) while (row.Count < width) row.Add("");
                found.Add(new(BlockKind.Table, Rows: rows));
                continue;
            }
            words.Add(line);
            i++;
        }
        Flush();
        return found;
    }

    public string Markdown
    {
        get
        {
            if (Kind == BlockKind.Text) return Value;
            if (Kind != BlockKind.Table) return $"![[{Value}]]";
            if (Rows is not { Count: > 0 } rows) return "";
            static string Line(IEnumerable<string> r) => "| " + string.Join(" | ", r.Select(c => c.Replace("|", "\\|").Replace("\n", " "))) + " |";
            return string.Join('\n', new[] { Line(rows[0]), Line(rows[0].Select(_ => "---")) }.Concat(rows.Skip(1).Select(Line)));
        }
    }

    public static string Join(IEnumerable<Block> blocks) => string.Join('\n', blocks.Select(b => b.Markdown));
}

/// What "/" and "[[" offer while typing.
public sealed record Choice(string Name, string Insert);

public static class SlashChoices
{
    public static Choice[] Blocks(DateTime now) =>
    [
        new("Heading", "## "), new("Smaller heading", "### "), new("To-do", Lists.Open), new("Bullet", "• "), new("Numbered list", "1. "),
        new("Quote", "> "), new("Code block", "```\n\n```"), new("Table", "| Item | Notes |\n| --- | --- |\n|  |  |"),
        new("Board", "| Task | Status |\n| --- | --- |\n|  | To do |"), new("Divider", "---\n"),
        new("Today's date", now.ToString("d MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture)), new("Link to a page", "[["),
    ];

    /// What was just typed opens a menu: "/" at the start of a word, or "[[". Returns the trigger's length, or 0.
    public static int Trigger(string text, int cursor)
    {
        if (cursor < 1 || cursor > text.Length) return 0;
        if (text[cursor - 1] == '/') return cursor == 1 || char.IsWhiteSpace(text[cursor - 2]) ? 1 : 0;
        return cursor >= 2 && text[cursor - 1] == '[' && text[cursor - 2] == '[' ? 2 : 0;
    }
}

/// A replacement in a note's text. Positions are UTF-16 units, as on the Mac.
public readonly record struct Edit(int Location, int Length, string Text)
{
    public string Apply(string to) => to[..Location] + Text + to[(Location + Length)..];
}

/// How lists behave while typing.
public static class Lists
{
    public const string Open = "☐ ", Done = "☑ ";

    internal static (string Indent, string Mark)? Marker(string line)
    {
        var indent = line.Indent();
        var rest = line[indent.Length..];
        foreach (var mark in new[] { Open, Done, "• ", "- ", "* ", "## " })
            if (rest.StartsWith(mark, StringComparison.Ordinal)) return (indent, mark);
        var number = Regex.Match(rest, @"^\d{1,3}[.)] ");
        return number.Success ? (indent, number.Value) : null;
    }

    static bool IsBox(string mark) => mark is Open or Done;

    /// An indented line of plain words belongs to the item above it.
    internal static bool IsDescription(string line, string under) => line.Indent().Length >= under.Length + 2 && Marker(line) is null;

    public static Edit? OnShiftReturn(string text, int cursor) =>
        Owner(text, cursor) is { } box ? new Edit(cursor, 0, "\n" + box.Indent + "    ") : null;

    static (string Indent, string Mark)? Owner(string text, int cursor)
    {
        if (cursor < 0 || cursor > text.Length) return null;
        var lines = text[..cursor].Split('\n');
        var below = new List<string>();
        for (var i = lines.Length - 1; i >= 0; i--)
        {
            var line = lines[i];
            if (Marker(line) is { } found)
                return IsBox(found.Mark) && below.All(l => IsDescription(l, found.Indent) || l.All(char.IsWhiteSpace)) ? found : null;
            if (line.Indent().Length == 0) return null;
            below.Add(line);
        }
        return null;
    }

    static int LineStart(string text, int cursor) => cursor == 0 ? 0 : text.LastIndexOf('\n', cursor - 1) + 1;

    /// What Return should do: start the next item, or end the list on an empty one. Null means an ordinary new line.
    public static Edit? OnReturn(string text, int cursor)
    {
        if (cursor < 0 || cursor > text.Length) return null;
        var start = LineStart(text, cursor);
        var end = text.IndexOf('\n', cursor);
        if (end < 0) end = text.Length;
        var line = text[start..end];
        if (Marker(line) is not { } found)
        {
            if (Owner(text, cursor) is not { } box) return null;
            return line.TrimBlanks().Length == 0
                ? new Edit(start, end - start, box.Indent + Open)
                : new Edit(cursor, 0, "\n" + box.Indent + Open);
        }
        var head = found.Indent.Length + found.Mark.Length;
        if (found.Mark == "## " || cursor - start < head) return null;
        if (line[head..].TrimBlanks().Length == 0) return new Edit(start, end - start, "");
        var next = found.Mark == Done ? Open : found.Mark;
        var digits = new string(next.TakeWhile(char.IsAsciiDigit).ToArray());
        if (digits.Length > 0) next = (int.Parse(digits) + 1) + next[digits.Length..];
        return new Edit(cursor, 0, "\n" + found.Indent + next);
    }

    /// Typing a space after "[]" or "-" at the start of a line makes a checkbox or bullet.
    public static Edit? OnSpace(string text, int cursor)
    {
        if (cursor < 0 || cursor > text.Length) return null;
        var start = LineStart(text, cursor);
        var typed = text[start..cursor];
        var mark = typed.TrimBlanks() switch
        {
            "[]" or "[ ]" => Open,
            "[x]" or "[X]" => Done,
            "-" or "*" => "• ",
            _ => null,
        };
        return mark is null ? null : new Edit(start, cursor - start, typed.Indent() + mark);
    }

    public static Edit? Tick(string text, int location)
    {
        if (location < 0 || location >= text.Length) return null;
        return text[location] switch
        {
            '☐' => new Edit(location, 1, "☑"),
            '☑' => new Edit(location, 1, "☐"),
            _ => null,
        };
    }

    /// Turns the cursor's line into this kind of item, or back into plain text if it already is.
    public static Edit Toggle(string mark, string text, int cursor)
    {
        var at = Math.Clamp(cursor, 0, text.Length);
        var start = LineStart(text, at);
        var end = text.IndexOf('\n', at);
        var found = Marker(text[start..(end < 0 ? text.Length : end + 1)]);
        var indent = found?.Indent ?? "";
        var head = found is { } f ? f.Indent.Length + f.Mark.Length : 0;
        var same = found is { } g && (g.Mark == mark || (mark == Open && g.Mark == Done));
        return new Edit(start, head, same ? indent : indent + mark);
    }
}

/// Obsidian-style [[links]] between note pages.
public static class Wiki
{
    public static List<string> Links(string text) =>
        Regex.Matches(text, @"(?<!!)\[\[([^\[\]\n]+)\]\]").Select(m => m.Groups[1].Value.TrimBlanks()).ToList();

    public static List<Item> Backlinks(Item page, IEnumerable<Item> items) =>
        items.Where(i => i.Kind == Kind.Note && i.Id != page.Id &&
            Links(i.Text).Any(l => string.Equals(l, page.Title, StringComparison.OrdinalIgnoreCase))).ToList();

    public static string Preview(string body)
    {
        var plain = body.Length > 600 ? body[..600] : body;
        foreach (var pattern in new[] { @"!\[\[[^\]]*\]\]", @"(?m)^\|[-:| ]+$" }) plain = Regex.Replace(plain, pattern, "");
        plain = plain.Replace("|", " ");
        plain = Regex.Replace(plain, @"@\d{4}-\d{2}-\d{2} \d{2}:\d{2}", "");
        plain = Regex.Replace(plain, @"(?m)^\s*(#{1,3} |> |```.*$|———)", "");
        plain = plain.Replace("[[", "").Replace("]]", "").Replace("**", "");
        return string.Join(' ', plain.Words().Take(30));
    }

    public static List<string> Tags(string text) => text.Words().Where(w => w.Length > 1 && w[0] == '#' && char.IsLetter(w[1])).ToList();
}
