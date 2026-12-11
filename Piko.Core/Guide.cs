using System.Globalization;

namespace Piko.Core;

/// One step of a walkthrough: what to say, and what to mark — a control's name, or a spot on the screen.
public sealed record GuideStep(string Say, string Control, (double X, double Y, double W, double H)? Spot)
{
    /// Percentages of the screen, "x,y" or "x,y,width,height".
    public static (double X, double Y, double W, double H)? ParseSpot(string text)
    {
        var n = text.Split(',', StringSplitOptions.TrimEntries)
            .Select(p => double.TryParse(p.TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v is >= 0 and <= 100 ? v : -1).ToArray();
        if (n.Length is not (2 or 4) || n.Any(v => v < 0)) return null;
        var (w, h) = n.Length == 4 ? (n[2], n[3]) : (4.0, 4.0);
        return (n.Length == 4 ? n[0] : Math.Max(0, n[0] - w / 2), n.Length == 4 ? n[1] : Math.Max(0, n[1] - h / 2), w, h);
    }

    /// One step a line: "what to do | control name or x,y". The part after "|" may be left out.
    public static List<GuideStep> Parse(string lines) => lines.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(12)
        .Select(line =>
        {
            var at = line.LastIndexOf('|');
            if (at < 0) return new GuideStep(line, "", null);
            var mark = line[(at + 1)..].Trim();
            var spot = ParseSpot(mark);
            return new GuideStep(line[..at].Trim(), spot is null ? mark : "", spot);
        }).ToList();
}
