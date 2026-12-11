using System.Text.Json;

namespace Piko.Core;

public sealed record ActionEntry(DateTimeOffset Time, string What, string Detail, bool Ok);

/// "What did Wisp do?": every action, newest first, kept on this PC only.
public sealed class ActionLog(string folder)
{
    readonly string file = Path.Combine(folder, "windows-actions.json");

    public List<ActionEntry> All()
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<List<ActionEntry>>(File.ReadAllText(file)) ?? [] : []; }
        catch (Exception e) when (e is IOException or JsonException) { return []; }
    }

    public void Add(string what, string detail, bool ok)
    {
        var all = All();
        all.Insert(0, new(DateTimeOffset.Now, Cut(what, 100), Cut(detail, 160), ok));
        try { File.WriteAllText(file, JsonSerializer.Serialize(all.Take(200).ToList())); }
        catch (IOException) { }
    }

    public void Clear() { try { File.Delete(file); } catch (IOException) { } }

    static string Cut(string s, int n) => s.Length <= n ? s : s[..n];
}

/// Wisp's character: how it talks, and how its voice sounds.
public sealed record Persona(string Name, string Style, double Rate, double Pitch)
{
    public static readonly Persona[] All =
    [
        new("Pet", "Personality: cheerful and a little playful, like a small pet. Light and friendly; at most one tiny flourish.", 1.08, 1.15),
        new("Calm (sci-fi)", "Personality: calm, composed and precise, like a ship's AI. Measured, complete sentences, no exclamation marks or emoji.", 0.92, 0.85),
        new("Warm companion", "Personality: warm, kind and encouraging, like a good friend. Acknowledge how the user seems to feel in a few words, then help.", 0.97, 1.0),
        new("Dry & witty", "Personality: dry, deadpan and brief, with an occasional light joke. Never sarcastic about the user's problems.", 1.0, 0.95),
    ];

    public static Persona At(int index) => All[index >= 0 && index < All.Length ? index : 0];
}
