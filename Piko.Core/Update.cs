using System.Text.Json;

namespace Piko.Core;

/// Looks at the project's releases page. Nothing is downloaded or run by Piko.
public static class Update
{
    public const string Page = "https://github.com/AbhiKrish07/pikowindows1/releases";

    public static bool Newer(string tag, Version running) =>
        Version.TryParse(tag.TrimStart('v', 'V'), out var found) && found > new Version(running.Major, running.Minor, Math.Max(0, running.Build));

    /// The newer version's tag, "" if up to date, or null if it couldn't be checked.
    public static async Task<string?> Check(HttpClient http, Version running)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/repos/AbhiKrish07/pikowindows1/releases/latest");
            request.Headers.UserAgent.ParseAdd("Piko");
            using var response = await http.SendAsync(request);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return "";
            if (!response.IsSuccessStatusCode) return null;
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var tag = json.RootElement.GetProperty("tag_name").GetString()!;
            return Newer(tag, running) ? tag : "";
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException) { return null; }
    }
}
