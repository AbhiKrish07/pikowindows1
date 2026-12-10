using System.Globalization;
using System.Text.RegularExpressions;

namespace Piko.Core;

// Ports of Lyrics.swift, CoverColours.swift, PlayerReport.swift, SaverRule.swift and TalkGesture.swift.

public sealed record LyricLine(double Time, string Text);
public sealed record SungWord(double Time, string Text);

public static class Lrc
{
    public static List<LyricLine> Parse(string source)
    {
        var lines = new List<LyricLine>();
        foreach (var raw in source.Split(['\r', '\n', '\u2028', '\u2029', '\u0085']))
        {
            var matches = Regex.Matches(raw, @"\[(\d{1,3}):(\d{2}(?:\.\d{1,3})?)\]", RegexOptions.ECMAScript);
            if (matches.Count == 0) continue;
            var last = matches[^1];
            var text = raw[(last.Index + last.Length)..].TrimBlanks();
            foreach (Match m in matches)
                lines.Add(new(double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) * 60
                    + double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), text));
        }
        return lines.OrderBy(l => l.Time).ToList();
    }

    public static int? Index(IReadOnlyList<LyricLine> lines, double time)
    {
        for (var i = lines.Count - 1; i >= 0; i--)
            if (lines[i].Time <= time) return i;
        return null;
    }

    /// A file-system safe name for a song, the same as the Mac's cache names.
    public static string Key(string artist, string title) =>
        string.Concat($"{artist} - {title}".ToLowerInvariant().Graphemes()
            .Select(g => char.IsLetter(g, 0) || char.IsNumber(g, 0) || g is " " or "-" ? g : "_").Take(120));

    public static List<SungWord> Words(IReadOnlyList<LyricLine> lines)
    {
        var found = new List<SungWord>();
        for (var i = 0; i < lines.Count; i++)
        {
            var words = lines[i].Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) continue;
            var gap = i + 1 < lines.Count ? lines[i + 1].Time - lines[i].Time : 5;
            var weights = words.Select(w => Syllables(w) + 0.35).ToArray();
            var total = weights.Sum();
            var span = Math.Max(0.2, Math.Min(gap * 0.9, total * 0.3 + 0.2));
            var used = 0.0;
            for (var w = 0; w < words.Length; w++)
            {
                found.Add(new(lines[i].Time + span * used / total, words[w]));
                used += weights[w];
            }
        }
        return found;
    }

    public static int Syllables(string word)
    {
        var letters = new string(word.ToLowerInvariant().Where(char.IsLetter).ToArray());
        if (letters.Length == 0) return 1;
        if (letters.Any(c => !char.IsAscii(c))) return Math.Max(1, letters.Length / 2);
        var count = 0;
        var inVowel = false;
        foreach (var c in letters)
        {
            var vowel = "aeiouy".Contains(c);
            if (vowel && !inVowel) count++;
            inVowel = vowel;
        }
        if (letters.Length > 2 && letters.EndsWith('e') && !letters.EndsWith("le", StringComparison.Ordinal) && count > 1) count--;
        return Math.Max(1, count);
    }

    public static string CleanTitle(string title)
    {
        var t = title;
        foreach (var pattern in new[] { @"\s+-\s+.*(remaster|version|edit|mix|live|mono|stereo).*$", @"\s*[\(\[](feat\.?|ft\.?|with|remaster|live)[^\)\]]*[\)\]]" })
            t = Regex.Replace(t, pattern, "", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        t = t.TrimBlanks();
        return t.Length == 0 ? title : t;
    }
}

public readonly record struct Hsb(double H, double S, double B);

public static class CoverColours
{
    public static (Hsb Main, Hsb Second) Pick(IReadOnlyList<(double R, double G, double B)> pixels)
    {
        var grey = new Hsb(0, 0, 0.5);
        if (pixels.Count == 0) return (grey, grey);
        var all = pixels.Select(ToHsb).ToList();
        static int Bin(Hsb p) => Math.Min(17, (int)(p.H * 18));
        var bins = new double[18];
        foreach (var p in all)
            if (p.S > 0.12 && p.B > 0.12) bins[Bin(p)] += p.S * p.S * (0.25 + p.B);
        Hsb Colour(int bin)
        {
            var members = all.Where(p => p.S > 0.12 && p.B > 0.12 && Bin(p) == bin).ToList();
            double n = Math.Max(1, members.Count);
            return new(members.Sum(p => p.H) / n, members.Sum(p => p.S) / n, members.Sum(p => p.B) / n);
        }
        if (!(bins.Sum() / all.Count > 0.012))
        {
            var level = all.Average(p => p.B);
            var main2 = new Hsb(all.MaxBy(p => p.S).H, Math.Min(0.1, all.Average(p => p.S)), level);
            return (main2, new(main2.H, main2.S, level * 0.6));
        }
        var first = Array.IndexOf(bins, bins.Max());
        var main = Colour(first);
        var others = Enumerable.Range(0, 18)
            .Where(i => Math.Min(Math.Abs(i - first), 18 - Math.Abs(i - first)) >= 2 && bins[i] > bins[first] * 0.2).ToList();
        return (main, others.Count > 0 ? Colour(others.MaxBy(i => bins[i])) : new(main.H, main.S, main.B * 0.65));
    }

    static Hsb ToHsb((double R, double G, double B) c)
    {
        var (r, g, b) = c;
        var top = Math.Max(r, Math.Max(g, b));
        var spread = top - Math.Min(r, Math.Min(g, b));
        var h = 0.0;
        if (spread > 0)
        {
            h = top == r ? (g - b) / spread : top == g ? (b - r) / spread + 2 : (r - g) / spread + 4;
            h /= 6;
            if (h < 0) h += 1;
        }
        return new(h, top > 0 ? spread / top : 0, top);
    }
}

public sealed record PlayerReport(string Title, double Position, double Stamp, bool Playing)
{
    public double Elapsed(double now) => Position + (Playing && Stamp > 0 ? Math.Max(0, now - Stamp) : 0);

    public bool Disagrees(string? title, double elapsed, bool playing, double now) =>
        title != Title || playing != Playing || Math.Abs(Elapsed(now) - elapsed) > 1.5;
}

public static class SaverRule
{
    public static bool ShouldStart(double idle, int minutes, bool screenHeld, bool busy) =>
        minutes > 0 && !screenHeld && !busy && idle >= minutes * 60.0;

    public static bool ShouldEnd(double idle, double shownFor) => shownFor > 1 && idle < shownFor - 0.8;
}

public enum TalkEvent { Start, Send, Cancel }

/// Hold-to-talk as a small state machine. On Windows the second key is Alt.
public sealed class TalkGesture
{
    public bool Holding { get; private set; }
    public bool Active { get; private set; }

    public TalkEvent? Modifiers(bool control, bool option, bool command, bool shift)
    {
        var only = control && option && !command && !shift;
        if (only && !Holding) { Holding = true; return null; }
        if (!only && Holding)
        {
            Holding = false;
            if (Active) { Active = false; return TalkEvent.Send; }
        }
        return null;
    }

    public TalkEvent? Settled()
    {
        if (!Holding || Active) return null;
        Active = true;
        return TalkEvent.Start;
    }

    public TalkEvent? KeyTyped()
    {
        if (!Holding) return null;
        Holding = false;
        if (!Active) return null;
        Active = false;
        return TalkEvent.Cancel;
    }
}

/// Reads the [POINT:x,y:label:screenN] tag that tells Wisp where to point.
public static class PointTag
{
    public sealed record Point(double X, double Y, string Label, int? Screen);

    public static Point? Parse(string text)
    {
        var m = Regex.Match(text, @"\[POINT:\s*(-?\d+(?:\.\d+)?)\s*,\s*(-?\d+(?:\.\d+)?)\s*(?::([^\]:]*))?(?::\s*screen(\d+))?\s*\]");
        if (!m.Success) return null;
        return new(double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture),
            m.Groups[3].Value.TrimBlanks(), int.TryParse(m.Groups[4].Value, out var screen) ? screen : null);
    }

    public static string Strip(string text) => Regex.Replace(text, @"\[POINT:[^\]]*\]", "").Trim();
}
