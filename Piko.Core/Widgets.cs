using System.Text.Json;

namespace Piko.Core;

/// The parts of the island's widgets that don't need Windows.
public static class Widgets
{
    /// In the Mac's order; the first three are on by default.
    public static readonly (string Id, string Title)[] All =
    [
        ("music", "Music"), ("tasks", "Tasks"), ("clock", "Clock"), ("today", "Today"), ("note", "Quick note"), ("focus", "Focus timer"),
        ("files", "Files"), ("recent", "Recent saves"), ("history", "Copy history"), ("apps", "Quick access"), ("system", "This PC"),
        ("weather", "Weather"), ("month", "Month"), ("analog", "Analog clock"),
        ("sound", "Sound"), ("bluetooth", "Bluetooth"), ("cat", "Napping cat"), ("tree", "Cat tree"), ("heart", "Pixel heart"), ("quote", "Daily line"), ("played", "Played today"), ("tasks-manager", "Busiest apps"), ("date", "Date"), ("own", "My widget"),
    ];

    /// The Mac's standard row.
    public static readonly string[] Standard = ["music", "tasks", "today", "apps", "note", "focus"];

    /// The Mac's widths in points.
    public static int Width(string id) => id switch
    {
        "music" => 268, "tasks" => 200, "today" => 190, "apps" => 168, "note" => 150, "focus" => 124, "clock" => 120,
        _ => 170,
    };

    /// How wide the open island must be to hold these in one row.
    public static int Total(IReadOnlyList<string> row) => row.Sum(id => Width(id) + 16) + 24 + Math.Max(0, row.Count - 1) * 7;

    /// A row shrinks this far to stay on one line, as the Mac's does.
    public const double Smallest = 0.75;

    public static double Fit(IReadOnlyList<string> row, double widest) => Math.Min(1, widest / Total(row));

    /// Widgets wrap to another row when even shrunk they don't fit.
    public static List<List<string>> Rows(IEnumerable<string> ids, double widest)
    {
        var rows = new List<List<string>>();
        foreach (var id in ids)
        {
            if (rows.Count > 0 && Total([.. rows[^1], id]) * Smallest <= widest) rows[^1].Add(id);
            else rows.Add([id]);
        }
        return rows;
    }

    /// The days of a month as calendar cells, Monday first; 0 is an empty cell.
    public static List<int> Month(int year, int month)
    {
        var lead = ((int)new DateTime(year, month, 1).DayOfWeek + 6) % 7;
        return [.. Enumerable.Repeat(0, lead), .. Enumerable.Range(1, DateTime.DaysInMonth(year, month))];
    }

    /// "Zoom" from the registry's name for the app using the microphone.
    public static string CallApp(string key)
    {
        var name = key.Split('#')[^1];
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        else name = name.Split('_')[0].Split('.')[^1];
        return name.Length == 0 ? "A call" : name.ToLowerInvariant() switch
        {
            "ms-teams" or "msteams" => "Teams",
            "chrome" or "msedge" or "firefox" or "brave" => "Browser call",
            _ => char.ToUpperInvariant(name[0]) + name[1..],
        };
    }

    static readonly string[] Lines =
    [
        "Small steps still count.", "Start with the easy one.", "Water, then work.", "Done is a good place to stop.",
        "One thing at a time.", "Your future self says thanks.", "Rest is part of the plan.", "Look out of a window for a minute.",
    ];

    /// The same line all day.
    public static string Line(DateTime day) => Lines[day.Date.Ticks / TimeSpan.TicksPerDay % Lines.Length];

    /// The Mac's pixel pictures: one character per pixel.
    public static readonly Dictionary<string, (string[] Rows, Dictionary<char, uint> Colours)> Pictures = new()
    {
        ["tree"] = (["......yy......", ".....yyyy.....", "......gg......", ".....gggg.....", "....gwgwgg....", "...gggggggg...", "....oo..oo....", "...gofgfogg...", "..gggfnnfggg..", ".gggggccgggrg.", "...ggffffggg..", "..ggrggggggbg.", ".gggggccccgggg", "......bbbb....", "......bbbb....", "....dddddddd.."],
            new() { ['y'] = 0xFFD60A, ['g'] = 0x2FA84F, ['w'] = 0xFFFFFF, ['o'] = 0xE9E1D0, ['f'] = 0xCFC8BA, ['n'] = 0xE58E8E, ['c'] = 0xF4F0E6, ['r'] = 0xFF453A, ['b'] = 0x8B5A2B, ['d'] = 0x555555 }),
        ["cat"] = (["................", "................", "................", "......zz........", ".......z........", "......zz........", "................", "...oo...oo......", "..offfooffo.....", "..ofkfffkfoo....", ".ooffffnffffoo..", "gooffffffffffogg", "ggoofffffffffoog", "gggoooooooooogg.", "gggggggggggggggg", "dgggggggggggggdg"],
            new() { ['o'] = 0xE8B26A, ['f'] = 0xFAD9A1, ['k'] = 0x3A2A1E, ['n'] = 0xE58E8E, ['g'] = 0x2E7D32, ['d'] = 0x1B5E20, ['z'] = 0xFFFFFF }),
        ["heart"] = (["..rr..rr..", ".rrrrrrrr.", "rrwwrrrrrr", "rrwrrrrrrr", "rrrrrrrrrr", ".rrrrrrrr.", "..rrrrrr..", "...rrrr...", "....rr...."],
            new() { ['r'] = 0xFF453A, ['w'] = 0xFFB3AE }),
    };

    static string Describe(int code) => code switch
    {
        0 => "Clear", 1 or 2 => "Partly cloudy", 3 => "Cloudy", 45 or 48 => "Fog", >= 51 and <= 57 => "Drizzle",
        >= 61 and <= 67 => "Rain", >= 71 and <= 77 => "Snow", >= 80 and <= 82 => "Showers", >= 95 => "Thunderstorm", _ => "—",
    };

    /// Today's weather for a city from open-meteo, which needs no account. Only the city name is sent.
    public static async Task<(string Place, string Now)?> Weather(HttpClient http, string city)
    {
        try
        {
            using var found = JsonDocument.Parse(await http.GetStringAsync($"https://geocoding-api.open-meteo.com/v1/search?count=1&name={Uri.EscapeDataString(city)}"));
            var place = found.RootElement.GetProperty("results")[0];
            var invariant = System.Globalization.CultureInfo.InvariantCulture;
            var url = string.Create(invariant, $"https://api.open-meteo.com/v1/forecast?latitude={place.GetProperty("latitude").GetDouble()}&longitude={place.GetProperty("longitude").GetDouble()}&current=temperature_2m,weather_code");
            using var weather = JsonDocument.Parse(await http.GetStringAsync(url));
            var current = weather.RootElement.GetProperty("current");
            return (place.GetProperty("name").GetString()!,
                $"{Math.Round(current.GetProperty("temperature_2m").GetDouble())}°  {Describe(current.GetProperty("weather_code").GetInt32())}");
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or IndexOutOfRangeException or InvalidOperationException) { return null; }
    }
}
