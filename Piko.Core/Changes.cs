using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Piko.Core;

public sealed record Hunk(string Removed, string Added);

public sealed record AgentChange(string Path, string Project, DateTimeOffset At, int Added, int Removed, List<Hunk> Hunks);

/// What coding agents changed lately, read from Claude Code's own session logs. Port of AgentChanges.swift,
/// without its second pass over the project folders with git.
public static class AgentChanges
{
    static string Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";

    public static int Lines(string s) => s.Length == 0 ? 0 : s.Split('\n').Length - (s.EndsWith('\n') ? 1 : 0);

    /// One session's log lines to changes by file, newest first. Edits that failed are left out.
    public static List<AgentChange> Parse(string log)
    {
        var calls = new List<(string Id, string Path, string Project, DateTimeOffset At, List<Hunk> Hunks)>();
        var failed = new HashSet<string>();
        foreach (var line in log.Split('\n'))
        {
            if (!line.Contains("\"tool_use\"") && !line.Contains("\"is_error\":true")) continue;
            JsonDocument document;
            try { document = JsonDocument.Parse(line); }
            catch (JsonException) { continue; }
            using (document)
            {
                var j = document.RootElement;
                if (j.ValueKind != JsonValueKind.Object || !j.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object
                    || !message.TryGetProperty("content", out var parts) || parts.ValueKind != JsonValueKind.Array) continue;
                var project = Text(j, "cwd").TrimEnd('/', '\\').Split('/', '\\')[^1];
                DateTimeOffset.TryParse(Text(j, "timestamp"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at);
                foreach (var part in parts.EnumerateArray())
                {
                    var type = Text(part, "type");
                    if (type == "tool_result" && part.TryGetProperty("is_error", out var error) && error.ValueKind == JsonValueKind.True) failed.Add(Text(part, "tool_use_id"));
                    var tool = Text(part, "name");
                    if (type != "tool_use" || tool is not ("Edit" or "Write" or "MultiEdit")
                        || !part.TryGetProperty("input", out var input) || Text(input, "file_path") is not { Length: > 0 } path) continue;
                    Hunk One(JsonElement e) => new(Text(e, "old_string"), Text(e, "new_string"));
                    List<Hunk> hunks = tool == "Write" ? [new("", Text(input, "content"))]
                        : tool == "Edit" ? [One(input)]
                        : input.TryGetProperty("edits", out var edits) && edits.ValueKind == JsonValueKind.Array ? edits.EnumerateArray().Select(One).ToList() : [];
                    calls.Add((Text(part, "id"), path, project, at, hunks));
                }
            }
        }
        var found = new Dictionary<string, AgentChange>();
        static string Cut(string s) => s.Length > 1500 ? s[..1500] : s;
        foreach (var call in calls.Where(c => !failed.Contains(c.Id)))
        {
            var change = found.GetValueOrDefault(call.Path) ?? new AgentChange(call.Path, call.Project, call.At, 0, 0, []);
            found[call.Path] = change with
            {
                At = call.At > change.At ? call.At : change.At,
                Added = change.Added + call.Hunks.Sum(h => Lines(h.Added)),
                Removed = change.Removed + call.Hunks.Sum(h => Lines(h.Removed)),
                Hunks = change.Hunks.Concat(call.Hunks.Select(h => new Hunk(Cut(h.Removed), Cut(h.Added)))).TakeLast(4).ToList(),
            };
        }
        return found.Values.OrderByDescending(c => c.At).ToList();
    }

    /// The last day's work in the six newest sessions; only the tail of each log is read.
    public static List<AgentChange> Scan(string projects, DateTimeOffset now)
    {
        var changes = new Dictionary<string, AgentChange>();
        try
        {
            if (!Directory.Exists(projects)) return [];
            var logs = new DirectoryInfo(projects).EnumerateFiles("*.jsonl", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
                .Where(f => f.LastWriteTimeUtc > now.UtcDateTime.AddDays(-1)).OrderByDescending(f => f.LastWriteTimeUtc).Take(6);
            foreach (var log in logs)
            {
                using var file = new FileStream(log.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                file.Seek(Math.Max(0, file.Length - 3_000_000), SeekOrigin.Begin);
                using var reader = new StreamReader(file, Encoding.UTF8);
                foreach (var c in Parse(reader.ReadToEnd()))
                    if (now - c.At < TimeSpan.FromDays(1) && (!changes.TryGetValue(c.Path, out var had) || had.At < c.At)) changes[c.Path] = c;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return changes.Values.OrderByDescending(c => c.At).Take(30).ToList();
    }
}
