namespace Piko.Core;

/// Read-only looks at the PC and at what you ask Wisp for often.
public static class Upkeep
{
    /// The biggest files under a folder, biggest first.
    public static List<(string Path, long Bytes)> Biggest(string folder, int count = 8) =>
        !Directory.Exists(folder) ? [] : new DirectoryInfo(folder)
            .EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 4 })
            .Take(20000).Select(f => (f.FullName, f.Length)).OrderByDescending(f => f.Length).Take(count).ToList();

    /// Things done three times or more, most often first.
    public static List<(string What, int Times)> Habits(IEnumerable<ActionEntry> log) =>
        log.Where(a => a.Ok).GroupBy(a => a.What.ToLowerInvariant()).Where(g => g.Count() >= 3)
            .OrderByDescending(g => g.Count()).Take(6).Select(g => (g.First().What, g.Count())).ToList();
}
