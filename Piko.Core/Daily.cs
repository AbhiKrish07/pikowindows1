using System.Globalization;
using System.Text.Json;

namespace Piko.Core;

/// Days in a row with every task done, as on the Mac.
public sealed record Streak(string Day, int Count)
{
    static string Name(DateTime d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// Called when the last open task is ticked.
    public Streak Finished(DateTime today) =>
        Day == Name(today) ? this : new(Name(today), Day == Name(today.AddDays(-1)) ? Count + 1 : 1);

    /// Zero once a whole day has been missed.
    public int Current(DateTime today) => Day == Name(today) || Day == Name(today.AddDays(-1)) ? Count : 0;

    public static Streak Load(string folder)
    {
        var file = Path.Combine(folder, "windows-streak.json");
        try { if (File.Exists(file) && JsonSerializer.Deserialize<Streak>(File.ReadAllText(file)) is { } read) return read; }
        catch (Exception e) when (e is IOException or JsonException) { }
        return new("", 0);
    }

    public void Save(string folder) => File.WriteAllText(Path.Combine(folder, "windows-streak.json"), JsonSerializer.Serialize(this));
}

public sealed record Played(string Title, string Artist, DateTime At);

/// Songs heard, newest first, kept on this PC only.
public sealed class PlayHistory(string folder)
{
    readonly string file = Path.Combine(folder, "windows-played.json");
    List<Played>? songs;

    List<Played> Songs
    {
        get
        {
            if (songs is not null) return songs;
            try { songs = File.Exists(file) ? JsonSerializer.Deserialize<List<Played>>(File.ReadAllText(file)) : null; }
            catch (Exception e) when (e is IOException or JsonException) { }
            return songs ??= [];
        }
    }

    public void Add(string title, string artist, DateTime at)
    {
        if (title.Length == 0 || (Songs.Count > 0 && Songs[0].Title == title && Songs[0].Artist == artist)) return;
        Songs.Insert(0, new(title, artist, at));
        if (Songs.Count > 200) Songs.RemoveRange(200, Songs.Count - 200);
        try { File.WriteAllText(file, JsonSerializer.Serialize(Songs)); }
        catch (IOException) { }
    }

    public List<Played> Today(DateTime now) => Songs.Where(s => s.At.Date == now.Date).ToList();

    public void Clear()
    {
        songs = [];
        try { File.Delete(file); } catch (IOException) { }
    }
}

public static class Tables
{
    /// By one column, under the header. Numbers sort as numbers.
    public static void Sort(List<List<string>> rows, int column)
    {
        if (rows.Count < 3) return;
        var body = rows.Skip(1)
            .OrderBy(r => double.TryParse(r[column], NumberStyles.Any, CultureInfo.CurrentCulture, out var n) ? n : double.MaxValue)
            .ThenBy(r => r[column], StringComparer.CurrentCultureIgnoreCase).ToList();
        rows.RemoveRange(1, rows.Count - 1);
        rows.AddRange(body);
    }
}
