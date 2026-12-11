using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Piko.Assistant;
using Piko.Core;

namespace Piko.App;

/// "Put Chrome and Notepad side by side": moves the windows of apps that are already open.
static class SplitScreen
{
    [StructLayout(LayoutKind.Sequential)] struct Rectangle { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] static extern bool SystemParametersInfoW(uint action, uint size, ref Rectangle area, uint flags);
    [DllImport("user32.dll")] static extern bool SetWindowPos(nint w, nint after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern bool ShowWindow(nint w, int how);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint w);

    public static Tool Tool => new("split_screen",
        "Arrange open app windows. apps = names separated by commas, left to right (up to 4). side = left, right or full, only for one app.",
        Piko.Assistant.Tool.Strings(["apps"], "apps", "side"), (input, _) =>
        {
            string V(string key) => input[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
            var names = V("apps").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(4).ToList();
            if (names.Count == 0) return Task.FromResult(new ToolResult("Which apps?", true));
            var text = Place(names, V("side"));
            return Task.FromResult(new ToolResult(text.Length > 0 ? text : "None of those are open.", text.Length == 0));
        });

    /// Puts the open windows side by side. Returns what happened, or "" if none were found.
    public static string Place(IReadOnlyList<string> names, string side)
    {
        var area = new Rectangle();
        SystemParametersInfoW(0x30, 0, ref area, 0);
        int width = area.Right - area.Left, height = area.Bottom - area.Top;
        var places = side switch
        {
            "top" => [(area.Left, area.Top, width, height / 2)],
            "bottom" => [(area.Left, area.Top + height / 2, width, height - height / 2)],
            _ => Layout.Split(names.Count, side, area.Left, area.Top, width, height),
        };
        var done = new List<string>();
        var missing = new List<string>();
        foreach (var (name, place) in names.Zip(places))
        {
            if (Apps.Running(name) is not { } found) { missing.Add(name); continue; }
            ShowWindow(found.MainWindowHandle, 9);
            SetWindowPos(found.MainWindowHandle, 0, place.Item1, place.Item2, place.Item3, place.Item4, 0x0004);
            SetForegroundWindow(found.MainWindowHandle);
            done.Add(name);
        }
        return done.Count == 0 ? "" : $"Arranged {string.Join(" and ", done)}." + (missing.Count > 0 ? $" Not open: {string.Join(", ", missing)}." : "");
    }
}

/// Keyboard and click sounds. The hook only learns that some key went down or up, never which one.
sealed class Sounds : IDisposable
{
    delegate nint Hook(int code, nint message, nint data);
    [DllImport("user32.dll")] static extern nint SetWindowsHookExW(int kind, Hook hook, nint module, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern nint GetModuleHandleW(string? name);
    [DllImport("winmm.dll")] static extern bool PlaySoundW(nint sound, nint module, uint flags);

    readonly Dictionary<SoundEvent, nint[]> made = [];
    readonly Hook keys, mouse;
    readonly nint keyHook, mouseHook;
    int next;

    public Sounds(SoundPack pack)
    {
        // Held in unmanaged memory: Windows reads it while it plays, after the call returns.
        foreach (var sound in Enum.GetValues<SoundEvent>())
            made[sound] = Enumerable.Range(0, SoundSynth.Variants).Select(i =>
            {
                var wav = SoundSynth.Wav(pack, sound, i);
                var memory = Marshal.AllocHGlobal(wav.Length);
                Marshal.Copy(wav, 0, memory, wav.Length);
                return memory;
            }).ToArray();
        var keyboard = SoundSynth.IsKeyboard(pack);
        var down = false;
        keys = (code, message, data) =>
        {
            // Holding a key repeats the message; one press, one sound.
            if (code >= 0 && message is 0x100 && !down) { down = true; Play(SoundEvent.Key); }
            else if (code >= 0 && message is 0x101) { down = false; if (keyboard) Play(SoundEvent.Release); }
            return CallNextHookEx(0, code, message, data);
        };
        mouse = (code, message, data) =>
        {
            if (code >= 0 && message is 0x201) Play(SoundEvent.Click);
            return CallNextHookEx(0, code, message, data);
        };
        keyHook = SetWindowsHookExW(13, keys, GetModuleHandleW(null), 0);
        mouseHook = SetWindowsHookExW(14, mouse, GetModuleHandleW(null), 0);
    }

    void Play(SoundEvent sound) => PlaySoundW(made[sound][next++ % SoundSynth.Variants], 0, 0x0004 | 0x0001 | 0x0002);

    public void Dispose()
    {
        UnhookWindowsHookEx(keyHook);
        UnhookWindowsHookEx(mouseHook);
        PlaySoundW(0, 0, 0);
        foreach (var memory in made.Values.SelectMany(m => m)) Marshal.FreeHGlobal(memory);
        made.Clear();
    }
}
