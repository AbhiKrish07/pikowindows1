using System.Globalization;

namespace Piko.Core;

public sealed record CalendarEvent(string Title, DateTimeOffset Start, bool AllDay);

/// Reads a calendar feed (.ics): single events and plain daily, weekly, monthly and yearly repeats.
public static class Calendar
{
    public static List<CalendarEvent> Upcoming(string ics, DateTimeOffset now, int days = 7)
    {
        var lines = new List<string>();
        foreach (var raw in ics.Replace("\r\n", "\n").Split('\n'))
            if (raw.Length > 0 && raw[0] is ' ' or '\t' && lines.Count > 0) lines[^1] += raw[1..];
            else lines.Add(raw);

        var found = new List<CalendarEvent>();
        Dictionary<string, (string Value, string Parameters)>? fields = null;
        var skipped = new List<DateTimeOffset>();
        var inner = 0;
        foreach (var line in lines)
        {
            if (line == "BEGIN:VEVENT") { fields = []; skipped = []; continue; }
            if (fields is null) continue;
            if (line.StartsWith("BEGIN:", StringComparison.Ordinal)) { inner++; continue; }
            if (line.StartsWith("END:", StringComparison.Ordinal) && inner > 0) { inner--; continue; }
            if (line == "END:VEVENT") { Add(found, fields, skipped, now, now.AddDays(days)); fields = null; continue; }
            if (inner > 0 || line.IndexOf(':') is not (> 0 and var colon)) continue;
            var head = line[..colon].Split(';', 2);
            var value = line[(colon + 1)..];
            var parameters = head.Length > 1 ? head[1] : "";
            if (head[0] == "EXDATE")
                skipped.AddRange(value.Split(',').Select(v => Time(v, parameters)).OfType<DateTimeOffset>());
            else fields[head[0]] = (value, parameters);
        }
        return found.OrderBy(e => e.Start).ToList();
    }

    static DateTimeOffset? Time(string value, string parameters)
    {
        if (value.Length == 8)
            return DateTime.TryParseExact(value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
                ? new DateTimeOffset(day, TimeZoneInfo.Local.GetUtcOffset(day)) : null;
        var utc = value.EndsWith('Z');
        if (!DateTime.TryParseExact(value.TrimEnd('Z'), "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)) return null;
        if (utc) return new DateTimeOffset(at, TimeSpan.Zero);
        var zone = TimeZoneInfo.Local;
        var named = parameters.Split(';').FirstOrDefault(p => p.StartsWith("TZID=", StringComparison.Ordinal));
        if (named is not null && TimeZoneInfo.TryFindSystemTimeZoneById(named[5..].Trim('"'), out var other)) zone = other;
        return new DateTimeOffset(at, zone.GetUtcOffset(at));
    }

    static void Add(List<CalendarEvent> found, Dictionary<string, (string Value, string Parameters)> fields, List<DateTimeOffset> skipped, DateTimeOffset now, DateTimeOffset until)
    {
        if (!fields.TryGetValue("DTSTART", out var begin) || Time(begin.Value, begin.Parameters) is not { } start) return;
        if (fields.TryGetValue("STATUS", out var status) && status.Value == "CANCELLED") return;
        var title = fields.TryGetValue("SUMMARY", out var summary) ? summary.Value.Replace("\\n", " ").Replace("\\,", ",").Replace("\\;", ";").Replace("\\\\", "\\") : "Busy";
        var allDay = begin.Value.Length == 8;
        // Something that started a little while ago is still worth showing.
        var from = allDay ? now.AddDays(-1) : now.AddMinutes(-30);
        void Keep(DateTimeOffset at)
        {
            if (at > from && at <= until && !skipped.Contains(at)) found.Add(new(title, at, allDay));
        }
        if (!fields.TryGetValue("RRULE", out var rule)) { Keep(start); return; }

        var parts = rule.Value.Split(';').Select(p => p.Split('=', 2)).Where(p => p.Length == 2).ToDictionary(p => p[0], p => p[1]);
        var every = parts.TryGetValue("INTERVAL", out var i) && int.TryParse(i, out var n) && n > 0 ? n : 1;
        var left = parts.TryGetValue("COUNT", out var c) && int.TryParse(c, out var total) ? total : int.MaxValue;
        var end = parts.TryGetValue("UNTIL", out var u) && Time(u, "") is { } last && last < until ? last : until;
        string[] names = ["SU", "MO", "TU", "WE", "TH", "FR", "SA"];
        var weekdays = parts.TryGetValue("BYDAY", out var by) ? by.Split(',').Select(d => Array.IndexOf(names, d)).Where(d => d >= 0).ToHashSet() : [];
        if (weekdays.Count == 0) weekdays.Add((int)start.DayOfWeek);
        parts.TryGetValue("FREQ", out var frequency);
        for (var step = 0; step < 20000 && left > 0; step++)
        {
            DateTimeOffset at;
            if (frequency == "DAILY") at = start.AddDays(step * every);
            else if (frequency == "MONTHLY") at = start.AddMonths(step * every);
            else if (frequency == "YEARLY") at = start.AddYears(step * every);
            else if (frequency == "WEEKLY")
            {
                at = start.AddDays(step);
                var week = (step + ((int)start.DayOfWeek + 6) % 7) / 7;
                if (week % every != 0 || !weekdays.Contains((int)at.DayOfWeek)) { if (at > end) break; continue; }
            }
            else { Keep(start); return; }
            if (at > end) break;
            left--;
            Keep(at);
        }
    }
}
