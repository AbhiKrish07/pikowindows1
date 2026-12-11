using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Piko.Assistant;

/// Sets up the offline model through Ollama on this PC.
public static class Ollama
{
    const string Home = "http://127.0.0.1:11434";

    public static async Task<bool> Running(HttpClient http)
    {
        try { using var reply = await http.GetAsync(Home + "/api/tags"); return reply.IsSuccessStatusCode; }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return false; }
    }

    /// Fetches the model, reporting as it goes. Returns what went wrong, or null.
    public static async Task<string?> Pull(HttpClient http, string model, Action<string> progress, CancellationToken stop = default)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, Home + "/api/pull")
            {
                Content = new StringContent(new JsonObject { ["name"] = model }.ToJsonString(), Encoding.UTF8, "application/json"),
            };
            using var reply = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stop);
            if (!reply.IsSuccessStatusCode) return $"Ollama answered {(int)reply.StatusCode}.";
            using var reader = new StreamReader(await reply.Content.ReadAsStreamAsync(stop));
            var done = false;
            while (await reader.ReadLineAsync(stop) is { } line)
            {
                if (line.Length == 0) continue;
                var said = JsonNode.Parse(line);
                if (said?["error"] is { } error) return error.ToString();
                var status = said?["status"]?.ToString() ?? "";
                done |= status == "success";
                if (said?["total"]?.GetValue<long>() is > 0 and var total) status += $" {(said["completed"]?.GetValue<long>() ?? 0) * 100 / total}%";
                progress(status);
            }
            return done ? null : "The download stopped early.";
        }
        catch (Exception e) when (e is HttpRequestException or IOException or JsonException or OperationCanceledException) { return "Ollama stopped answering."; }
    }
}
