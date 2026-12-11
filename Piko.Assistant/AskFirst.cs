using System.Text.Json.Nodes;

namespace Piko.Assistant;

/// Wisp reads web pages and mail, and text in them can try to give it orders. So before it opens a link,
/// runs a Shortcut, types or presses keys, the person sees exactly what, and clicks to allow it.
/// Port of AskFirst.swift; keep the two in step.
public static class AskFirst
{
    static string Value(JsonObject input, string key) =>
        input[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : "";

    static string Plain(string s)
    {
        var t = s.ToLowerInvariant().Replace("command", "cmd").Replace("control", "ctrl").Replace("option", "opt");
        var clean = new string(t.Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray());
        return " " + string.Join(' ', clean.Split(' ', StringSplitOptions.RemoveEmptyEntries)) + " ";
    }

    /// True when the person's own words name exactly the thing about to be done.
    public static bool Asked(string tool, JsonObject input, string said)
    {
        var words = Plain(said);
        bool Has(string phrase) { var p = Plain(phrase); return p.Length > 3 && words.Contains(p); }
        bool Verb(params string[] any) => any.Any(v => words.Contains($" {v} "));

        bool Site(string address)
        {
            var a = address.ToLowerInvariant();
            if (!a.Contains("://")) a = "https://" + a;
            if (!Uri.TryCreate(a, UriKind.Absolute, out var u) || u.Host.Length == 0) return false;
            var full = a.Split("://")[^1];
            // The exact address, as typed.
            foreach (var word in said.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            {
                var w = word.Trim('.', ',', '!', '?', '"', '\'').Replace("https://", "").Replace("http://", "");
                if (w == full || w + "/" == full) return true;
            }
            // Or just the site's name, and then only its front page: nothing can be smuggled out in the address.
            var authority = full.Split('/', '?', '#', '\\')[0];
            if (u.AbsolutePath is not ("" or "/") || u.Query.Length > 0 || u.Fragment.Length > 0 || authority.Contains('@') || authority.Contains(':')) return false;
            var parts = u.Host.Split('.').ToList();
            if (parts.Count > 0 && parts[0] == "www") parts.RemoveAt(0);
            return parts.Count == 2 && words.Contains($" {parts[0]} ");
        }

        return tool switch
        {
            "open_url" => Site(Value(input, "url")),
            // A search sends its words out, so they must be the person's own.
            "notch_browser" => Value(input, "action") switch
            {
                "open" => Site(Value(input, "query")) || Has(Value(input, "query")),
                "search" => Has(Value(input, "query")),
                _ => false,
            },
            "screen" => Value(input, "action") == "type" && Verb("type", "write", "enter", "say", "reply", "text") && Has(Value(input, "value")),
            "run_shortcut" => Has(Value(input, "name")),
            "mac_control" => Value(input, "action") switch
            {
                "type_text" => Verb("type", "write", "enter", "paste", "say", "saying", "send", "message", "reply", "search", "text") && Has(Value(input, "value")),
                "press_keys" => Verb("press", "hit") && words.Contains(Plain(Value(input, "value"))),
                _ => false,
            },
            // Only when their own words say to, and contain the thing itself.
            "remember" => Verb("remember") && Has(Value(input, "text")),
            "forget" => Verb("forget") && Has(Value(input, "text")),
            _ => false,
        };
    }

    /// What to ask, or null for things that need no permission.
    public static (string Title, string Detail)? Question(string tool, JsonObject input)
    {
        string V(string key) => Value(input, key);
        string Into() => V("app").Length == 0 ? "" : $"\n\nIn: {V("app")}";
        return tool switch
        {
            "open_url" when V("url").Length > 0 => ("Open this web page?", Shown(V("url"))),
            "notch_browser" when V("action") == "open" && V("query").Length > 0 => ("Open this web page?", Shown(V("query"))),
            "notch_browser" when V("action") == "search" && V("query").Length > 0 => ("Search the web for this?", Shown(V("query"))),
            "notch_browser" when V("action") == "click" => ("Click this on the web page?", Shown(V("query"))),
            "notch_browser" when V("action") == "type" => ("Type this on the web page?", $"{Shown(V("query"))}\n\nInto: {V("into")}"),
            "screen" when V("action") == "click" => ("Click this in your window?", Shown(V("name"))),
            "screen" when V("action") == "type" => ("Type this into your window?", Shown(V("value"))),
            "calendar" when V("action") == "add" => ("Add this to your calendar?", $"{Shown(V("title"))}\n{V("start")} to {V("end")}"),
            "gmail" when V("action") == "draft" => ("Save this draft in Gmail?", $"To: {Shown(V("to"))}\n{Shown(V("subject"))}\n\n{Shown(V("body"))}"),
            "whatsapp_message" => ("Open WhatsApp with this message?", $"{V("to")}\n\n{Shown(V("message"))}"),
            "github" when V("action") == "create_issue" => ("Create this GitHub issue?", $"{V("repo")}: {Shown(V("title"))}\n\n{Shown(V("body"))}"),
            "linear" when V("action") == "create_issue" => ("Create this Linear issue?", $"{Shown(V("title"))}\n\n{Shown(V("description"))}"),
            "notion" when V("action") is "create" or "append" => ("Change this Notion page?", $"{V("page")} {V("title")}\n\n{Shown(V("content"))}"),
            "slack" when V("action") == "send" => ($"Send on Slack to {V("to")}?", Shown(V("message"))),
            "todoist" when V("action") is "add" or "complete" => (V("action") == "add" ? "Add this to Todoist?" : "Complete this Todoist task?", Shown(V("content"))),
            "remember" when V("text").Length > 0 => ("Remember this?", Shown(V("text"))),
            "forget" when V("text").Length > 0 => ("Forget memories about this?", Shown(V("text"))),
            "routine" when V("action") == "add" => ("Do this on a schedule?", $"{Shown(V("name"))} at {V("time")} {V("days")}\n\n{Shown(V("prompt"))}"),
            "routine" when V("action") == "remove" => ("Remove this routine?", Shown(V("name"))),
            "run_shortcut" when V("name").Length > 0 => ("Run this Shortcut?", Shown(V("name"))),
            "mac_control" when V("action") == "type_text" => ("Type this text?", Shown(V("value")) + Into()),
            "mac_control" when V("action") == "press_keys" => ("Press these keys?", Shown(V("value")) + Into()),
            _ => null,
        };
    }

    /// Long text keeps both ends and says how much is hidden.
    public static string Shown(string s) =>
        s.Length <= 700 ? s : $"{s[..400]}\n\n… {s.Length - 600} more characters …\n\n{s[^200..]}";
}
