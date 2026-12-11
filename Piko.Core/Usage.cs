using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Piko.Core;

public sealed record TokenUse(DateTimeOffset At, string Model, long Tokens);
public sealed record AgentLimit(string Agent, string Window, double Used, DateTimeOffset? Resets);
public sealed record LiveSession(string Agent, string Project, DateTimeOffset Touched);
public sealed record Usage(List<TokenUse> Tokens, List<AgentLimit> Limits, List<LiveSession> Live);

/// What coding agents have used, read from their own logs on this PC. Port of AgentData.
/// Claude Code's own limits only reach the Mac through its status line; that part is not ported.
public static class AgentUsage
{
    static IEnumerable<FileInfo> Recent(string root, DateTimeOffset since) =>
        !Directory.Exists(root) ? [] : new DirectoryInfo(root)
            .EnumerateFiles("*.jsonl", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
            .Where(f => f.LastWriteTimeUtc >= since.UtcDateTime);

    static IEnumerable<string> Lines(FileInfo file)
    {
        using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        // The last few megabytes cover a day of work.
        stream.Seek(Math.Max(0, stream.Length - 6_000_000), SeekOrigin.Begin);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        while (reader.ReadLine() is { } line) yield return line;
    }

    static JsonElement? Parse(string line)
    {
        try { using var d = JsonDocument.Parse(line); return d.RootElement.ValueKind == JsonValueKind.Object ? d.RootElement.Clone() : null; }
        catch (JsonException) { return null; }
    }

    static JsonElement? Get(JsonElement? e, string name) =>
        e is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var v) ? v : null;
    static string Text(JsonElement? e, string name) => Get(e, name) is { ValueKind: JsonValueKind.String } v ? v.GetString()! : "";
    static double? Number(JsonElement? e, string name) => Get(e, name) is { ValueKind: JsonValueKind.Number } v ? v.GetDouble() : null;
    static DateTimeOffset? Time(JsonElement? e) =>
        DateTimeOffset.TryParse(Text(e, "timestamp"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null;

    /// `claude` is ~/.claude/projects and `codex` is ~/.codex/sessions.
    public static Usage Scan(string claude, string codex, DateTimeOffset now)
    {
        var day = now.AddDays(-1);
        var replies = new Dictionary<string, TokenUse>();
        var other = new List<TokenUse>();
        var limits = new List<AgentLimit>();
        var newest = DateTimeOffset.MinValue;
        var live = new Dictionary<string, LiveSession>();

        void Seen(string agent, FileInfo file, string cwd)
        {
            var at = new DateTimeOffset(file.LastWriteTimeUtc);
            if (cwd.Length == 0 || now - at > TimeSpan.FromMinutes(10)) return;
            var project = cwd.TrimEnd('/', '\\').Split('/', '\\')[^1];
            if (!live.TryGetValue(agent + project, out var had) || had.Touched < at) live[agent + project] = new(agent, project, at);
        }

        try
        {
            foreach (var file in Recent(claude, day))
            {
                var cwd = "";
                foreach (var line in Lines(file))
                {
                    if (!line.Contains("\"usage\"") || Parse(line) is not { } j) continue;
                    if (Text(j, "cwd") is { Length: > 0 } here) cwd = here;
                    var message = Get(j, "message");
                    var usage = Get(message, "usage");
                    if (usage is null || Text(message, "id") is not { Length: > 0 } id || Time(j) is not { } at || at < day) continue;
                    // Cache reads are left out, or they would swamp everything else.
                    var n = (long)((Number(usage, "input_tokens") ?? 0) + (Number(usage, "cache_creation_input_tokens") ?? 0) + (Number(usage, "output_tokens") ?? 0));
                    if (n > 0) replies[id] = new(at, Text(message, "model") is { Length: > 0 } m ? m : "claude", n);
                }
                Seen("Claude", file, cwd);
            }
            foreach (var file in Recent(codex, now.AddDays(-8)))
            {
                string model = "codex", last = "", cwd = "";
                foreach (var line in Lines(file))
                {
                    if (!line.Contains("\"payload\"") || Parse(line) is not { } j) continue;
                    var p = Get(j, "payload");
                    if (Text(p, "cwd") is { Length: > 0 } here) cwd = here;
                    if (Text(j, "type") == "turn_context" && Text(p, "model") is { Length: > 0 } m) model = m;
                    if (Text(p, "type") != "token_count" || Time(j) is not { } at) continue;
                    var u = Get(Get(p, "info"), "last_token_usage");
                    if (u is not null)
                    {
                        var n = (long)((Number(u, "input_tokens") ?? 0) - (Number(u, "cached_input_tokens") ?? 0) + (Number(u, "output_tokens") ?? 0));
                        // The same count is often written twice in a row.
                        var key = $"{Number(u, "total_tokens")}/{n}";
                        if (n > 0 && at >= day && key != last) { other.Add(new(at, model, n)); last = key; }
                    }
                    if (at > newest && Get(p, "rate_limits") is { } rates)
                    {
                        var found = new[] { "primary", "secondary" }.Select(k => Limit("Codex", Get(rates, k), at, now)).OfType<AgentLimit>().ToList();
                        if (found.Count > 0) { limits = found; newest = at; }
                    }
                }
                Seen("Codex", file, cwd);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return new([.. replies.Values, .. other], limits, live.Values.OrderByDescending(l => l.Touched).ToList());
    }

    /// What Claude Code's status line last reported.
    public static List<AgentLimit> Claude(string file, DateTimeOffset now)
    {
        try
        {
            if (!File.Exists(file) || Parse(File.ReadAllText(file)) is not { } j) return [];
            var rates = Get(j, "rate_limits");
            var seen = new DateTimeOffset(File.GetLastWriteTimeUtc(file));
            return new[] { ("five_hour", "Session · 5h"), ("seven_day", "Weekly") }
                .Select(k => Limit("Claude", Get(rates, k.Item1), seen, now) is { } l ? l with { Window = k.Item2 } : null).OfType<AgentLimit>().ToList();
        }
        catch (IOException) { return []; }
    }

    static AgentLimit? Limit(string agent, JsonElement? d, DateTimeOffset seen, DateTimeOffset now)
    {
        if ((Number(d, "used_percent") ?? Number(d, "used_percentage")) is not { } used) return null;
        var minutes = (int)(Number(d, "window_minutes") ?? 0);
        var window = minutes == 0 ? "Limit" : minutes >= 10000 ? "Weekly" : minutes >= 60 ? $"Session · {minutes / 60}h" : $"{minutes}m";
        DateTimeOffset? resets = Number(d, "resets_at") is { } at ? DateTimeOffset.FromUnixTimeSeconds((long)at)
            : Number(d, "resets_in_seconds") is { } left ? seen.AddSeconds(left) : null;
        return resets < now ? new(agent, window, 0, null) : new(agent, window, Math.Clamp(used, 0, 100), resets);
    }

    /// "4h 59m" when it is soon, "Tue 16:52" when it is further off.
    public static string ResetText(DateTimeOffset at, DateTimeOffset now)
    {
        var s = (at - now).TotalSeconds;
        if (s <= 0) return "now";
        if (s >= 86400) return at.LocalDateTime.ToString("ddd HH:mm", CultureInfo.CurrentCulture);
        return s >= 3600 ? $"{(int)s / 3600}h {(int)s % 3600 / 60}m" : $"{Math.Max(1, (int)s / 60)}m";
    }

    /// Tokens per hour for the last day, oldest first, split by model.
    public static List<Dictionary<string, long>> Buckets(IEnumerable<TokenUse> use, DateTimeOffset now)
    {
        var hours = Enumerable.Range(0, 24).Select(_ => new Dictionary<string, long>()).ToList();
        foreach (var u in use)
        {
            var back = (int)(now - u.At).TotalHours;
            if (back is >= 0 and < 24) hours[23 - back][u.Model] = hours[23 - back].GetValueOrDefault(u.Model) + u.Tokens;
        }
        return hours;
    }
}
