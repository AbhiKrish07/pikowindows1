using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace Piko.App;

/// A muted video of your own behind the desktop icons. It rests while something is full screen.
sealed class LiveWallpaper : Window
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern nint FindWindowW(string? kind, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern nint FindWindowExW(nint parent, nint after, string kind, string? title);
    [DllImport("user32.dll")] static extern nint SendMessageTimeoutW(nint w, uint message, nint wParam, nint lParam, uint flags, uint wait, out nint result);
    [DllImport("user32.dll")] static extern nint SetParent(nint child, nint parent);
    [DllImport("user32.dll")] static extern nint GetWindowLongPtrW(nint w, int index);
    [DllImport("user32.dll")] static extern nint SetWindowLongPtrW(nint w, int index, nint value);
    [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(nint w, uint key, byte alpha, uint flags);
    [DllImport("user32.dll")] static extern bool SetWindowPos(nint w, nint after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);

    readonly MediaPlayer player = new() { IsLoopingEnabled = true, IsMuted = true };
    readonly DispatcherTimer rest = new() { Interval = TimeSpan.FromSeconds(2) };
    public string Path { get; }
    /// False if Windows' desktop could not be found; nothing is shown then.
    public bool Placed { get; private set; }

    public LiveWallpaper(string path)
    {
        Path = path;
        Title = "Piko wallpaper";
        var element = new MediaPlayerElement { Stretch = Stretch.UniformToFill, AreTransportControlsEnabled = false };
        element.SetMediaPlayer(player);
        Content = new Grid { Children = { element } };
        player.Source = MediaSource.CreateFromUri(new Uri(path));
        AppWindow.SetPresenter(OverlappedPresenter.CreateForContextMenu());
        AppWindow.IsShownInSwitchers = false;
        Attach(WinRT.Interop.WindowNative.GetWindowHandle(this));
        if (!Placed) return;
        player.Play();
        rest.Tick += (_, _) =>
        {
            var busy = SHQueryUserNotificationState(out var state) == 0 && state is 2 or 3 or 4;
            if (busy) player.Pause();
            else player.Play();
        };
        rest.Start();
        Closed += (_, _) => { rest.Stop(); player.Dispose(); };
    }

    void Attach(nint window)
    {
        var desktop = FindWindowW("Progman", null);
        if (desktop == 0) return;
        // Asks Explorer for the layer that sits behind the icons.
        SendMessageTimeoutW(desktop, 0x052C, 0xD, 1, 0, 1000, out _);
        int width = GetSystemMetrics(0), height = GetSystemMetrics(1);
        var icons = FindWindowExW(desktop, 0, "SHELLDLL_DefView", null);
        nint parent = desktop, behind = icons;
        if (icons == 0 || (GetWindowLongPtrW(desktop, -20) & 0x00200000) == 0)
        {
            // Windows before 24H2: the layer is a WorkerW next to the one holding the icons.
            nint top = 0, layer = 0;
            while ((top = FindWindowExW(0, top, "WorkerW", null)) != 0 || layer == 0)
            {
                if (top == 0) break;
                if (FindWindowExW(top, 0, "SHELLDLL_DefView", null) != 0) layer = FindWindowExW(0, top, "WorkerW", null);
            }
            if (layer == 0) layer = FindWindowExW(desktop, 0, "WorkerW", null);
            if (layer == 0) return;
            (parent, behind) = (layer, 0);
        }
        SetWindowLongPtrW(window, -16, 0x40000000 | 0x10000000); // a visible child
        SetWindowLongPtrW(window, -20, 0x00080000);
        SetLayeredWindowAttributes(window, 0, 255, 2);
        SetParent(window, parent);
        SetWindowPos(window, behind, 0, 0, width, height, 0x0050);
        Placed = true;
    }
}
