using System.Text;
using System.Text.Json;

namespace Piko.Core;

// What the island and ambient screen compute, ported from the Mac's Island and Lyrics code.

/// A song prepared once.
public sealed class Song
{
    public IReadOnlyList<LyricLine> Lines { get; }
    public IReadOnlyList<SungWord> Words { get; }
    /// The words of each kept line.
    public IReadOnlyList<IReadOnlyList<SungWord>> Groups { get; }
    public Song(IEnumerable<LyricLine> source)
    {
        var all = source.ToList();
        var lines = all.Where(l => l.Text.Length > 0).ToList();
        var words = Lrc.Words(all);
        Lines = lines;
        Words = words;
        Groups = lines.Select((l, i) => (IReadOnlyList<SungWord>)words.Where(w => w.Time >= l.Time && (i + 1 >= lines.Count || w.Time < lines[i + 1].Time)).ToList()).ToList();
    }

    /// How long a verse is sung for.
    public double Length(int i) => Math.Max(0.8, Math.Min(6, (i + 1 < Lines.Count ? Lines[i + 1].Time - Lines[i].Time : 4) * 0.85));

    /// A pulse made from the word timings, for when no sound can be measured.
    public Beat Pulse(double time)
    {
        var burst = Words.LastOrDefault(w => w.Time <= time) is { } last ? Math.Exp(-(time - last.Time) * 4) : 0;
        return new(0.3 + 0.35 * burst, burst);
    }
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

public enum IslandMode { Closed, Peek, Ask, Open }

/// Island sizes in the Mac's points, for a screen without a physical notch.
public static class IslandShape
{
    public const double TopHeight = 28, HoverWidth = 580, HoverDelay = 0.12, LeaveDelay = 0.35;

    public static (double Width, double Height, double Radius) Size(IslandMode mode) =>
        mode switch
        {
            IslandMode.Closed => (240 + 10, TopHeight + 7, 12),
            IslandMode.Peek => (HoverWidth, TopHeight + 132, 20),
            IslandMode.Open => (760, 38 + 180, 28),
            _ => (HoverWidth, TopHeight + 250, 20),
        };
}

public readonly record struct Beat(double Level, double Kick);

public enum LyricStyle { Classic, Stars, Wall, Cinema, Cards, Bloom, Notebook, Tide, Widgets, Sleeve }

public static class Motion
{
    public static string Title(LyricStyle s) => s switch { LyricStyle.Cards => "Pop-ups", LyricStyle.Sleeve => "Cover", _ => s.ToString() };
    public static double Ease(double x) { var t = Math.Clamp(x, 0, 1); return 1 - Math.Pow(1 - t, 3); }
    /// Overshoots a little before settling.
    public static double Spring(double x) { var t = Math.Clamp(x, 0, 1) - 1; return 1 + 2.7 * t * t * t + 1.7 * t * t; }
    public static double Noise(int i) { var v = Math.Sin(i * 12.9898) * 43758.5453; return v - Math.Floor(v); }

    /// Where a SwiftUI spring(response, damping) has got to, 0 to 1, `t` seconds after it started.
    public static double Settle(double t, double response, double damping)
    {
        if (t <= 0) return 0;
        var w = 2 * Math.PI / response;
        var wd = w * Math.Sqrt(1 - damping * damping);
        return 1 - Math.Exp(-damping * w * t) * (Math.Cos(wd * t) + damping * w / wd * Math.Sin(wd * t));
    }
}

/// Level and kick from loudness readings. The Mac's rule, taken 24 times a second.
public sealed class BeatMeter
{
    double level, kick, peak = 0.05, average;
    public Beat Hear(double loud)
    {
        peak = Math.Max(Math.Max(loud, peak * 0.998), 0.02);
        level += (Math.Min(1, loud / peak) - level) * 0.35;
        var hit = loud > average * 1.35 + 0.004 ? Math.Min(1, (loud - average) / Math.Max(average, 0.02)) : 0;
        kick = Math.Max(hit, kick * 0.86);
        average += (loud - average) * 0.06;
        return new(level, kick);
    }
}

public enum LightColour { Song, Sunset, Ocean, Aurora, Neon, Gold, White }

public static class EdgeColours
{
    /// Null means the song's own colours.
    public static int[]? Preset(LightColour c) => c switch
    {
        LightColour.Sunset => [0xFF5E3A, 0xFF2D78, 0xFFB03A],
        LightColour.Ocean => [0x00E5FF, 0x2B6CF6, 0x00FFC2],
        LightColour.Aurora => [0x37FF8B, 0x00C2FF, 0xA05BFF],
        LightColour.Neon => [0xFF00C8, 0x00F0FF, 0xF8FF00],
        LightColour.Gold => [0xFFC94A, 0xFF8A00, 0xFFE9A8],
        LightColour.White => [0xFFFFFF, 0xDDE8FF, 0xFFFFFF],
        _ => null,
    };
}
