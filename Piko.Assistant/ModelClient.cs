using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Piko.Assistant;

/// The services the Mac app offers, all spoken to in the OpenAI chat format with the user's own key.
public sealed record Provider(string Name, string Base, string Secret, string DefaultModel)
{
    public static readonly Provider Groq = new("Groq", "https://api.groq.com/openai/v1", "local.pocketpet.groq", "openai/gpt-oss-120b");
    public static readonly Provider Gemini = new("Gemini", "https://generativelanguage.googleapis.com/v1beta/openai", "local.pocketpet.gemini", "gemini-2.5-flash");
    public static readonly Provider OpenRouter = new("OpenRouter", "https://openrouter.ai/api/v1", "local.pocketpet.openrouter", "google/gemini-2.5-flash");
    public static readonly Provider OpenAi = new("OpenAI", "https://api.openai.com/v1", "local.pocketpet.openai", "gpt-4.1-mini");
    public static readonly Provider Claude = new("Claude", "https://api.anthropic.com/v1", "local.pocketpet.claude", "claude-sonnet-5-5");
    public static readonly Provider Local = new("Local (Ollama)", "http://127.0.0.1:11434/v1", "", "llama3.2");
    public static readonly IReadOnlyList<Provider> All = [Groq, Gemini, OpenRouter, OpenAi, Claude, Local];
}

public sealed class ModelError(string message) : Exception(message);

public sealed class ModelClient(HttpClient http, Provider provider, string? key, Func<TimeSpan, CancellationToken, Task>? wait = null)
{
    readonly Func<TimeSpan, CancellationToken, Task> wait = wait ?? Task.Delay;
    public Provider Provider => provider;

    /// One reply, streamed. `partial` receives the text so far. Returns the whole assistant message, tool calls included.
    public async Task<JsonObject> Chat(JsonObject body, Action<string>? partial, CancellationToken stop)
    {
        var payload = (JsonObject)body.DeepClone();
        payload["stream"] = true;
        var tries = 0;
        while (true)
        {
            HttpResponseMessage response;
            try
            {
                var request = new HttpRequestMessage(HttpMethod.Post, provider.Base + "/chat/completions")
                {
                    Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json"),
                };
                if (!string.IsNullOrEmpty(key)) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stop);
            }
            catch (HttpRequestException)
            {
                throw new ModelError($"I couldn't reach {provider.Name}. Are you online?");
            }

            using (response)
            {
                if (response.IsSuccessStatusCode) return await Read(response, partial, stop);
                var status = response.StatusCode;
                var detail = await response.Content.ReadAsStringAsync(stop);
                // Busy or briefly down: wait and try again, up to three times.
                var busy = status == HttpStatusCode.TooManyRequests || (int)status is 500 or 502 or 503 or 504;
                if (busy && tries < 3)
                {
                    var said = Regex.Match(detail, @"try again in ([0-9.]+)s");
                    var seconds = said.Success && double.TryParse(said.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture, out var s)
                        ? Math.Min(s + 0.5, 30) : new[] { 2.0, 5.0, 9.0 }[tries];
                    // Gemini under high demand: switch to its lighter model.
                    if (provider == Provider.Gemini) payload["model"] = "gemini-2.5-flash-lite";
                    tries++;
                    await wait(TimeSpan.FromSeconds(seconds), stop);
                    continue;
                }
                throw new ModelError(status switch
                {
                    HttpStatusCode.TooManyRequests => "I'm out of requests for a minute. Try again shortly.",
                    HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => $"{provider.Name} didn't accept the key. Paste it again.",
                    _ => $"{provider.Name}: {Message(detail) ?? $"error {(int)status}"}",
                });
            }
        }
    }

    static string? Message(string detail)
    {
        try
        {
            var node = JsonNode.Parse(detail);
            if (node is JsonArray { Count: > 0 } a) node = a[0];
            return node?["error"]?["message"]?.GetValue<string>();
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { return null; }
    }

    sealed class Call
    {
        public string Id = "", Name = "", Arguments = "";
        public JsonNode? Extra;
    }

    static async Task<JsonObject> Read(HttpResponseMessage response, Action<string>? partial, CancellationToken stop)
    {
        var text = new StringBuilder();
        var calls = new SortedDictionary<int, Call>();
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(stop));
        try
        {
            while (await reader.ReadLineAsync(stop) is { } line)
            {
                if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                var data = line[5..].Trim();
                if (data == "[DONE]") break;
                JsonNode? delta;
                try { delta = JsonNode.Parse(data)?["choices"]?[0]?["delta"]; }
                catch (Exception e) when (e is JsonException or ArgumentOutOfRangeException or InvalidOperationException) { continue; }
                if (delta is null) continue;
                if (delta["content"] is JsonValue piece && piece.TryGetValue<string>(out var words) && words.Length > 0)
                {
                    text.Append(words);
                    partial?.Invoke(text.ToString());
                }
                if (delta["tool_calls"] is not JsonArray parts) continue;
                foreach (var part in parts.OfType<JsonObject>())
                {
                    var index = part["index"]?.GetValue<int>() ?? 0;
                    if (!calls.TryGetValue(index, out var call)) calls[index] = call = new();
                    if (part["id"]?.GetValue<string>() is { } id) call.Id = id;
                    // Gemini's thought signature must be sent back.
                    if (part["extra_content"] is { } extra) call.Extra = extra.DeepClone();
                    if (part["function"]?["name"]?.GetValue<string>() is { } name) call.Name += name;
                    if (part["function"]?["arguments"]?.GetValue<string>() is { } arguments) call.Arguments += arguments;
                }
            }
        }
        catch (IOException)
        {
            // A half-received tool call must never run.
            if (calls.Count > 0 || text.Length == 0) throw new ModelError("The connection dropped. Try again.");
        }
        var message = new JsonObject { ["role"] = "assistant", ["content"] = text.ToString() };
        if (calls.Count > 0)
        {
            var list = new JsonArray();
            foreach (var call in calls.Values)
            {
                var o = new JsonObject
                {
                    ["id"] = call.Id,
                    ["type"] = "function",
                    ["function"] = new JsonObject { ["name"] = call.Name, ["arguments"] = call.Arguments.Length == 0 ? "{}" : call.Arguments },
                };
                if (call.Extra is not null) o["extra_content"] = call.Extra;
                list.Add((JsonNode)o);
            }
            message["tool_calls"] = list;
        }
        return message;
    }
}
