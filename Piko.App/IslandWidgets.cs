using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Win32;
using Piko.Core;

namespace Piko.App;

/// What the island notices about the PC: power, and whether an app is using the microphone.
static class Machine
{
    [StructLayout(LayoutKind.Sequential)] struct Power { public byte Line, Flag, Percent, Saver; public int Life, FullLife; }
    [StructLayout(LayoutKind.Sequential)] struct Memory { public uint Length, Load; public ulong A, B, C, D, E, F, G; }
    [DllImport("kernel32.dll")] static extern bool GetSystemPowerStatus(out Power status);
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref Memory status);
    [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    static long idleBefore, busyBefore;

    public static (bool Plugged, int? Percent) Battery() =>
        GetSystemPowerStatus(out var p) ? (p.Line == 1, p.Percent <= 100 && (p.Flag & 128) == 0 ? p.Percent : null) : (true, null);

    public static int MemoryUsed()
    {
        var m = new Memory { Length = 64 };
        return GlobalMemoryStatusEx(ref m) ? (int)m.Load : 0;
    }

    /// Share of processor time busy since the last time this was asked.
    public static int Processor()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user)) return 0;
        long total = kernel + user, spentIdle = idle - idleBefore, spent = total - busyBefore;
        (idleBefore, busyBefore) = (idle, total);
        return spent > 0 ? (int)Math.Clamp(100 - spentIdle * 100 / spent, 0, 100) : 0;
    }

    /// The app using the microphone right now, from Windows' own privacy record, or null.
    public static string? OnCall()
    {
        const string store = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";
        try
        {
            foreach (var path in new[] { store, store + @"\NonPackaged" })
            {
                using var key = Registry.CurrentUser.OpenSubKey(path);
                if (key is null) continue;
                foreach (var name in key.GetSubKeyNames())
                {
                    if (name == "NonPackaged" || name.Contains("Piko", StringComparison.OrdinalIgnoreCase) || name.Contains("SpeechRuntime", StringComparison.OrdinalIgnoreCase)) continue;
                    using var app = key.OpenSubKey(name);
                    if (app?.GetValue("LastUsedTimeStop") is long stop && stop == 0 && app.GetValue("LastUsedTimeStart") is long start && start != 0)
                        return Widgets.CallApp(name);
                }
            }
        }
        catch (Exception e) when (e is System.Security.SecurityException or IOException) { }
        return null;
    }
}

/// Mutes the microphone for every app, through Windows' own volume control.
static class Microphone
{
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class Enumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDevices
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int state, out nint list);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int context, nint parameters, [MarshalAs(UnmanagedType.IUnknown)] out object made);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IVolume
    {
        // The first eleven are only here to keep SetMute and GetMute in their places.
        [PreserveSig] int A(); [PreserveSig] int B(); [PreserveSig] int C(); [PreserveSig] int D(); [PreserveSig] int E(); [PreserveSig] int F();
        [PreserveSig] int G(); [PreserveSig] int H(); [PreserveSig] int I(); [PreserveSig] int J(); [PreserveSig] int K();
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, nint context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    static IVolume? Volume()
    {
        try
        {
            var devices = (IDevices)new Enumerator();
            if (devices.GetDefaultAudioEndpoint(1, 2, out var device) != 0) return null;
            var iid = typeof(IVolume).GUID;
            return device.Activate(ref iid, 23, 0, out var made) == 0 ? (IVolume)made : null;
        }
        catch (Exception e) when (e is COMException or InvalidCastException) { return null; }
    }

    public static bool Muted => Volume() is { } v && v.GetMute(out var muted) == 0 && muted;
    public static void Toggle() { if (Volume() is { } v && v.GetMute(out var muted) == 0) v.SetMute(!muted, 0); }
}

sealed partial class IslandWindow
{
    static readonly HttpClient Web = new() { Timeout = TimeSpan.FromSeconds(10) };
    readonly TextBlock notice = Parts.Label(12, true);
    DateTime noticeUntil, focusEnds;
    string? call;
    DateTime callSince;
    bool plugged = true, warned, primed;
    string lastNoticed = "", weather = "", weatherFor = "";
    DateTime weatherAt;
    double lastHeight;

    /// A short message in the closed island.
    public void Notice(string text)
    {
        notice.Text = text;
        noticeUntil = DateTime.UtcNow.AddSeconds(3.5);
        if (mode != IslandMode.Closed) return;
        Place();
        Fill();
    }

    bool Noticing => mode == IslandMode.Closed && DateTime.UtcNow < noticeUntil;

    /// Called once a second.
    public void Observe()
    {
        var (now, percent) = Machine.Battery();
        if (primed && now != plugged) Notice(now ? $"Charging{(percent is { } p ? $" · {p}%" : "")}" : "On battery");
        plugged = now;
        if (percent is <= 20 && !now && !warned) { warned = true; Notice($"Battery low · {percent}%"); }
        if (now) warned = false;
        var app = Machine.OnCall();
        if (app != call)
        {
            if (app is not null) { callSince = DateTime.UtcNow; Notice($"{app} is using the microphone"); }
            call = app;
            if (call is null && tab == IslandTab.Call) tab = IslandTab.Home;
            if (mode == IslandMode.Open) Open(tab);
        }
        else if (mode == IslandMode.Open && tab == IslandTab.Call) Refresh();
        var song = media.Any ? $"{media.Title} · {media.Artist}" : "";
        if (primed && song.Length > 0 && song != lastNoticed && media.Playing) Notice($"♪ {song}");
        lastNoticed = song;
        if (focusEnds != default && DateTime.UtcNow >= focusEnds) { focusEnds = default; Notice("Focus time is up"); }
        if (noticeUntil != default && DateTime.UtcNow >= noticeUntil)
        {
            noticeUntil = default;
            if (mode == IslandMode.Closed) { Place(); Fill(); }
        }
        primed = true;
    }

    UIElement Call()
    {
        var panel = new StackPanel { Spacing = 12, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        var time = DateTime.UtcNow - callSince;
        var title = Words($"{call ?? "No call"}  ·  {(int)time.TotalMinutes:00}:{time.Seconds:00}", 18, true);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        panel.Children.Add(title);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center };
        buttons.Children.Add(Chip(Microphone.Muted ? "Unmute microphone" : "Mute microphone", Microphone.Muted, () => { Microphone.Toggle(); Refresh(); }));
        buttons.Children.Add(Chip("Call note", false, () =>
        {
            host!.Store.Add(new Item(Kind.Note, $"Call with {call} · {DateTime.Now:g}\n\n"));
            SetMode(IslandMode.Closed);
            host.Pocket();
        }));
        panel.Children.Add(buttons);
        return Tile(panel);
    }

    StackPanel Titled(string title)
    {
        var list = new StackPanel { Spacing = 3 };
        list.Children.Add(Words(title, 13, true));
        return list;
    }

    UIElement Listing(string title, IEnumerable<(string Text, Action Run)> rows, string empty)
    {
        var list = Titled(title);
        foreach (var (text, run) in rows.Take(4))
        {
            var row = Words(text.ReplaceLineEndings(" "), 12);
            row.Tapped += (_, e) => { e.Handled = true; run(); };
            list.Children.Add(row);
        }
        if (list.Children.Count == 1) list.Children.Add(Words(empty, 11, false, 0.55));
        return list;
    }

    UIElement? Extra(string id)
    {
        var store = host!.Store;
        void Pocket() { SetMode(IslandMode.Closed); host.Pocket(); }
        switch (id)
        {
            case "today":
                return Listing("Today", store.Items.Where(i => i.Kind == Kind.Reminder && !i.Done && i.Due is { } d && d.LocalDateTime.Date <= DateTime.Today)
                    .OrderBy(i => i.Due).Select(i => ($"{i.Due!.Value.LocalDateTime:t}  {i.Text}", (Action)Pocket)), "Nothing due today.");
            case "files":
                return Listing("Files", store.Items.Where(i => i.Kind == Kind.File).Select(i => (i.Text, (Action)(() => Open(IslandTab.Shelf)))), "Drop a file here");
            case "recent":
                return Listing("Recent saves", store.Items.Select(i => (i.Title, (Action)Pocket)), "Nothing yet");
            case "history":
                return Listing("Copy history", host.Clips.Clips.Select(c => (c.Text, (Action)(async () => await host.Watcher.Copy(c)))), "Nothing yet");
            case "note":
            {
                var list = Titled("Quick note");
                var entry = new TextBox { PlaceholderText = "Type and press Enter", FontSize = 12, MinHeight = 30 };
                entry.KeyDown += (_, e) =>
                {
                    if (e.Key != Windows.System.VirtualKey.Enter || entry.Text.Trim().Length == 0) return;
                    store.Add(new Item(Kind.Note, entry.Text.Trim()));
                    entry.Text = "";
                    Notice("Saved");
                };
                list.Children.Add(entry);
                return list;
            }
            case "focus":
            {
                var list = Titled("Focus");
                var left = focusEnds == default ? TimeSpan.Zero : focusEnds - DateTime.UtcNow;
                list.Children.Add(Words(focusEnds == default ? "Ready" : $"{(int)left.TotalMinutes:00}:{Math.Max(0, left.Seconds):00} left", 22, true));
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
                if (focusEnds == default)
                    foreach (var minutes in new[] { 15, 25, 50 })
                        row.Children.Add(Chip($"{minutes} min", false, () => { focusEnds = DateTime.UtcNow.AddMinutes(minutes); Refresh(); }));
                else row.Children.Add(Chip("Stop", false, () => { focusEnds = default; Refresh(); }));
                list.Children.Add(row);
                return list;
            }
            case "apps":
                return Listing("Quick access", host.Quick().Select(q => (q, (Action)(() => Launch(q)))), "Add addresses or apps in Settings.");
            case "system":
            {
                var list = Titled("This PC");
                var (_, percent) = Machine.Battery();
                list.Children.Add(Words($"Processor {Machine.Processor()}%", 12));
                list.Children.Add(Words($"Memory {Machine.MemoryUsed()}%", 12));
                list.Children.Add(Words(percent is { } p ? $"Battery {p}%" : "Mains power", 12));
                return list;
            }
            case "weather":
            {
                var list = Titled("Weather");
                var city = host.City();
                if (city.Length == 0) list.Children.Add(Words("Set your city in Settings.", 11, false, 0.55));
                else
                {
                    list.Children.Add(Words(weather.Length > 0 && weatherFor == city ? weather : "Looking…", 14, true));
                    if (weatherFor != city || DateTime.UtcNow - weatherAt > TimeSpan.FromMinutes(20)) LoadWeather(city);
                }
                return list;
            }
            case "month":
            {
                var today = DateTime.Today;
                var grid = new Grid { RowSpacing = 1 };
                for (var i = 0; i < 7; i++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var cells = Widgets.Month(today.Year, today.Month);
                for (var i = 0; i < cells.Count; i++)
                {
                    if (i % 7 == 0) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    if (cells[i] == 0) continue;
                    var day = Words(cells[i].ToString(), 10, cells[i] == today.Day, cells[i] == today.Day ? 1 : 0.6);
                    day.HorizontalAlignment = HorizontalAlignment.Center;
                    Grid.SetColumn(day, i % 7);
                    Grid.SetRow(day, i / 7);
                    grid.Children.Add(day);
                }
                var list = Titled(today.ToString("MMMM"));
                list.Children.Add(grid);
                return list;
            }
            case "analog":
            {
                var face = new Grid { Width = 110, Height = 110, HorizontalAlignment = HorizontalAlignment.Center };
                face.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse { Stroke = Parts.White(0.4), StrokeThickness = 3 });
                var now = DateTime.Now;
                foreach (var (turn, length, thick) in new[] { ((now.Hour % 12 + now.Minute / 60.0) / 12, 28.0, 4.0), (now.Minute / 60.0, 42, 3) })
                    face.Children.Add(new Microsoft.UI.Xaml.Shapes.Line
                    {
                        X1 = 55, Y1 = 55, X2 = 55 + Math.Sin(turn * Math.Tau) * length, Y2 = 55 - Math.Cos(turn * Math.Tau) * length,
                        Stroke = Parts.White(), StrokeThickness = thick,
                    });
                return face;
            }
            default:
                return null;
        }
    }

    async void LoadWeather(string city)
    {
        weatherFor = city;
        weatherAt = DateTime.UtcNow;
        var found = await Widgets.Weather(Web, city);
        weather = found is { } w ? $"{w.Now}\n{w.Place}" : "Couldn't find that.";
        if (mode == IslandMode.Open && tab == IslandTab.Home) Refresh();
    }

    /// An address or a program the person added in Settings.
    static void Launch(string what)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(what) { UseShellExecute = true }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or FileNotFoundException) { System.Diagnostics.Debug.WriteLine(e); }
    }
}
