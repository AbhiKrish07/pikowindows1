using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage;
using Windows.Storage.FileProperties;

namespace Piko.App;

/// A slim dock down the right edge: Start, your apps, what is open, the song, sound and the time.
/// It sits beside Windows' taskbar and changes nothing about it.
sealed class DockWindow : Window
{
    [DllImport("user32.dll")] static extern nint SetWindowLongPtrW(nint w, int index, nint value);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(nint w);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint w);
    [DllImport("user32.dll")] static extern bool IsIconic(nint w);
    [DllImport("user32.dll")] static extern bool ShowWindow(nint w, int how);
    [DllImport("user32.dll")] static extern void keybd_event(byte key, byte scan, uint flags, nint extra);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(nint w, int attribute, ref uint value, int size);

    readonly NowPlaying media;
    readonly Func<List<string>> pinned;
    readonly StackPanel stack = new() { Padding = new Thickness(6, 8, 6, 8), Spacing = 4, Background = Parts.Black(), RequestedTheme = ElementTheme.Dark };
    readonly Dictionary<string, BitmapImage> icons = [];
    readonly nint handle;
    string shown = "";

    public DockWindow(NowPlaying media, Func<List<string>> pinned)
    {
        this.media = media;
        this.pinned = pinned;
        Title = "Piko dock";
        Content = stack;
        handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var presenter = OverlappedPresenter.CreateForContextMenu();
        presenter.IsAlwaysOnTop = true;
        AppWindow.SetPresenter(presenter);
        AppWindow.IsShownInSwitchers = false;
        SetWindowLongPtrW(handle, -20, 0x08000000 | 0x80 | 0x8); // never takes the keyboard
        uint round = 2;
        DwmSetWindowAttribute(handle, 33, ref round, 4);
        Tick();
        AppWindow.Show(false);
    }

    static List<(string Path, nint Window)> Open()
    {
        var found = new List<(string, nint)>();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (process.Id == Environment.ProcessId || process.MainWindowHandle == 0 || process.MainWindowTitle.Length == 0) continue;
                    if (process.MainModule?.FileName is { } path && found.All(f => !f.Item1.Equals(path, StringComparison.OrdinalIgnoreCase))
                        && !path.EndsWith("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase) && !path.EndsWith("TextInputHost.exe", StringComparison.OrdinalIgnoreCase))
                        found.Add((path, process.MainWindowHandle));
                }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { } // run as administrator, or just closed
            }
        }
        return found.Take(8).ToList();
    }

    public void Tick()
    {
        var open = Open();
        var mine = pinned().Take(5).ToList();
        var now = string.Join('|', open.Select(o => o.Path)) + "#" + string.Join('|', mine) + media.Title + media.Playing + DateTime.Now.ToString("g");
        if (now == shown) return;
        shown = now;
        stack.Children.Clear();

        stack.Children.Add(Square(new FontIcon { Glyph = "", FontSize = 18 }, "Start", () => { keybd_event(0x5B, 0, 0, 0); keybd_event(0x5B, 0, 2, 0); }));
        var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        stack.Children.Add(Square(Icon(explorer), "File Explorer", () => Launch(explorer)));
        foreach (var item in mine) stack.Children.Add(Square(Icon(item), item, () => Launch(item)));
        stack.Children.Add(Line());
        foreach (var (path, window) in open)
        {
            var face = new StackPanel { Spacing = 2 };
            face.Children.Add(Icon(path));
            face.Children.Add(new Border { Width = 8, Height = 3, CornerRadius = new CornerRadius(1.5), Background = Parts.White(0.8) });
            stack.Children.Add(Square(face, Path.GetFileNameWithoutExtension(path), () =>
            {
                if (IsIconic(window)) ShowWindow(window, 9);
                SetForegroundWindow(window);
            }));
        }
        stack.Children.Add(Line());
        var count = 5 + mine.Count + open.Count;
        if (media.Any)
        {
            var cover = Parts.Cover();
            Parts.Fill(cover, media, 30);
            stack.Children.Add(Square(cover, media.Title, async () => await media.Next()));
            stack.Children.Add(Square(new FontIcon { Glyph = media.Playing ? Parts.Pause : Parts.Play, FontSize = 14 }, "Play or pause", async () => await media.Toggle()));
            count += 2;
        }
        stack.Children.Add(Square(new FontIcon { Glyph = "", FontSize = 15 }, "Sound settings", () => Launch("ms-settings:sound")));
        var clock = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        foreach (var (text, size, opacity) in new[] { (DateTime.Now.ToString("HH:mm"), 11.0, 1.0), (DateTime.Now.ToString("d MMM"), 9, 0.6) })
        {
            var label = Parts.Label(size, size > 10, opacity);
            label.Text = text;
            label.HorizontalAlignment = HorizontalAlignment.Center;
            clock.Children.Add(label);
        }
        stack.Children.Add(clock);

        var scale = GetDpiForWindow(handle) / 96.0;
        var area = DisplayArea.Primary.WorkArea;
        int width = (int)(52 * scale), height = Math.Min(area.Height - 20, (int)((count * 44 + 20) * scale));
        AppWindow.MoveAndResize(new(area.X + area.Width - width - (int)(6 * scale), area.Y + (area.Height - height) / 2, width, height));
    }

    static Border Line() => new() { Height = 1, Margin = new Thickness(6, 3, 6, 3), Background = Parts.White(0.18) };

    static Button Square(UIElement face, string name, Action run)
    {
        var button = new Button { Content = face, Width = 40, Height = 40, Padding = new Thickness(0), Background = Parts.White(0), BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(10) };
        ToolTipService.SetToolTip(button, name);
        button.Click += (_, _) => run();
        return button;
    }

    static void Launch(string what)
    {
        try { Process.Start(new ProcessStartInfo(what) { UseShellExecute = true }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or FileNotFoundException) { Debug.WriteLine(e); }
    }

    /// The program's own icon, or a plain one for a web address.
    UIElement Icon(string path)
    {
        if (!Path.IsPathFullyQualified(path) || !File.Exists(path))
            return new FontIcon { Glyph = path.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? "" : "", FontSize = 18 };
        if (!icons.TryGetValue(path, out var picture))
        {
            icons[path] = picture = new BitmapImage();
            _ = Load(path, picture);
        }
        return new Image { Source = picture, Width = 26, Height = 26 };
    }

    static async Task Load(string path, BitmapImage into)
    {
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            using var thumbnail = await file.GetThumbnailAsync(ThumbnailMode.SingleItem, 48);
            if (thumbnail is not null) await into.SetSourceAsync(thumbnail);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or COMException) { Debug.WriteLine(e); }
    }
}
