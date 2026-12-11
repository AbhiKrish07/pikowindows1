using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Piko.Core;

/// One copied thing, in the Mac's JSON shape.
public sealed class Clip
{
    [JsonPropertyName("id"), JsonConverter(typeof(UpperGuid))] public Guid Id { get; set; } = Guid.NewGuid();
    /// code, text, link, color, image, screenshot, file
    [JsonPropertyName("kind")] public string Kind { get; set; } = "text";
    [JsonPropertyName("text")] public string Text { get; set; } = "";
    [JsonPropertyName("path")] public string? Path { get; set; }
    [JsonPropertyName("at")] public double At { get; set; } = MacTime.From(DateTimeOffset.UtcNow);
    [JsonPropertyName("starred")] public bool Starred { get; set; }
    [JsonPropertyName("source")] public string Source { get; set; } = "";
}

/// Everything you copy, kept on this PC: 200 plus the starred ones.
public sealed class ClipHistory
{
    readonly string file;
    public List<Clip> Clips { get; private set; } = [];
    public string Folder { get; }

    public ClipHistory(string folder)
    {
        Folder = folder;
        file = System.IO.Path.Combine(folder, "clips.json");
        try { if (File.Exists(file)) Clips = JsonSerializer.Deserialize<List<Clip>>(File.ReadAllBytes(file), PocketJson.Options) ?? []; }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
    }

    public static string Classify(string text)
    {
        var t = text.Trim();
        if (Regex.IsMatch(t, "^#[0-9a-fA-F]{6}([0-9a-fA-F]{2})?$")) return "color";
        if ((t.StartsWith("http://", StringComparison.Ordinal) || t.StartsWith("https://", StringComparison.Ordinal)) && !t.Contains(' ') && !t.Contains('\n')) return "link";
        string[] marks = ["{", "}", ";", "=>", "func ", "def ", "import ", "const ", "let ", "var ", "class ", "return ", "</", "#include", "SELECT "];
        var hits = marks.Count(m => t.Contains(m, StringComparison.Ordinal));
        return hits >= 2 || (t.Contains('\n') && hits >= 1 && t.Contains("  ")) ? "code" : "text";
    }

    public void Add(Clip clip)
    {
        var i = clip.Kind == "image" ? -1 : Clips.FindIndex(c => c.Kind == clip.Kind && c.Text == clip.Text);
        if (i >= 0)
        {
            var moved = Clips[i];
            Clips.RemoveAt(i);
            moved.At = MacTime.From(DateTimeOffset.UtcNow);
            clip = moved;
        }
        Clips.Insert(0, clip);
        var plain = 0;
        foreach (var gone in Clips.Where(c => !c.Starred && ++plain > 200).ToList()) Drop(gone);
        Save();
    }

    public void Remove(Clip clip) { Drop(clip); Save(); }
    public void Star(Clip clip) { clip.Starred = !clip.Starred; Save(); }
    public void Clear() { foreach (var c in Clips.Where(c => !c.Starred).ToList()) Drop(c); Save(); }

    void Drop(Clip clip)
    {
        Clips.Remove(clip);
        // Only pictures Piko saved itself are ever deleted, never a copied file.
        if (clip.Kind == "image" && clip.Path is { } p && System.IO.Path.GetDirectoryName(p) == Folder && File.Exists(p)) File.Delete(p);
    }

    void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            Text.WriteAtomic(file, JsonSerializer.SerializeToUtf8Bytes(Clips, PocketJson.Options));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
