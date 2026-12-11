using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Piko.Assistant;

/// GitHub, Linear, Notion, Slack, Todoist and WhatsApp as tools. Port of Integrations.swift.
/// A tool is offered only when its token has been saved. Anything sent in your name is
/// shown to you first (see AskFirst). Google needs a sign-in set-up and is not ported.
public sealed class Connectors(HttpClient http, Func<string, string?> secret, Action<string> open)
{
    public static readonly string[] Names = ["github", "linear", "notion", "slack", "todoist"];

    static string V(JsonObject input, string key) => input[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : "";
    static string S(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
    static JsonArray A(JsonNode? node) => node as JsonArray ?? [];

    public IEnumerable<Tool> Tools()
    {
        bool Has(string name) => !string.IsNullOrEmpty(secret(name));
        yield return new("whatsapp_message", "Open WhatsApp with a message ready for a phone number with country code. The user presses send.",
            Tool.Strings(["to", "message"], "to", "message"), (input, _) =>
            {
                var phone = new string(V(input, "to").Where(char.IsAsciiDigit).ToArray());
                if (phone.Length < 7) return Task.FromResult(new ToolResult("I need the phone number with its country code.", true));
                open($"https://wa.me/{phone}?text={Uri.EscapeDataString(V(input, "message"))}");
                return Task.FromResult(new ToolResult("Opened WhatsApp with the message ready. The user presses send."));
            });
        if (Has("github")) yield return new("github", "The user's GitHub. action: mine, notifications, repo_issues (repo = owner/name), create_issue (repo, title, body).",
            Tool.Strings(["action"], "action", "repo", "title", "body"), GitHub);
        if (Has("linear")) yield return new("linear", "The user's Linear. action: mine, search (query), create_issue (title, description).",
            Tool.Strings(["action"], "action", "query", "title", "description"), Linear);
        if (Has("notion")) yield return new("notion", "The user's Notion. action: search (query), read (page title), create (page = parent page title, title, content), append (page, content).",
            Tool.Strings(["action"], "action", "query", "page", "title", "content"), Notion);
        if (Has("slack")) yield return new("slack", "The user's Slack. action: read (to = #channel or channel id), search (query), send (to, message).",
            Tool.Strings(["action"], "action", "to", "query", "message"), Slack);
        if (Has("todoist")) yield return new("todoist", "The user's Todoist. action: list (today and overdue), add (content, due), complete (content).",
            Tool.Strings(["action"], "action", "content", "due"), Todoist);
    }

    async Task<JsonNode?> Call(string name, HttpMethod method, string url, JsonNode? body, CancellationToken stop, bool bearer = true, HttpContent? form = null)
    {
        using var request = new HttpRequestMessage(method, url);
        var token = secret(name)!;
        if (bearer) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        else request.Headers.TryAddWithoutValidation("Authorization", token);
        request.Headers.UserAgent.ParseAdd("Piko");
        if (name == "notion") request.Headers.Add("Notion-Version", "2022-06-28");
        if (body is not null) request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        if (form is not null) request.Content = form;
        using var response = await http.SendAsync(request, stop);
        var text = await response.Content.ReadAsStringAsync(stop);
        if (!response.IsSuccessStatusCode) return null;
        try { return text.Length == 0 ? new JsonObject() : JsonNode.Parse(text); }
        catch (JsonException) { return null; }
    }

    static ToolResult Refused(string service) => new($"{service} didn't answer or refused. Check the token.", true);
    static ToolResult List(IEnumerable<string> rows, string none) => new(string.Join('\n', rows) is { Length: > 0 } s ? s : none);

    static bool Repo(string repo)
    {
        var parts = repo.Split('/');
        return parts.Length == 2 && parts.All(p => p.Length > 0 && p is not ("." or "..") && p.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'));
    }

    async Task<ToolResult> GitHub(JsonObject input, CancellationToken stop)
    {
        const string api = "https://api.github.com";
        var repo = V(input, "repo");
        IEnumerable<string> Issues(JsonNode? r) => A(r is JsonArray ? r : r?["items"]).Take(12).Select(i => $"• {S(i?["title"])} — {S(i?["html_url"])}");
        switch (V(input, "action"))
        {
            case "mine":
                return await Call("github", HttpMethod.Get, $"{api}/search/issues?q=is:open+involves:@me&per_page=12", null, stop) is { } mine ? List(Issues(mine), "Nothing open for you.") : Refused("GitHub");
            case "notifications":
                return await Call("github", HttpMethod.Get, $"{api}/notifications?per_page=12", null, stop) is { } n
                    ? List(A(n).Select(i => $"• {S(i?["subject"]?["title"])} ({S(i?["repository"]?["full_name"])})"), "No notifications.") : Refused("GitHub");
            case "repo_issues":
                return Repo(repo) && await Call("github", HttpMethod.Get, $"{api}/repos/{repo}/issues?state=open&per_page=12", null, stop) is { } r
                    ? List(Issues(r), "No open issues.") : new("Couldn't read that repository.", true);
            case "create_issue":
                if (!Repo(repo) || V(input, "title").Length == 0) return new("Need repo (owner/name) and title.", true);
                return await Call("github", HttpMethod.Post, $"{api}/repos/{repo}/issues", new JsonObject { ["title"] = V(input, "title"), ["body"] = V(input, "body") }, stop) is { } made
                    ? new($"Created: {S(made["html_url"])}") : Refused("GitHub");
            default: return new("Unknown GitHub action", true);
        }
    }

    async Task<ToolResult> Linear(JsonObject input, CancellationToken stop)
    {
        Task<JsonNode?> Ask(string query, JsonObject variables) =>
            Call("linear", HttpMethod.Post, "https://api.linear.app/graphql", new JsonObject { ["query"] = query, ["variables"] = variables }, stop, bearer: false);
        static IEnumerable<string> Rows(JsonNode? nodes) => A(nodes).Select(i => $"• {S(i?["identifier"])} {S(i?["title"])} — {S(i?["url"])}");
        switch (V(input, "action"))
        {
            case "mine":
                var mine = await Ask("{ viewer { assignedIssues(first: 15, filter: { state: { type: { nin: [\"completed\", \"canceled\"] } } }) { nodes { identifier title url } } } }", []);
                return mine?["data"] is { } d ? List(Rows(d["viewer"]?["assignedIssues"]?["nodes"]), "Nothing assigned to you.") : Refused("Linear");
            case "search":
                var found = await Ask("query($q: String!) { issues(first: 10, filter: { title: { containsIgnoreCase: $q } }) { nodes { identifier title url } } }", new JsonObject { ["q"] = V(input, "query") });
                return found?["data"] is { } f ? List(Rows(f["issues"]?["nodes"]), "Nothing found.") : Refused("Linear");
            case "create_issue":
                if (V(input, "title").Length == 0) return new("Need a title.", true);
                var teams = await Ask("{ teams(first: 1) { nodes { id } } }", []);
                var team = S(A(teams?["data"]?["teams"]?["nodes"]).FirstOrDefault()?["id"]);
                if (team.Length == 0) return Refused("Linear");
                var made = await Ask("mutation($i: IssueCreateInput!) { issueCreate(input: $i) { issue { url } } }",
                    new JsonObject { ["i"] = new JsonObject { ["teamId"] = team, ["title"] = V(input, "title"), ["description"] = V(input, "description") } });
                return S(made?["data"]?["issueCreate"]?["issue"]?["url"]) is { Length: > 0 } url ? new($"Created: {url}") : Refused("Linear");
            default: return new("Unknown Linear action", true);
        }
    }

    static string Title(JsonNode? page)
    {
        foreach (var property in page?["properties"] as JsonObject ?? [])
            if (S(property.Value?["type"]) == "title") return string.Concat(A(property.Value?["title"]).Select(t => S(t?["plain_text"])));
        return "Untitled";
    }

    static JsonArray Blocks(string text) => new(text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Take(90).Select(line =>
    {
        var (type, body) = line.StartsWith("[ ] ") ? ("to_do", line[4..]) : line.StartsWith("- ") ? ("bulleted_list_item", line[2..])
            : line.StartsWith("# ") ? ("heading_2", line[2..]) : ("paragraph", line);
        var rich = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = new JsonObject { ["content"] = body.Length > 1900 ? body[..1900] : body } });
        return (JsonNode)new JsonObject { ["object"] = "block", ["type"] = type, [type] = new JsonObject { ["rich_text"] = rich } };
    }).ToArray());

    async Task<ToolResult> Notion(JsonObject input, CancellationToken stop)
    {
        const string api = "https://api.notion.com/v1/";
        Task<JsonNode?> Find(string query) => Call("notion", HttpMethod.Post, api + "search",
            new JsonObject { ["query"] = query, ["page_size"] = 8, ["filter"] = new JsonObject { ["property"] = "object", ["value"] = "page" } }, stop);
        var action = V(input, "action");
        if (action == "search")
            return await Find(V(input, "query")) is { } r ? List(A(r["results"]).Select(p => $"{Title(p)} — {S(p?["url"])}"), "Nothing found. The page may not be shared with Piko's connection.") : Refused("Notion");
        var page = A((await Find(V(input, "page")))?["results"]).FirstOrDefault();
        var id = S(page?["id"]);
        if (V(input, "page").Length == 0 || id.Length == 0) return new($"No Notion page called {V(input, "page")} is shared with Piko.", true);
        switch (action)
        {
            case "read":
                var blocks = await Call("notion", HttpMethod.Get, $"{api}blocks/{id}/children?page_size=100", null, stop);
                var text = string.Join('\n', A(blocks?["results"]).Select(b => string.Concat(A(b?[S(b["type"])]?["rich_text"]).Select(t => S(t?["plain_text"])))));
                return new(text.Length == 0 ? "The page is empty." : text.Length > 8000 ? text[..8000] : text);
            case "create":
                var made = await Call("notion", HttpMethod.Post, api + "pages", new JsonObject
                {
                    ["parent"] = new JsonObject { ["page_id"] = id },
                    ["properties"] = new JsonObject { ["title"] = new JsonObject { ["title"] = new JsonArray(new JsonObject { ["text"] = new JsonObject { ["content"] = V(input, "title") } }) } },
                    ["children"] = Blocks(V(input, "content")),
                }, stop);
                return made is null ? Refused("Notion") : new($"Created {V(input, "title")}: {S(made["url"])}");
            case "append":
                return await Call("notion", HttpMethod.Patch, $"{api}blocks/{id}/children", new JsonObject { ["children"] = Blocks(V(input, "content")) }, stop) is null
                    ? Refused("Notion") : new($"Added to {Title(page)}.");
            default: return new("Unknown Notion action", true);
        }
    }

    async Task<ToolResult> Slack(JsonObject input, CancellationToken stop)
    {
        async Task<JsonNode?> Api(string method, params (string, string)[] values)
        {
            var form = new FormUrlEncodedContent(values.Select(v => new KeyValuePair<string, string>(v.Item1, v.Item2)));
            var r = await Call("slack", HttpMethod.Post, "https://slack.com/api/" + method, null, stop, form: form);
            return r?["ok"] is JsonValue ok && ok.TryGetValue<bool>(out var yes) && yes ? r : null;
        }
        var action = V(input, "action");
        if (action == "search")
            return await Api("search.messages", ("query", V(input, "query")), ("count", "10")) is { } s
                ? List(A(s["messages"]?["matches"]).Select(m => $"#{S(m?["channel"]?["name"])} {S(m?["username"])}: {S(m?["text"])}"), "Nothing found.") : Refused("Slack");
        var to = V(input, "to");
        var name = to.Trim('#', ' ');
        var channels = await Api("conversations.list", ("types", "public_channel,private_channel"), ("limit", "1000"), ("exclude_archived", "true"));
        var id = S(A(channels?["channels"]).FirstOrDefault(c => S(c?["name"]).Equals(name, StringComparison.OrdinalIgnoreCase) || S(c?["id"]) == name)?["id"]);
        if (id.Length == 0) return new($"Couldn't find the channel {to} on Slack.", true);
        if (action == "read")
            return await Api("conversations.history", ("channel", id), ("limit", "15")) is { } h
                ? List(A(h["messages"]).Reverse().Select(m => S(m?["text"])), "No messages.") : Refused("Slack");
        if (action != "send" || V(input, "message").Length == 0) return new("Unknown Slack action", true);
        return await Api("chat.postMessage", ("channel", id), ("text", V(input, "message"))) is null ? Refused("Slack") : new("Sent.");
    }

    async Task<ToolResult> Todoist(JsonObject input, CancellationToken stop)
    {
        const string api = "https://api.todoist.com/api/v1/tasks";
        var content = V(input, "content");
        switch (V(input, "action"))
        {
            case "list":
                return await Call("todoist", HttpMethod.Get, api + "/filter?query=today%20%7C%20overdue", null, stop) is { } r
                    ? List(A(r["results"]).Select(t => "• " + S(t?["content"])), "Nothing due.") : Refused("Todoist");
            case "add":
                if (content.Length == 0) return new("Say what to add.", true);
                var body = new JsonObject { ["content"] = content };
                if (V(input, "due").Length > 0) body["due_string"] = V(input, "due");
                return await Call("todoist", HttpMethod.Post, api, body, stop) is null ? Refused("Todoist") : new($"Added “{content}” to Todoist.");
            case "complete":
                var all = await Call("todoist", HttpMethod.Get, api, null, stop);
                var hit = content.Length == 0 ? null : A(all?["results"]).FirstOrDefault(t => S(t?["content"]).Contains(content, StringComparison.OrdinalIgnoreCase));
                if (hit is null) return new("No open task matching that.", true);
                return await Call("todoist", HttpMethod.Post, $"{api}/{Uri.EscapeDataString(S(hit["id"]))}/close", null, stop) is null ? Refused("Todoist") : new($"Completed “{S(hit["content"])}”.");
            default: return new("Unknown Todoist action", true);
        }
    }
}
