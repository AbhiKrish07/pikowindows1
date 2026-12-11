using System.Text.Json;
using System.Text.Json.Nodes;

namespace Piko.Assistant;

/// Tidying a folder: files that belong together go into a folder named for what they are. Nothing is
/// deleted or overwritten, nothing leaves the folder, and the last tidy can be undone. Port of Tidy.swift
/// (grouped by kind and name; contents are not read).
public static class Tidy
{
    static readonly (string Name, string Endings)[] Kinds =
    [
        ("Images", "jpg jpeg png gif webp heic tiff tif bmp svg raw dng"), ("Videos", "mov mp4 m4v avi mkv webm"),
        ("Audio", "mp3 m4a wav aac flac aiff ogg"), ("PDFs", "pdf"), ("Documents", "doc docx pages rtf odt txt md"),
        ("Spreadsheets", "xls xlsx numbers csv tsv"), ("Presentations", "ppt pptx key"), ("Archives", "zip rar 7z tar gz tgz bz2"),
        ("Installers", "exe msi msix dmg pkg iso"), ("Code", "swift cs py js ts tsx jsx json html css c cpp h java go rs sh ipynb yml yaml sql"),
        ("Design", "psd ai sketch fig xd indd"), ("Fonts", "ttf otf woff woff2"), ("Books", "epub mobi azw3"),
    ];
    static readonly HashSet<string> Generic = ["img", "image", "untitled", "new", "copy", "document", "screenshot", "final", "file", "scan", "download", "photo", "video", "audio", "the", "and", "for", "draft", "test"];
    static readonly HashSet<string> Partial = ["crdownload", "download", "part", "tmp", "opdownload", "lnk", "url", "ini"];

    public static List<string> Candidates(string folder, DateTime nowUtc) =>
        new DirectoryInfo(folder).EnumerateFiles()
            .Where(f => (f.Attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) == 0
                && !f.Name.StartsWith('.') && !Partial.Contains(f.Extension.TrimStart('.').ToLowerInvariant())
                // Something written in the last two minutes may still be in use.
                && nowUtc - f.LastWriteTimeUtc > TimeSpan.FromMinutes(2))
            .Select(f => f.FullName).Order(StringComparer.Ordinal).ToList();

    static string Kind(string path)
    {
        var name = Path.GetFileName(path);
        if (name.StartsWith("Screenshot", StringComparison.Ordinal) || name.StartsWith("Screen Shot", StringComparison.Ordinal)) return "Screenshots";
        var ending = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
        return Kinds.FirstOrDefault(k => k.Endings.Split(' ').Contains(ending)).Name ?? "Other";
    }

    static string? Series(string path)
    {
        var word = new string(Path.GetFileNameWithoutExtension(path).TakeWhile(char.IsLetter).ToArray());
        return word.Length >= 3 && !Generic.Contains(word.ToLowerInvariant()) ? word : null;
    }

    /// At most eight folders of three files or more; everything else stays where it is.
    public static Dictionary<string, List<string>> Plan(IEnumerable<string> files)
    {
        var plan = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        void Put(string name, IEnumerable<string> group)
        {
            if (!plan.TryGetValue(name, out var list)) plan[name] = list = [];
            list.AddRange(group);
        }
        foreach (var kind in files.GroupBy(Kind))
        {
            var rest = kind.ToList();
            if (kind.Key != "Screenshots")
                foreach (var series in kind.Where(f => Series(f) is not null).GroupBy(f => Series(f)!.ToLowerInvariant()).Where(g => g.Count() >= 4))
                {
                    var word = series.Key;
                    Put(char.ToUpperInvariant(word[0]) + word[1..], series);
                    rest = rest.Except(series).ToList();
                }
            if (rest.Count >= 2) Put(kind.Key, rest);
        }
        return plan.Where(p => p.Value.Count >= 3).OrderByDescending(p => p.Value.Count).Take(8).ToDictionary();
    }

    public static int Apply(Dictionary<string, List<string>> plan, string root, string log)
    {
        var moves = new List<string[]>();
        foreach (var (name, files) in plan)
        {
            var folder = Path.Combine(root, name);
            if (File.Exists(folder)) continue;
            Directory.CreateDirectory(folder);
            foreach (var file in files)
            {
                var target = Path.Combine(folder, Path.GetFileName(file));
                for (var n = 2; File.Exists(target) || Directory.Exists(target); n++)
                    target = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(file)} {n}{Path.GetExtension(file)}");
                try { File.Move(file, target); moves.Add([file, target]); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
        Directory.CreateDirectory(Path.GetDirectoryName(log)!);
        File.WriteAllText(log, JsonSerializer.Serialize(moves));
        return moves.Count;
    }

    public static int Undo(string log)
    {
        if (!File.Exists(log)) return 0;
        var back = 0;
        foreach (var move in Enumerable.Reverse(JsonSerializer.Deserialize<List<string[]>>(File.ReadAllText(log)) ?? []))
        {
            string from = move[0], to = move[1];
            if (!File.Exists(to) || File.Exists(from)) continue;
            File.Move(to, from);
            back++;
            var parent = Path.GetDirectoryName(to)!;
            if (!Directory.EnumerateFileSystemEntries(parent).Any()) Directory.Delete(parent);
        }
        File.Delete(log);
        return back;
    }

    public static Tool Tool(IReadOnlyList<string> roots, IConfirm confirm, string log) => new("tidy",
        "Tidy a folder into a few folders by what the files are. action: tidy (folder: desktop, documents or downloads) or undo. The user sees the plan before anything moves.",
        Piko.Assistant.Tool.Strings(["action"], "action", "folder"), async (input, _) =>
        {
            string V(string key) => input[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
            if (V("action") == "undo") return new($"Put back {Undo(log)} files.");
            var root = roots.FirstOrDefault(r => Path.GetFileName(Path.TrimEndingDirectorySeparator(r)).Equals(V("folder"), StringComparison.OrdinalIgnoreCase));
            if (root is null) return new("I can tidy Desktop, Documents or Downloads.", true);
            var plan = Plan(Candidates(root, DateTime.UtcNow));
            if (plan.Count == 0) return new("It's already tidy enough: nothing makes a group of three.");
            var summary = string.Join('\n', plan.Select(p => $"{p.Key} ({p.Value.Count}): {string.Join(", ", p.Value.Take(3).Select(Path.GetFileName))}…"));
            if (!await confirm.Ask($"Tidy {Path.GetFileName(root)} like this?", summary + "\n\nNothing is deleted, and you can undo it.")) return new("The user said no.", true);
            return new($"Moved {Apply(plan, root, log)} files. Say \"undo the tidy\" to put them back.");
        });
}
