using System.Text;
using System.Text.Json;

namespace Piko.Core;

// What the island and ambient screen compute, ported from the Mac's Island and Lyrics code.

/// A song prepared once.
public sealed class Song
{
    public IReadOnlyList<LyricLine> Lines { get; }
    public Song(IEnumerable<LyricLine> source) => Lines = source.Where(l => l.Text.Length > 0).ToList();
    public int? Line(double time) => Lrc.Index(Lines, time);

    /// Classic style: how strongly verse i shows while `now` is sung.
    public static double Opacity(int i, int now) => i == now ? 1 : i < now ? 0.25 : Math.Max(0.15, 0.45 - (i - now - 1) * 0.12);

    /// The glow, second and card colours given to a song before its cover is known.
    public static (Hsb Glow, Hsb Second, Hsb Card) Colours(string song)
    {
        var hash = 7;
        foreach (var rune in song.EnumerateRunes()) hash = unchecked(hash * 31 + rune.Value) % 3600;
        var hue = hash / 3600.0;
        return (new(hue, 0.85, 1), new((hue + 0.17) % 1, 0.8, 0.95), new(hue, 0.55, 0.36));
    }

    /// Minutes and seconds, as the scrubber shows them.
    public static string Clock(double seconds)
    {
        var s = (int)Math.Round(Math.Max(0, seconds), MidpointRounding.AwayFromZero);
        return $"{s / 60:00}:{s % 60:00}";
    }
}

public enum LyricsState { None, Loading, Synced, Plain, Missing }

public sealed record LyricsResult(LyricsState State, Song Song, string Plain);

/// A file in the lyrics folder, or lrclib.net. Port of LyricsLoader.swift.
public sealed class LyricsLoader(HttpClient http, string dataFolder)
{
    readonly string folder = Path.Combine(dataFolder, "lyrics");

    static LyricsResult Use(string text)
    {
        var lines = Lrc.Parse(text);
        return lines.Count > 0 ? new(LyricsState.Synced, new(lines), "") : new(LyricsState.Plain, new([]), text);
    }

    public async Task<LyricsResult> Load(string artist, string title, double duration, bool online = true)
    {
        var nothing = new Song([]);
        if (title.Length == 0) return new(LyricsState.None, nothing, "");
        var file = Path.Combine(folder, Lrc.Key(artist, title) + ".lrc");
        if (File.Exists(file)) return Use(await File.ReadAllTextAsync(file));
        // Anything longer than a long song is a video or a podcast; its title is not sent anywhere.
        if (!online || duration > 720) return new(LyricsState.Missing, nothing, "");

        var exact = $"get?artist_name={Uri.EscapeDataString(artist)}&track_name={Uri.EscapeDataString(title)}"
            + (duration > 0 ? $"&duration={(int)duration}" : "");
        string? found = null;
        if (await Fetch(exact) is { ValueKind: JsonValueKind.Object } one) found = Text(one, "syncedLyrics");
        if (found is null && await Fetch($"search?artist_name={Uri.EscapeDataString(artist)}&track_name={Uri.EscapeDataString(Lrc.CleanTitle(title))}")
            is { ValueKind: JsonValueKind.Array } all)
        {
            double Off(JsonElement e) => duration > 0 && e.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number ? Math.Abs(d.GetDouble() - duration) : 0;
            var timed = all.EnumerateArray().Where(e => Text(e, "syncedLyrics") is not null && Off(e) < 8).OrderBy(Off).ToList();
            found = timed.Count > 0 ? Text(timed[0], "syncedLyrics") : all.EnumerateArray().Select(e => Text(e, "plainLyrics")).FirstOrDefault(t => t is not null);
        }
        if (found is null) return new(LyricsState.Missing, nothing, "");
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(file, found, new UTF8Encoding(false));
        return Use(found);
    }

    static string? Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;

    async Task<JsonElement?> Fetch(string query)
    {
        try
        {
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://lrclib.net/api/" + query);
            request.Headers.UserAgent.ParseAdd("PocketPet/0.1");
            using var response = await http.SendAsync(request, stop.Token);
            if (!response.IsSuccessStatusCode) return null;
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(stop.Token));
            return json.RootElement.Clone();
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException) { return null; }
    }
}

public enum IslandMode { Closed, Peek }

/// Island sizes in the Mac's points, for a screen without a physical notch.
public static class IslandShape
{
    public const double TopHeight = 28, HoverWidth = 580, HoverDelay = 0.12, LeaveDelay = 0.35;

    public static (double Width, double Height, double Radius) Size(IslandMode mode) =>
        mode == IslandMode.Closed ? (240 + 10, TopHeight + 7, 12) : (HoverWidth, TopHeight + 132, 20);
}
