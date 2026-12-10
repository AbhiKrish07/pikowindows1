using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Piko.Core;

// Ports of Parser.swift, Due.swift and Tasks.swift.

public enum CaptureKind { Empty, Note, Link, Memory, Reminder, ReminderNeedsTime }

public sealed record Capture(CaptureKind Kind, string Text = "", DateTimeOffset? At = null);

public static class CaptureParser
{
    const RegexOptions Any = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    public static Capture Parse(string raw, DateTimeOffset? now = null)
    {
        var text = raw.Trim();
        if (text.Length == 0) return new(CaptureKind.Empty);
        if (Strip(text, @"^remind me\b(\s+to\b|\s+that\b)?") is { } wanted) return Reminder(wanted, now ?? DateTimeOffset.Now);
        if (Strip(text, @"^remember\b(\s+that\b)?") is { } fact)
            return fact.Length == 0 ? new(CaptureKind.Empty) : new(CaptureKind.Memory, fact);
        if (Regex.IsMatch(text, @"^https?://\S+$", Any)) return new(CaptureKind.Link, text);
        return new(CaptureKind.Note, text);
    }

    static string? Strip(string text, string pattern)
    {
        var m = Regex.Match(text, pattern, Any);
        return m.Success ? text[(m.Index + m.Length)..].Trim() : null;
    }

    static string Tidy(string text)
    {
        foreach (var (said, meant) in new[] { ("half an hour", "30 minutes"), ("an hour", "1 hour"), ("a minute", "1 minute"), ("a day", "1 day") })
            text = Regex.Replace(text, $@"\bin {said}\b", $"in {meant}", Any);
        string[] numbers = ["one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "fifteen", "twenty", "thirty"];
        int[] values = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 15, 20, 30];
        for (var i = 0; i < numbers.Length; i++) text = Regex.Replace(text, $@"\bin {numbers[i]}\b", $"in {values[i]}", Any);
        return text;
    }

    static Capture Reminder(string raw, DateTimeOffset now)
    {
        var body = Tidy(raw);
        var m = Regex.Match(body, @"\bin\s+(\d+)\s*(seconds?|secs?|minutes?|mins?|hours?|hrs?|days?|s|m|h|d)\b", Any);
        if (m.Success && double.TryParse(m.Groups[1].Value, CultureInfo.InvariantCulture, out var count) && count > 0 && count < 1e7)
        {
            var unit = char.ToLowerInvariant(m.Groups[2].Value[0]) switch { 's' => 1, 'm' => 60, 'h' => 3600, _ => 86400 };
            return Finish(body, m.Index, m.Length, now.AddSeconds(count * unit));
        }
        if (SpokenDate.Find(body, now) is var (start, length, date) && date > now) return Finish(body, start, length, date);
        return new(CaptureKind.ReminderNeedsTime, body);
    }

    static Capture Finish(string body, int start, int length, DateTimeOffset at)
    {
        var rest = string.Join(' ', body.Remove(start, length).Words());
        rest = Strip(rest, @"^(to|that)\b") ?? rest;
        return new(CaptureKind.Reminder, rest.Length == 0 ? "Reminder" : rest, at);
    }
}

/// Stands in for Apple's NSDataDetector, for English only: a day, a clock time, or both.
/// The Mac also understands month dates and other languages; see the gaps note in the tracker.
static class SpokenDate
{
    const string Day = @"(?<day>today|tonight|tomorrow|(?:next\s+|on\s+)?(?:monday|tuesday|wednesday|thursday|friday|saturday|sunday))";
    const string Part = @"(?<part>morning|afternoon|evening|night)";
    // A bare number is only a time after "at"; "buy 2 mangoes" is not one.
    const string Clock = @"(?:(?:at\s+)?(?<h>\d{1,2})(?::(?<m>\d{2}))?\s*(?<ap>[ap]\.?m\.?)(?![a-z])|(?:at\s+)?(?<h>\d{1,2}):(?<m>\d{2})|at\s+(?<h>\d{1,2})|(?:at\s+)?(?<named>noon|midday|midnight))";

    static readonly Regex Pattern = new(
        $@"(?<![\w@])(?:{Day}(?:\s+{Part})?(?:\s+{Clock})?|{Clock}(?:\s+{Day}(?:\s+{Part})?)?)(?![\w:])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static (int Start, int Length, DateTimeOffset At)? Find(string text, DateTimeOffset now)
    {
        var m = Pattern.Match(text);
        if (!m.Success) return null;
        var day = m.Groups["day"].Value.ToLowerInvariant();
        var part = m.Groups["part"].Value.ToLowerInvariant();
        var named = m.Groups["named"].Value.ToLowerInvariant();
        var local = now.ToLocalTime().DateTime;
        var date = local.Date;

        int? hour = null;
        var minute = 0;
        if (named.Length > 0) hour = named == "midnight" ? 0 : 12;
        else if (m.Groups["h"].Success)
        {
            var h = int.Parse(m.Groups["h"].Value, CultureInfo.InvariantCulture);
            if (m.Groups["m"].Success) minute = int.Parse(m.Groups["m"].Value, CultureInfo.InvariantCulture);
            var ap = m.Groups["ap"].Value.ToLowerInvariant();
            if (minute > 59 || h > 23 || (ap.Length > 0 && h is < 1 or > 12)) return null;
            if (ap.StartsWith('p') && h < 12) h += 12;
            else if (ap.StartsWith('a') && h == 12) h = 0;
            else if (ap.Length == 0 && h < 12 && (part is "afternoon" or "evening" or "night" || day == "tonight" || h is >= 1 and <= 6)) h += 12;
            hour = h;
        }

        if (day == "tomorrow") date = date.AddDays(1);
        else if (day.EndsWith("day", StringComparison.Ordinal) && day != "today")
        {
            var wanted = Enum.Parse<DayOfWeek>(day.Split(' ')[^1], ignoreCase: true);
            var ahead = ((int)wanted - (int)local.DayOfWeek + 7) % 7;
            date = date.AddDays(ahead == 0 ? 7 : ahead);
        }

        hour ??= part switch { "morning" => 9, "afternoon" => 15, "evening" => 18, "night" => 21, _ => day == "tonight" ? 21 : 12 };
        var when = date.AddHours(hour.Value).AddMinutes(minute);
        // A time that has passed today means the next one.
        if (when <= local && day.Length == 0) when = when.AddDays(1);
        // A clock time skipped by daylight saving moves on an hour.
        if (TimeZoneInfo.Local.IsInvalidTime(when)) when = when.AddHours(1);
        return (m.Index, m.Length, new DateTimeOffset(when, TimeZoneInfo.Local.GetUtcOffset(when)));
    }
}

/// Task dates live in the note's own text as a stamp such as "@2026-12-06 17:00".
public static class Due
{
    const string Format = "yyyy-MM-dd HH:mm";

    public static string Stamp(DateTimeOffset date) => "@" + date.ToLocalTime().ToString(Format, CultureInfo.InvariantCulture);

    public static (string Text, DateTimeOffset? At) Split(string task)
    {
        var m = Regex.Match(task, @"\s*@(\d{4}-\d{2}-\d{2} \d{2}:\d{2})");
        if (!m.Success) return (task, null);
        DateTimeOffset? at = DateTime.TryParseExact(m.Groups[1].Value, Format, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? new DateTimeOffset(d, TimeZoneInfo.Local.GetUtcOffset(d)) : null;
        return (task.Remove(m.Index, m.Length).TrimBlanks(), at);
    }

    /// Turns "@5pm" or "@in 10 min" at the end of a checkbox line into a stamp. Null when there is nothing to change.
    public static string? Normalize(string line, DateTimeOffset? now = null)
    {
        if (Lists.Marker(line) is not { Mark: Lists.Open or Lists.Done }) return null;
        var at = line.LastIndexOf(" @", StringComparison.Ordinal);
        if (at < 0) return null;
        var phrase = line[(at + 2)..].TrimBlanks();
        if (phrase.Length == 0 || Regex.IsMatch(phrase, @"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}")) return null;
        // The whole phrase has to read as a time, so "@sam" stays as it is.
        var probe = CaptureParser.Parse("remind me qzx " + phrase, now);
        if (probe.Kind != CaptureKind.Reminder || probe.Text.ToLowerInvariant().Trim('.', ',', '!', '?', ';', ':') != "qzx") return null;
        return line[..at] + " " + Stamp(probe.At!.Value);
    }

    /// Sets or removes the date of the task whose box is at the location.
    public static Edit? Set(DateTimeOffset? date, string text, int location)
    {
        if (location < 0 || location >= text.Length) return null;
        var start = location == 0 ? 0 : text.LastIndexOf('\n', location - 1) + 1;
        var end = text.IndexOf('\n', location);
        if (end < 0) end = text.Length;
        var line = text[start..end];
        var plain = Split(line);
        var body = plain.At is null ? line : line.Indent() + plain.Text;
        return new Edit(start, end - start, date is { } d ? body + " " + Stamp(d) : body);
    }

    /// The same identifier for the same task on every launch, matching the Mac's.
    public static Guid Identifier(Guid note, string text, DateTimeOffset due)
    {
        ulong a = 0xcbf29ce484222325, b = 0x84222325cbf29ce4;
        var seconds = (due - DateTimeOffset.UnixEpoch).Ticks / TimeSpan.TicksPerSecond;
        foreach (var value in Encoding.UTF8.GetBytes($"{note.ToString("D").ToUpperInvariant()}|{text}|{seconds}"))
        {
            a = unchecked((a ^ value) * 0x100000001b3);
            b = unchecked((b + value) * 0x100000001b3) ^ (a >> 7);
        }
        Span<byte> bytes = stackalloc byte[16];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(bytes, a);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(bytes[8..], b);
        return new Guid(bytes, bigEndian: true);
    }
}

/// A checkbox found in a note, with the indented lines under it as its description.
public sealed record NoteTask(Guid NoteId, string NoteTitle, string Text, string Detail, bool Done, DateTimeOffset? At, int Location);

public static class Tasks
{
    public static List<NoteTask> Find(Item note)
    {
        var found = new List<NoteTask>();
        if (note.Kind != Kind.Note) return found;
        var lines = note.Text.Split('\n');
        var offset = 0;
        for (var i = 0; i < lines.Length; offset += lines[i].Length + 1, i++)
        {
            var line = lines[i];
            if (Lists.Marker(line) is not { Mark: Lists.Open or Lists.Done } box) continue;
            var (text, due) = Due.Split(line[(box.Indent.Length + box.Mark.Length)..].TrimBlanks());
            if (text.Length == 0) continue;
            var detail = lines.Skip(i + 1).TakeWhile(l => Lists.IsDescription(l, box.Indent)).Select(l => l.TrimBlanks()).Where(l => l.Length > 0);
            found.Add(new(note.Id, i == 0 ? "" : note.Title, text, string.Join(' ', detail), box.Mark == Lists.Done, due, offset + box.Indent.Length));
        }
        return found;
    }

    /// Every task still to do: dated ones first, soonest at the top, then the rest.
    public static List<NoteTask> Open(IEnumerable<Item> items) =>
        items.SelectMany(Find).Where(t => !t.Done).OrderBy(t => t.At ?? DateTimeOffset.MaxValue).ToList();
}
