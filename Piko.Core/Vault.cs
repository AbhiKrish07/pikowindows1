using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Piko.Core;

/// Note pages as ordinary Markdown files, kept in step both ways. Port of Vault.swift.
/// Paths in the index always use "/", as on the Mac.
public sealed class Vault(string root)
{
    sealed record Record(string Path, string Text, string? Folder);

    readonly string root = System.IO.Path.GetFullPath(root);
    readonly Dictionary<string, (DateTime Stamp, long Size, string Text)> cache = [];
    /// Files that are there but could not be read just now (locked, too big). They are not "deleted".
    readonly HashSet<string> unreadable = new(StringComparer.OrdinalIgnoreCase);
    string IndexFile => System.IO.Path.Combine(root, ".piko-index.json");
    public string Attachments => System.IO.Path.Combine(root, "attachments");

    const string Forbidden = "/\\:*?\"<>|#^[]";

    public static string FileName(string title)
    {
        var name = string.Concat(title.Graphemes().Select(g =>
            (g.Length == 1 && (Forbidden.Contains(g[0]) || char.IsControl(g[0]))) || g.Contains('\n') || g.Contains('\u2028') || g.Contains('\u2029') ? "-" : g)).TrimBlanks();
        name = name.TrimStart('.');
        name = string.Concat(name.Graphemes().Take(80));
        // Windows drops trailing dots and spaces, and keeps some names for devices.
        name = name.TrimEnd('.', ' ');
        if (Regex.IsMatch(name, @"^(CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³])(\..*)?$", RegexOptions.IgnoreCase)) name = "_" + name;
        return name.Length == 0 ? "Untitled" : name;
    }

    static string Join(string heading, string body) => body.Length == 0 ? heading : heading + "\n" + body;
    static string BodyOf(string text) => new Item(Kind.Note, text).Body;
    static string Stem(string path) => System.IO.Path.GetFileNameWithoutExtension(path);
    static string FolderOf(string path) => path.LastIndexOf('/') is var i && i < 0 ? "" : path[..i];

    string Full(string path) => System.IO.Path.Combine(root, path.Replace('/', System.IO.Path.DirectorySeparatorChar));

    /// The index is data from disk, so it may not point outside the folder.
    bool Inside(string path) => System.IO.Path.GetFullPath(Full(path)).StartsWith(root + System.IO.Path.DirectorySeparatorChar, StringComparison.Ordinal);

    Dictionary<string, string> Scan()
    {
        var found = new Dictionary<string, string>(StringComparer.Ordinal);
        unreadable.Clear();
        var seen = new Dictionary<string, (DateTime, long, string)>();
        void Walk(DirectoryInfo dir)
        {
            foreach (var entry in dir.EnumerateFileSystemInfos())
            {
                // Links could lead anywhere. (OneDrive placeholders are not links and are read.)
                if (entry.Name.StartsWith('.') || entry.Attributes.HasFlag(FileAttributes.Hidden) || entry.LinkTarget is not null) continue;
                if (entry is DirectoryInfo sub)
                {
                    if (sub.Name != "attachments") Walk(sub);
                    continue;
                }
                var file = (FileInfo)entry;
                if (!file.Extension.Equals(".md", StringComparison.OrdinalIgnoreCase)) continue;
                var path = System.IO.Path.GetRelativePath(root, file.FullName).Replace('\\', '/');
                if (file.Length >= 2_000_000) { unreadable.Add(path); continue; }
                if (cache.TryGetValue(path, out var c) && c.Stamp == file.LastWriteTimeUtc && c.Size == file.Length) found[path] = c.Text;
                else
                {
                    try
                    {
                        // Windows editors may save CRLF; Piko's own text uses LF.
                        found[path] = new UTF8Encoding(false, true).GetString(File.ReadAllBytes(file.FullName)).TrimStart('\uFEFF').Replace("\r\n", "\n");
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or DecoderFallbackException)
                    {
                        unreadable.Add(path);
                        continue;
                    }
                }
                seen[path] = (file.LastWriteTimeUtc, file.Length, found[path]);
            }
        }
        Walk(new DirectoryInfo(root));
        cache.Clear();
        foreach (var (k, v) in seen) cache[k] = v;
        return found;
    }

    string FreePath(Item item, ICollection<string> taken)
    {
        var dir = item.Folder is { } f ? FileName(f) + "/" : "";
        var name = FileName(item.Heading);
        var path = dir + name + ".md";
        for (var n = 2; taken.Contains(path.ToLowerInvariant()) || File.Exists(Full(path)); n++) path = $"{dir}{name} {n}.md";
        return path;
    }

    bool Write(string text, string path)
    {
        try
        {
            var file = Full(path);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
            cache.Remove(path);
            Core.Text.WriteAtomic(file, Encoding.UTF8.GetBytes(text));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    static bool TryMove(string from, string to)
    {
        try { File.Move(from, to); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    void Bin(string path)
    {
        var dir = System.IO.Path.Combine(root, ".trash");
        Directory.CreateDirectory(dir);
        TryMove(Full(path), System.IO.Path.Combine(dir, $"{Core.Text.UnixSeconds()}-{Guid.NewGuid().ToString("N")[..4].ToUpperInvariant()} {System.IO.Path.GetFileName(path)}"));
        cache.Remove(path);
    }

    // Swift writes a UUID-keyed dictionary as a flat array: [key, value, key, value, ...].
    Dictionary<Guid, Record> ReadIndex()
    {
        var index = new Dictionary<Guid, Record>();
        try
        {
            if (JsonNode.Parse(File.ReadAllBytes(IndexFile)) is not JsonArray flat) return index;
            for (var i = 0; i + 1 < flat.Count; i += 2)
            {
                var id = Guid.Parse(flat[i]!.GetValue<string>());
                var o = flat[i + 1]!.AsObject();
                var record = new Record(o["path"]!.GetValue<string>(), o["text"]!.GetValue<string>(), o["folder"]?.GetValue<string>());
                if (Inside(record.Path)) index[id] = record;
            }
        }
        catch (Exception e) when (e is IOException or JsonException or FormatException or InvalidOperationException or NullReferenceException or UnauthorizedAccessException)
        {
            index.Clear();
        }
        return index;
    }

    void WriteIndex(Dictionary<Guid, Record> index)
    {
        var flat = new JsonArray();
        foreach (var (id, r) in index)
        {
            flat.Add((JsonNode)id.ToString("D").ToUpperInvariant());
            var o = new JsonObject { ["path"] = r.Path, ["text"] = r.Text };
            if (r.Folder is not null) o["folder"] = r.Folder;
            flat.Add((JsonNode)o);
        }
        Write(flat.ToJsonString(PocketJson.Options), ".piko-index.json");
    }

    /// Brings the folder and the pocket into agreement. Nothing is thrown away for good.
    public void Sync(Store store)
    {
        Directory.CreateDirectory(root);
        var index = ReadIndex();
        var disk = Scan();
        var claimed = new HashSet<string>(index.Values.Select(r => r.Path), StringComparer.Ordinal);
        var items = store.Items.Where(i => i.Kind == Kind.Note).GroupBy(i => i.Id).ToDictionary(g => g.Key, g => g.First());
        var gone = index.Values.Count(r => !disk.ContainsKey(r.Path) && !unreadable.Contains(r.Path));
        // Many files vanishing at once looks like a moved or half-synced folder, not like deleting.
        var suspicious = gone >= 5 && gone * 2 > index.Count;

        foreach (var (id, record) in index.ToList())
        {
            if (unreadable.Contains(record.Path)) continue;
            if (!items.TryGetValue(id, out var item))
            {
                if (disk.TryGetValue(record.Path, out var left) && left == BodyOf(record.Text)) { Bin(record.Path); disk.Remove(record.Path); }
                else claimed.Remove(record.Path);
                index.Remove(id);
                continue;
            }
            var itemChanged = item.Text != record.Text || item.Folder != record.Folder;
            if (!disk.TryGetValue(record.Path, out var content))
            {
                var body = BodyOf(record.Text);
                var moved = body.Length == 0 ? null : disk.FirstOrDefault(p => !claimed.Contains(p.Key) && p.Value == body).Key;
                if (moved is not null)
                {
                    var folder = FolderOf(moved);
                    var text = Join(Stem(moved), disk[moved]);
                    var to = folder.Length == 0 ? null : folder;
                    store.Update(id, i => { i.Text = text; i.Folder = to; });
                    index[id] = new(moved, text, to);
                    claimed.Add(moved);
                }
                else if (!itemChanged && !suspicious)
                {
                    store.Remove(id);
                    index.Remove(id);
                    items.Remove(id);
                }
                else if (Write(item.Body, record.Path))
                {
                    index[id] = new(record.Path, item.Text, item.Folder);
                    disk[record.Path] = item.Body;
                }
                continue;
            }
            var fileChanged = content != BodyOf(record.Text);
            if (fileChanged && !itemChanged)
            {
                var text = Join(item.Heading, content);
                store.Update(id, i => i.Text = text);
                index[id] = new(record.Path, text, item.Folder);
            }
            else if (itemChanged)
            {
                if (fileChanged && content != item.Body &&
                    !Write(content, record.Path[..^System.IO.Path.GetExtension(record.Path).Length] + $" (conflict {Core.Text.UnixSeconds()}).md"))
                    continue; // The other version could not be kept, so do not overwrite it yet.
                var path = record.Path;
                if (item.Heading != new Item(Kind.Note, record.Text).Heading || item.Folder != record.Folder)
                {
                    var wanted = FreePath(item, claimed.Where(p => p != record.Path).Select(p => p.ToLowerInvariant()).ToHashSet());
                    if (!wanted.Equals(record.Path, StringComparison.OrdinalIgnoreCase))
                    {
                        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Full(wanted))!);
                        if (TryMove(Full(record.Path), Full(wanted))) { path = wanted; claimed.Add(path); disk.Remove(record.Path); }
                    }
                }
                if (Write(item.Body, path)) { index[id] = new(path, item.Text, item.Folder); disk[path] = item.Body; }
            }
        }

        foreach (var item in store.Items.Reverse().Where(i => i.Kind == Kind.Note && !index.ContainsKey(i.Id) && !i.IsBlank).ToList())
        {
            var same = (item.Folder is { } f ? FileName(f) + "/" : "") + FileName(item.Heading) + ".md";
            var path = disk.TryGetValue(same, out var there) && there == item.Body && !claimed.Contains(same)
                ? same : FreePath(item, claimed.Select(p => p.ToLowerInvariant()).ToHashSet());
            if (Write(item.Body, path)) { index[item.Id] = new(path, item.Text, item.Folder); claimed.Add(path); disk[path] = item.Body; }
        }

        foreach (var (path, content) in disk.OrderBy(p => p.Key, StringComparer.Ordinal).ToList())
        {
            if (claimed.Contains(path) || !File.Exists(Full(path))) continue;
            var folder = FolderOf(path);
            var item = new Item(Kind.Note, Join(Stem(path), content))
            {
                Folder = folder.Length == 0 ? null : folder,
                Created = new DateTimeOffset(File.GetCreationTimeUtc(Full(path)), TimeSpan.Zero),
            };
            store.Add(item);
            index[item.Id] = new(path, item.Text, item.Folder);
            claimed.Add(path);
        }
        WriteIndex(index);
    }

    /// For "delete everything": removes the files Piko knows about, its bin and its attachments, nothing else.
    public void Wipe()
    {
        foreach (var record in ReadIndex().Values) File.Delete(Full(record.Path));
        foreach (var dir in new[] { System.IO.Path.Combine(root, ".trash"), Attachments })
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        File.Delete(IndexFile);
        cache.Clear();
    }

    /// Only a bare file name inside attachments: a note cannot point the app anywhere else.
    public string? Attachment(string name) =>
        name.Length == 0 || name.StartsWith('.') || name.IndexOfAny(['/', '\\', ':']) >= 0 ? null : System.IO.Path.Combine(Attachments, name);

    /// Saves bytes under a free name and returns the name to embed.
    public string? Attach(byte[] data, string name)
    {
        try
        {
            Directory.CreateDirectory(Attachments);
            var stem = FileName(Stem(name));
            var ext = Core.Text.Extension(name).ToLowerInvariant();
            var free = $"{stem}.{ext}";
            for (var n = 2; File.Exists(System.IO.Path.Combine(Attachments, free)); n++) free = $"{stem} {n}.{ext}";
            Core.Text.WriteAtomic(System.IO.Path.Combine(Attachments, free), data);
            return free;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}
