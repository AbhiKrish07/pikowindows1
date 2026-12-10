using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Piko.Core;

public enum Kind { Note, Link, File, Memory, Reminder }

/// The Mac stores dates as seconds since 2001-01-01 UTC. They are kept as that number, so nothing is lost.
public static class MacTime
{
    static readonly DateTimeOffset Epoch = new(2001, 1, 1, 0, 0, 0, TimeSpan.Zero);
    public static double From(DateTimeOffset d) => (d - Epoch).Ticks / (double)TimeSpan.TicksPerSecond;
    public static DateTimeOffset To(double seconds) => Epoch.AddTicks((long)Math.Round(seconds * TimeSpan.TicksPerSecond));
}

sealed class UpperGuid : JsonConverter<Guid>
{
    public override Guid Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => Guid.Parse(reader.GetString()!);
    public override void Write(Utf8JsonWriter writer, Guid value, JsonSerializerOptions options) => writer.WriteStringValue(value.ToString("D").ToUpperInvariant());
}

sealed class LowerName() : JsonStringEnumConverter<Kind>(JsonNamingPolicy.CamelCase, allowIntegerValues: false);

/// One thing in the pocket, in the Mac's own JSON shape.
public sealed class Item
{
    // The properties the Mac requires are required here too, so a damaged file is set aside, not half read.
    [JsonPropertyName("id"), JsonRequired, JsonConverter(typeof(UpperGuid))] public Guid Id { get; set; } = Guid.NewGuid();
    [JsonPropertyName("kind"), JsonRequired, JsonConverter(typeof(LowerName))] public Kind Kind { get; set; }
    [JsonPropertyName("text"), JsonRequired] public string Text { get; set; } = "";
    [JsonPropertyName("created"), JsonRequired] public double CreatedSeconds { get; set; } = MacTime.From(DateTimeOffset.UtcNow);
    [JsonPropertyName("due")] public double? DueSeconds { get; set; }
    [JsonPropertyName("done"), JsonRequired] public bool Done { get; set; }
    /// A Mac file bookmark. Windows cannot read it, but keeps it for the Mac.
    [JsonPropertyName("bookmark")] public string? Bookmark { get; set; }
    [JsonPropertyName("path")] public string? Path { get; set; }
    [JsonPropertyName("folder")] public string? Folder { get; set; }
    [JsonPropertyName("pinned")] public bool? Pinned { get; set; }
    /// Fields a newer Mac version adds survive a round trip.
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }

    public Item() { }
    public Item(Kind kind, string text, DateTimeOffset? due = null)
    {
        Kind = kind;
        Text = text;
        Due = due;
    }

    [JsonIgnore] public DateTimeOffset Created { get => MacTime.To(CreatedSeconds); set => CreatedSeconds = MacTime.From(value); }
    [JsonIgnore] public DateTimeOffset? Due { get => DueSeconds is { } s ? MacTime.To(s) : null; set => DueSeconds = value is { } d ? MacTime.From(d) : null; }
    [JsonIgnore] public string Heading => Text.Split('\n', 2)[0];
    [JsonIgnore] public string Title => Heading.Length == 0 ? "Untitled" : Heading;
    [JsonIgnore] public string Body => Text.Split('\n', 2) is [_, var rest] ? rest : "";
    [JsonIgnore] public bool IsBlank => string.IsNullOrWhiteSpace(Text);

    /// Unlike the Mac, a moved or renamed file is not followed: that needs the bookmark.
    public static Item ForFile(string path) => new(Kind.File, System.IO.Path.GetFileName(path)) { Path = path };
}

public static class PocketJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
}

public sealed class Store
{
    List<Item> items = [];
    List<Item> trash = [];
    /// Set when the file exists but could not be opened; saving then would overwrite it.
    bool locked;

    public IReadOnlyList<Item> Items => items;
    /// Deleted note pages, newest first.
    public IReadOnlyList<Item> Trash => trash;
    public string? LastError { get; private set; }
    public string File { get; }
    string TrashFile => System.IO.Path.Combine(System.IO.Path.GetDirectoryName(File)!, "pocket-trash.json");
    public event Action? Changed;

    public Store(string directory)
    {
        Directory.CreateDirectory(directory);
        File = System.IO.Path.Combine(directory, "pocket.json");
        try { trash = Load(TrashFile) ?? []; }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { trash = []; }
        try
        {
            items = Load(File) ?? [];
        }
        catch (JsonException)
        {
            var backup = System.IO.Path.Combine(directory, $"pocket-unreadable-{Text.UnixSeconds()}.json");
            System.IO.File.Move(File, backup, overwrite: true);
            LastError = $"Could not read the pocket. It was kept as {System.IO.Path.GetFileName(backup)}.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            locked = true;
            LastError = $"Could not open the pocket, so nothing will be saved: {e.Message}";
        }
    }

    static List<Item>? Load(string path)
    {
        if (!System.IO.File.Exists(path)) return null;
        return JsonSerializer.Deserialize<List<Item>>(System.IO.File.ReadAllBytes(path), PocketJson.Options)
            ?? throw new JsonException("empty");
    }

    public List<string> Folders => items.Select(i => i.Folder).OfType<string>().Distinct().Order(StringComparer.Ordinal).ToList();

    public void Add(Item item) { items.Insert(0, item); Save(); }

    public void Remove(Guid id)
    {
        if (items.FirstOrDefault(i => i.Id == id) is { Kind: Kind.Note, IsBlank: false } page)
        {
            trash = trash.Prepend(page).Take(100).ToList();
            SaveTrash();
        }
        items.RemoveAll(i => i.Id == id);
        Save();
    }

    public void Restore(Guid id)
    {
        if (trash.FirstOrDefault(i => i.Id == id) is not { } page) return;
        trash.RemoveAll(i => i.Id == id);
        SaveTrash();
        Add(page);
    }

    public void EmptyTrash() { trash = []; SaveTrash(); }

    void SaveTrash()
    {
        if (locked) return;
        try { Text.WriteAtomic(TrashFile, JsonSerializer.SerializeToUtf8Bytes(trash, PocketJson.Options)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { LastError = $"Could not save: {e.Message}"; }
    }

    public void PruneEmptyNotes()
    {
        if (items.RemoveAll(i => i.Kind == Kind.Note && i.IsBlank) > 0) Save();
    }

    public void RemoveAll() { items = []; Save(); EmptyTrash(); }

    public void Update(Guid id, Action<Item> change)
    {
        if (items.FirstOrDefault(i => i.Id == id) is not { } item) return;
        change(item);
        Save();
    }

    /// Every word of the query must appear, in any order.
    public List<Item> Search(string query, Kind? kind = null)
    {
        var words = query.Words();
        var compare = CultureInfo.CurrentCulture.CompareInfo;
        return items.Where(i => (kind is null || i.Kind == kind) &&
            words.All(w => compare.IndexOf(i.Text, w, CompareOptions.IgnoreCase) >= 0)).ToList();
    }

    public void Export(string directory)
    {
        static string Iso(DateTimeOffset d) => d.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        var plain = items.Select(i =>
        {
            var o = new SortedDictionary<string, object>(StringComparer.Ordinal)
            {
                ["id"] = i.Id.ToString("D").ToUpperInvariant(),
                ["kind"] = i.Kind.ToString().ToLowerInvariant(),
                ["text"] = i.Text,
                ["created"] = Iso(i.Created),
                ["done"] = i.Done,
            };
            if (i.Due is { } due) o["due"] = Iso(due);
            if (i.Path is { } path) o["path"] = path;
            if (i.Folder is { } folder) o["folder"] = folder;
            if (i.Pinned is { } pinned) o["pinned"] = pinned;
            return o;
        });
        var options = new JsonSerializerOptions(PocketJson.Options) { WriteIndented = true };
        Text.WriteAtomic(System.IO.Path.Combine(directory, "pocket-export.json"), JsonSerializer.SerializeToUtf8Bytes(plain, options));

        var md = new StringBuilder("# Pocket export\n");
        foreach (var kind in Enum.GetValues<Kind>())
        {
            var group = items.Where(i => i.Kind == kind).ToList();
            if (group.Count == 0) continue;
            md.Append($"\n## {kind}\n\n");
            foreach (var item in group)
            {
                md.Append("- ").Append(item.Folder is { } f ? $"[{f}] " : "").Append(item.Text.Replace("\n", "\n  "));
                if (item.Path is { } path) md.Append($" (`{path}`)");
                if (item.Due is { } due) md.Append($" (due {Iso(due)}{(item.Done ? ", done" : "")})");
                md.Append($" — {Iso(item.Created)}\n");
            }
        }
        Text.WriteAtomic(System.IO.Path.Combine(directory, "pocket-export.md"), Encoding.UTF8.GetBytes(md.ToString()));
    }

    void Save()
    {
        if (!locked)
        {
            try
            {
                Text.WriteAtomic(File, JsonSerializer.SerializeToUtf8Bytes(items, PocketJson.Options));
                LastError = null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                LastError = $"Could not save: {e.Message}";
            }
        }
        Changed?.Invoke();
    }
}
