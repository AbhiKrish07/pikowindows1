using System.Globalization;

namespace Piko.Core;

/// Small helpers that behave as the Swift string calls the Mac app uses.
internal static class Text
{
    static bool IsBlank(char c) => c == '\t' || char.GetUnicodeCategory(c) == UnicodeCategory.SpaceSeparator;

    /// Swift's trimmingCharacters(in: .whitespaces): spaces and tabs, not new lines.
    public static string TrimBlanks(this string s)
    {
        int a = 0, b = s.Length;
        while (a < b && IsBlank(s[a])) a++;
        while (b > a && IsBlank(s[b - 1])) b--;
        return s[a..b];
    }

    public static string Indent(this string s)
    {
        var n = 0;
        while (n < s.Length && (s[n] == ' ' || s[n] == '\t')) n++;
        return s[..n];
    }

    public static string[] Words(this string s) => s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    /// Characters as a person sees them, which is what Swift counts.
    public static IEnumerable<string> Graphemes(this string s)
    {
        var e = StringInfo.GetTextElementEnumerator(s);
        while (e.MoveNext()) yield return (string)e.Current;
    }

    /// Extension of the last part of a "/" separated name, without the dot.
    public static string Extension(string name) => Path.GetExtension(name).TrimStart('.');

    public static long UnixSeconds() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    /// Writes beside the target and moves over it, so a crash cannot leave half a file.
    public static void WriteAtomic(string path, byte[] data)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            File.WriteAllBytes(temp, data);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
