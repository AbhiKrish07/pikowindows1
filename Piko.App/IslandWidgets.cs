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
    /// The four apps holding the most memory.
    public static List<(string Name, long Megabytes)> Biggest() =>
        System.Diagnostics.Process.GetProcesses().GroupBy(p => p.ProcessName)
            .Select(g => (g.Key, g.Sum(p => p.WorkingSet64) / 1048576))
            .OrderByDescending(a => a.Item2).Take(4).ToList();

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

    /// A short message in the closed island.
    Action? offered;

    /// Set by the app: the quick access list was changed here.
    public Action QuickChanged { get; set; } = () => { };
    public bool VolumeNotices { get; set; }
    float lastVolume = -1;

    /// A question in the closed island; clicking it says yes.
    public void Offer(string question, Action yes)
    {
        Notice(question);
        offered = yes;
        noticeUntil = DateTime.UtcNow.AddSeconds(12);
    }

    bool Accept()
    {
        if (offered is not { } yes || !Noticing) return false;
        offered = null;
        noticeUntil = DateTime.UtcNow;
        yes();
        return true;
    }

    public void Notice(string text)
    {
        offered = null;
        notice.Text = text;
        noticeUntil = DateTime.UtcNow.AddSeconds(3.5);
        if (mode != IslandMode.Closed) return;
        Place();
        Fill();
    }

    /// Rebuilding the widgets would lose what is being typed.
    bool Typing => open.XamlRoot is { } at && Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(at) is TextBox;

    bool Noticing => mode == IslandMode.Closed && DateTime.UtcNow < noticeUntil;

    /// Called once a second.
    public void Observe()
    {
        var (now, percent) = Machine.Battery();
        if (primed && now != plugged) Notice(now ? $"Charging{(percent is { } p ? $" · {p}%" : "")}" : "On battery");
        plugged = now;
        if (percent is <= 20 && !now && !warned) { warned = true; Notice($"Battery low · {percent}%"); }
        if (now) warned = false;
        if (VolumeNotices && Mixer.Read() is [var speakers, ..] && speakers.Name == "Speakers")
        {
            if (lastVolume >= 0 && Math.Abs(speakers.Level - lastVolume) > 0.005) Notice($"Volume {Math.Round(speakers.Level * 100)}%");
            lastVolume = speakers.Level;
        }
        var app = Machine.OnCall();
        if (app != call)
        {
            if (app is not null) { callSince = DateTime.UtcNow; Notice($"{app} is using the microphone"); }
            call = app;
            if (call is null && CallRecorder.Recording) _ = CallRecorder.Stop();
            if (call is null) picture?.Close();
            if (call is null && tab == IslandTab.Call) tab = IslandTab.Home;
            if (mode == IslandMode.Open) Open(tab);
        }
        else if (mode == IslandMode.Open && tab == IslandTab.Call) Refresh();
        else if (mode == IslandMode.Open && tab == IslandTab.Home && focusEnds != default && !Typing) Refresh();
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

    CallPicture? picture;

    UIElement Call()
    {
        var panel = new StackPanel { Spacing = 12, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        var time = DateTime.UtcNow - callSince;
        var title = Words(call is null ? "No call" : $"{call}  ·  {(int)time.TotalMinutes:00}:{time.Seconds:00}", 18, true);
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
        buttons.Children.Add(Chip(CallRecorder.Recording ? "● Stop recording" : "Record my mic", CallRecorder.Recording, async () =>
        {
            Notice(CallRecorder.Recording ? await CallRecorder.Stop() : await CallRecorder.Start());
            Refresh();
        }));
        buttons.Children.Add(Chip("Show picture", false, () =>
        {
            var window = CallPicture.Find(call ?? "");
            if (window == 0) { Notice("I couldn't find the call's window"); return; }
            picture?.Close();
            var made = new CallPicture(window);
            if (!made.Working) { made.Close(); Notice("Windows wouldn't show that window"); return; }
            picture = made;
            made.Closed += (_, _) => { if (picture == made) picture = null; };
            made.Activate();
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
            case "files":
                return Listing("Files", store.Items.Where(i => i.Kind == Kind.File).Select(i => (i.Text, (Action)(() => Open(IslandTab.Shelf)))), "Drop a file here");
            case "recent":
                return Listing("Recent saves", store.Items.Select(i => (i.Title, (Action)Pocket)), "Nothing yet");
            case "history":
                return Listing("Copy history", host.Clips.Clips.Select(c => (c.Text, (Action)(async () => await host.Watcher.Copy(c)))), "Nothing yet");
            case "played":
                return Listing("Played today", host.Played().Select(p => ($"{p.Title} · {p.Artist}",
                    (Action)(() => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://open.spotify.com/search/" + Uri.EscapeDataString($"{p.Title} {p.Artist}")) { UseShellExecute = true })))), "Songs you play show up here.");
            case "system":
            {
                var list = Titled("This PC");
                var (_, percent) = Machine.Battery();
                list.Children.Add(Words($"Processor {Machine.Processor()}%", 12));
                list.Children.Add(Words($"Memory {Machine.MemoryUsed()}%", 12));
                list.Children.Add(Words(percent is { } p ? $"Battery {p}%" : "Mains power", 12));
                return list;
            }
            case "tasks-manager":
            {
                var list = Titled("Busiest apps");
                foreach (var (name, megabytes) in Machine.Biggest()) list.Children.Add(Words($"{name}  ·  {megabytes} MB", 11));
                return list;
            }
            case "date":
            {
                var list = Titled(DateTime.Today.ToString("dddd"));
                list.Children.Add(Words(DateTime.Today.Day.ToString(), 44, true));
                list.Children.Add(Words(DateTime.Today.ToString("MMMM"), 12, false, 0.6));
                return list;
            }
            case "own":
                return OwnWidget();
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
            case "sound":
            {
                var list = Titled("Sound");
                foreach (var (name, level, set) in Mixer.Read())
                {
                    var slider = new Slider { Minimum = 0, Maximum = 100, Value = level * 100, MinHeight = 22, Header = Words(name, 10, false, 0.6) };
                    slider.ValueChanged += (_, e) => set((float)(e.NewValue / 100));
                    list.Children.Add(slider);
                }
                if (list.Children.Count == 1) list.Children.Add(Words("No speakers found.", 11, false, 0.55));
                return new ScrollViewer { Content = list };
            }
            case "bluetooth":
            {
                var list = Titled("Bluetooth");
                var names = Words("Looking…", 12);
                names.TextWrapping = TextWrapping.Wrap;
                list.Children.Add(names);
                Bluetooth(names);
                return list;
            }
            case "cat" or "tree" or "heart":
            {
                var (rows, colours) = Widgets.Pictures[id];
                var width = rows.Max(r => r.Length);
                var pixel = Math.Floor(130.0 / Math.Max(width, rows.Length));
                var picture = new Canvas { Width = width * pixel, Height = rows.Length * pixel, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                for (var y = 0; y < rows.Length; y++)
                    for (var x = 0; x < rows[y].Length; x++)
                    {
                        if (!colours.TryGetValue(rows[y][x], out var hex)) continue;
                        var dot = new Microsoft.UI.Xaml.Shapes.Rectangle
                        {
                            Width = pixel, Height = pixel,
                            Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(255, (byte)(hex >> 16), (byte)(hex >> 8), (byte)hex)),
                        };
                        Canvas.SetLeft(dot, x * pixel);
                        Canvas.SetTop(dot, y * pixel);
                        picture.Children.Add(dot);
                    }
                return picture;
            }
            case "quote":
            {
                var line = Words(Widgets.Line(DateTime.Today), 16, true);
                line.TextWrapping = TextWrapping.Wrap;
                line.VerticalAlignment = VerticalAlignment.Center;
                return line;
            }
            default:
                return null;
        }
    }

    static async void Bluetooth(TextBlock into)
    {
        try
        {
            var found = new List<string>();
            foreach (var selector in new[]
            {
                Windows.Devices.Bluetooth.BluetoothDevice.GetDeviceSelectorFromConnectionStatus(Windows.Devices.Bluetooth.BluetoothConnectionStatus.Connected),
                Windows.Devices.Bluetooth.BluetoothLEDevice.GetDeviceSelectorFromConnectionStatus(Windows.Devices.Bluetooth.BluetoothConnectionStatus.Connected),
            })
                foreach (var device in await Windows.Devices.Enumeration.DeviceInformation.FindAllAsync(selector))
                    found.Add(device.Name);
            into.Text = found.Count == 0 ? "Nothing connected." : string.Join('\n', found.Distinct().Take(6));
        }
        catch (Exception) { into.Text = "Bluetooth isn't available."; }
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
