using System.Globalization;

namespace Piko.Core;

/// What went wrong, kept on this PC for beta testers to attach to a report. No notes or keys go in.
public static class CrashLog
{
    public static string File(string folder) => Path.Combine(folder, "crash.log");

    public static void Write(string folder, Exception error, DateTime at)
    {
        try
        {
            Directory.CreateDirectory(folder);
            var path = File(folder);
            if (System.IO.File.Exists(path) && new FileInfo(path).Length > 200_000) System.IO.File.Delete(path);
            // The user's own folder name stays out of it.
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var text = home.Length > 1 ? error.ToString().Replace(home, "~", StringComparison.OrdinalIgnoreCase) : error.ToString();
            System.IO.File.AppendAllText(path, $"{at.ToString("s", CultureInfo.InvariantCulture)}\n{text}\n\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public static string Tail(string folder, int characters = 4000)
    {
        try
        {
            var path = File(folder);
            if (!System.IO.File.Exists(path)) return "";
            var text = System.IO.File.ReadAllText(path);
            return text.Length <= characters ? text : text[^characters..];
        }
        catch (IOException) { return ""; }
    }
}
