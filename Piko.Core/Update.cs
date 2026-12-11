using System.Text.Json;

namespace Piko.Core;

/// Looks at the project's releases page. The installer is fetched only after you say yes.
public static class Update
{
    public const string Page = "https://github.com/AbhiKrish07/pikowindows1/releases";

    public static bool Newer(string tag, Version running) =>
        Version.TryParse(tag.TrimStart('v', 'V'), out var found) && found > new Version(running.Major, running.Minor, Math.Max(0, running.Build));

    public static string Installer(string tag) => $"https://github.com/AbhiKrish07/pikowindows1/releases/download/{Uri.EscapeDataString(tag)}/Piko-setup.exe";

    /// Saves that release's installer, or returns false.
    public static async Task<bool> Download(HttpClient http, string tag, string to)
    {
        try
        {
            using var response = await http.GetAsync(Installer(tag));
            if (!response.IsSuccessStatusCode) return false;
            await File.WriteAllBytesAsync(to, await response.Content.ReadAsByteArrayAsync());
            return true;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException) { return false; }
    }

    /// The newer version's tag, "" if up to date, or null if it couldn't be checked.
    public static async Task<string?> Check(HttpClient http, Version running)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/repos/AbhiKrish07/pikowindows1/releases?per_page=1");
            request.Headers.UserAgent.ParseAdd("Piko");
            using var response = await http.SendAsync(request);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return "";
            if (!response.IsSuccessStatusCode) return null;
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            if (json.RootElement.GetArrayLength() == 0) return "";
            var tag = json.RootElement[0].GetProperty("tag_name").GetString()!;
            return Newer(tag, running) ? tag : "";
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException) { return null; }
    }
}
