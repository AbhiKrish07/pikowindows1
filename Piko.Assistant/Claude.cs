using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Piko.Assistant;

/// A permission question from Claude Code, waiting for the person.
public sealed record Approval(string Id, string Project, string Tool, string Detail, string Removed, string Added, string RememberKey);

/// The line to Claude Code, ported from the Mac's ClaudeBridge. Claude runs Piko as a hook; that
/// short-lived process leaves the question in a folder and waits for the running app's answer.
/// Whenever anything is wrong it says nothing, so Claude Code asks as it normally would.
public static class ClaudeBridge
{
    public const string Flag = "--claude-hook";

    static bool Alive(string folder)
    {
        var file = Path.Combine(folder, "alive");
        return File.Exists(file) && (DateTime.UtcNow - File.GetLastWriteTimeUtc(file)).TotalSeconds < 6;
    }

    internal static void Put(string file, byte[] bytes)
    {
        var temp = file + ".part";
        File.WriteAllBytes(temp, bytes);
        File.Move(temp, file, true);
    }

    public static string Hook(string kind, byte[] input, string folder, TimeSpan? wait = null)
    {
        try
        {
            if (kind == "statusline")
            {
                // The only place Claude Code tells anyone its limits.
                Directory.CreateDirectory(folder);
                Put(Path.Combine(folder, "claude-limits.json"), input);
                return "Piko is watching";
            }
            if (!Alive(folder)) return "";
            if (kind is "stop" or "waiting")
            {
                Put(Path.Combine(folder, $"event-{kind}-{Guid.NewGuid():N}.json"), input);
                return "";
            }
            if (kind != "permission") return "";
            var id = Guid.NewGuid().ToString("N");
            var ask = Path.Combine(folder, $"ask-{id}.json");
            var reply = Path.Combine(folder, $"reply-{id}");
            Put(ask, input);
            try
            {
                var end = DateTime.UtcNow + (wait ?? TimeSpan.FromSeconds(90));
                while (DateTime.UtcNow < end && Alive(folder))
                {
                    if (File.Exists(reply))
                    {
                        var text = File.ReadAllText(reply);
                        return text is "allow" or "deny" ? Decision(text) : "";
                    }
                    Thread.Sleep(250);
                }
                return "";
            }
            finally
            {
                File.Delete(ask);
                File.Delete(reply);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
    }

    public static string Decision(string behavior)
    {
        var decision = new JsonObject { ["behavior"] = behavior };
        if (behavior == "deny") decision["message"] = "Denied from Piko's notch.";
        return new JsonObject { ["hookSpecificOutput"] = new JsonObject { ["hookEventName"] = "PermissionRequest", ["decision"] = decision } }.ToJsonString();
    }

    public static Approval? Read(string id, byte[] data)
    {
        try
        {
            if (JsonNode.Parse(data) is not JsonObject j || Text(j, "tool_name") is not { } tool) return null;
            var input = j["tool_input"] as JsonObject ?? [];
            var all = input.ToJsonString();
            var cwd = Text(j, "cwd") ?? "";
            var detail = Text(input, "command") ?? Text(input, "file_path") ?? Text(input, "url") ?? all;
            if (input["dangerouslyDisableSandbox"] is JsonValue v && v.TryGetValue(out bool outside) && outside)
                detail = "[runs outside the sandbox] " + detail;
            var project = cwd.TrimEnd('/', '\\');
            project = project[(project.LastIndexOfAny(['/', '\\']) + 1)..];
            return new(id, project, tool, detail, Text(input, "old_string") ?? "", Text(input, "new_string") ?? Text(input, "content") ?? "",
                // "Always" covers exactly this request: same folder, same tool, same input.
                string.Join("|", cwd, tool, all));
        }
        catch (JsonException) { return null; }
    }

    static string? Text(JsonObject o, string name) => o[name] is JsonValue v && v.TryGetValue(out string? s) ? s : null;

    /// Claude Code's settings with Piko's hooks added or taken out; everything else is kept.
    public static JsonObject Edited(JsonObject settings, string binary, bool connect)
    {
        var s = (JsonObject)settings.DeepClone();
        var hooks = s["hooks"] as JsonObject;
        if (hooks is null) s["hooks"] = hooks = [];
        // Forward slashes work in every shell Claude Code may use on Windows.
        var program = binary.Replace('\\', '/');
        foreach (var (name, kind, timeout) in new[] { ("PermissionRequest", "permission", 100), ("Stop", "stop", 10), ("Notification", "waiting", 10) })
        {
            var list = new JsonArray();
            foreach (var entry in hooks[name] as JsonArray ?? [])
                if (entry?.ToJsonString().Contains(Flag) != true) list.Add(entry?.DeepClone());
            if (connect)
                list.Add(new JsonObject
                {
                    ["hooks"] = new JsonArray(new JsonObject { ["type"] = "command", ["command"] = $"\"{program}\" {Flag} {kind}", ["timeout"] = timeout }),
                });
            if (list.Count > 0) hooks[name] = list;
            else hooks.Remove(name);
        }
        if (hooks.Count == 0) s.Remove("hooks");
        // A status line the person set up themselves is left alone.
        if (connect && s["statusLine"] is null) s["statusLine"] = new JsonObject { ["type"] = "command", ["command"] = $"\"{program}\" {Flag} statusline" };
        else if (!connect && s["statusLine"]?.ToJsonString().Contains(Flag) == true) s.Remove("statusLine");
        return s;
    }

    public static bool Connected(string settings)
    {
        try { return File.Exists(settings) && File.ReadAllText(settings).Contains(Flag); }
        catch (IOException) { return false; }
    }

    /// Only ever called from the person's own click. Returns what went wrong, or null.
    public static string? SetConnected(bool connect, string file, string binary)
    {
        try
        {
            JsonObject current = [];
            if (File.Exists(file))
            {
                var bytes = File.ReadAllBytes(file);
                try
                {
                    var text = new UTF8Encoding(false).GetString(bytes).TrimStart('﻿');
                    if (JsonNode.Parse(text) is not JsonObject read) throw new JsonException();
                    current = read;
                }
                catch (Exception e) when (e is JsonException or ArgumentException) { return "Claude Code's settings file isn't valid JSON, so I left it alone."; }
                File.WriteAllBytes(file + ".piko-backup", bytes);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var options = new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
            Put(file, Encoding.UTF8.GetBytes(Edited(current, binary, connect).ToJsonString(options)));
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return "Couldn't save: " + e.Message; }
    }
}

/// The app's end of the folder.
public sealed class AgentInbox
{
    readonly string folder;
    readonly HashSet<string> always = []; // lasts until Piko quits
    public List<Approval> Asks { get; } = [];

    public AgentInbox(string folder)
    {
        this.folder = folder;
        Directory.CreateDirectory(folder);
    }

    public void Heartbeat() => File.WriteAllBytes(Path.Combine(folder, "alive"), []);

    /// Picks up questions and news left by the hooks. Returns the news, such as ("stop", "my-project").
    public List<(string Kind, string Project)> Poll()
    {
        var names = Directory.GetFiles(folder).Select(Path.GetFileName).OfType<string>().ToList();
        HashSet<string> open = [];
        List<(string, string)> news = [];
        foreach (var name in names)
        {
            var path = Path.Combine(folder, name);
            try
            {
                if (name.StartsWith("ask-") && name.EndsWith(".json"))
                {
                    var id = name[4..^5];
                    open.Add(id);
                    if (Asks.Count >= 20 || Asks.Any(a => a.Id == id) || names.Contains($"reply-{id}") || new FileInfo(path).Length >= 400_000) continue;
                    if (ClaudeBridge.Read(id, File.ReadAllBytes(path)) is not { } ask) continue;
                    if (always.Contains(ask.RememberKey)) Answer(ask, "allow");
                    else Asks.Add(ask);
                }
                else if (name.StartsWith("event-") && name.EndsWith(".json"))
                {
                    var cwd = "";
                    try { cwd = JsonNode.Parse(File.ReadAllBytes(path))?["cwd"]?.GetValue<string>() ?? ""; }
                    catch (Exception e) when (e is JsonException or InvalidOperationException) { }
                    File.Delete(path);
                    news.Add((name.StartsWith("event-stop") ? "stop" : "waiting", Path.GetFileName(cwd.TrimEnd('/', '\\'))));
                }
            }
            catch (IOException) { } // the hook removed it meanwhile
        }
        Asks.RemoveAll(a => !open.Contains(a.Id));
        return news;
    }

    public void Answer(Approval ask, string reply, bool remember = false)
    {
        if (remember) always.Add(ask.RememberKey);
        ClaudeBridge.Put(Path.Combine(folder, $"reply-{ask.Id}"), Encoding.UTF8.GetBytes(reply));
        Asks.RemoveAll(a => a.Id == ask.Id);
    }
}
