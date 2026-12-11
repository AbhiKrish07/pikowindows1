namespace Piko.Core;

/// Finds "Hey Wisp, <command>" in a live transcript, and hands the command over once the words after the
/// wake phrase stop changing for a moment. Port of WakeDetector.
public sealed class WakeDetector
{
    static readonly string[] Phrases = ["hey wisp", "hey whisp", "hey wisk", "hey wispy", "okay wisp", "ok wisp", "hey wasp", "hey whisper", "a wisp"];
    public TimeSpan Silence { get; init; } = TimeSpan.FromSeconds(1.4);
    public bool Woke { get; private set; }
    string command = "";
    DateTime changed;

    /// True the first time the wake phrase is heard.
    public bool Feed(string transcript, DateTime now)
    {
        var at = -1;
        var length = 0;
        foreach (var phrase in Phrases)
        {
            var i = transcript.LastIndexOf(phrase, StringComparison.OrdinalIgnoreCase);
            if (i > at) (at, length) = (i, phrase.Length);
        }
        if (at < 0) return false;
        var after = transcript[(at + length)..].Trim(' ', ',', '.', '!', '?', ':', ';', '-');
        var first = !Woke;
        Woke = true;
        if (after != command) (command, changed) = (after, now);
        return first;
    }

    public string? Finished(DateTime now)
    {
        if (!Woke || command.Length == 0 || now - changed < Silence) return null;
        var done = command;
        Reset();
        return done;
    }

    public void Reset() => (Woke, command, changed) = (false, "", default);
}

/// Whether something copied is worth offering help with. Nothing is sent anywhere until the person says yes.
public static class Offer
{
    static readonly string[] Errors = ["traceback (most recent call last)", "fatal error", "exception in thread", "unhandled exception", "segmentation fault",
        "modulenotfounderror", "typeerror:", "referenceerror:", "syntaxerror:", "npm err!", "cannot find module", "stack trace", "error: ", "undefined symbol",
        "panic:", "nullpointerexception", "nullreferenceexception", "command not found", "permission denied", "build failed", "exited with code"];

    /// "error", "long" or null.
    public static string? Classify(string text)
    {
        var t = text.Trim();
        if (t.Length < 25) return null;
        var lower = t.ToLowerInvariant();
        var hits = Errors.Count(lower.Contains);
        var stack = t.Split('\n').Count(l => l.TrimStart().StartsWith("at ", StringComparison.Ordinal) || l.Contains(".py\", line") || l.Contains(".cs:line"));
        if (t.Length <= 8000 && hits >= 1 && (hits >= 2 || stack >= 2 || lower.Contains("error"))) return "error";
        var words = t.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        return words >= 350 && t.Length <= 60000 && !t.Contains('{') && t.Count(c => c == '\n') < words / 4 ? "long" : null;
    }
}
