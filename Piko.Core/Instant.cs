using System.Globalization;
using System.Text.RegularExpressions;

namespace Piko.Core;

/// A command Wisp can do with no AI. Kind: open, quit, place (App on Side), split (Apps), sum (Value),
/// learn (App = phrase, Apps = steps).
public sealed record InstantCommand(string Kind, string App = "", string Side = "", IReadOnlyList<string>? Apps = null, string Value = "");

/// Port of the parsing in Instant.swift.
public static class Instant
{
    const RegexOptions Any = RegexOptions.CultureInvariant;

    static string Clean(string said) => said.ToLowerInvariant().Trim(' ', '.', '!', '?');

    public static InstantCommand? Parse(string said)
    {
        var t = Clean(said);
        if (Learn(t) is { } learned) return learned;
        if (Sum(t) is { } value) return new("sum", Value: value);
        var words = t.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length is 2 or 3 && words[0] is "open" or "quit" or "close") return new(words[0] == "open" ? "open" : "quit", string.Join(' ', words[1..]));
        var split = Regex.Match(t, "^(?:please )?split[ -]?(?:the )?screen(?: (?:between|with|for))? (.+)$", Any);
        if (split.Success)
        {
            var apps = Regex.Split(split.Groups[1].Value, @"\s*(?:,| and | with | & )\s*", Any).Where(a => a.Length > 0).ToList();
            return apps.Count is >= 2 and <= 4 ? new("split", Apps: apps) : null;
        }
        var place = Regex.Match(t, "^(?:put |move )?(.+?) (?:on|to) the (left|right|top|bottom)(?: side)?$", Any);
        return place.Success ? new("place", place.Groups[1].Value, place.Groups[2].Value) : null;
    }

    /// "when I say focus mode, close Slack and open Notes"
    static InstantCommand? Learn(string t)
    {
        var m = Regex.Match(t, "^(?:when|if) i say (.+?)(?:,| then) (?:then )?(.+)$", Any);
        if (!m.Success) return null;
        var steps = Regex.Split(m.Groups[2].Value, " and then | and |, ", Any).Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
        return steps.Count > 0 && steps.All(s => Parse(s) is { Kind: "open" or "quit" or "place" })
            ? new("learn", m.Groups[1].Value.Trim(), Apps: steps) : null;
    }

    /// Simple sums, worked out left to right with times and divide first.
    static string? Sum(string t)
    {
        var math = t.Replace("what's", "").Replace("what is", "").Replace("calculate", "").Replace(" times ", "*").Replace(" plus ", "+")
            .Replace(" minus ", "-").Replace(" divided by ", "/").Replace(" x ", "*").Replace(" ", "");
        if (!Regex.IsMatch(math, @"^\d+(\.\d+)?([+\-*/]\d+(\.\d+)?)+$", Any)) return null;
        var parts = Regex.Split(math, @"([+\-*/])", Any);
        try
        {
            var terms = new List<decimal> { decimal.Parse(parts[0], CultureInfo.InvariantCulture) };
            for (var i = 1; i + 1 < parts.Length; i += 2)
            {
                var n = decimal.Parse(parts[i + 1], CultureInfo.InvariantCulture);
                if (parts[i] == "*") terms[^1] *= n;
                else if (parts[i] == "/") { if (n == 0) return null; terms[^1] /= n; }
                else terms.Add(parts[i] == "-" ? -n : n);
            }
            return Math.Round(terms.Sum(), 4).ToString("0.####", CultureInfo.InvariantCulture);
        }
        catch (OverflowException) { return null; }
    }
}
