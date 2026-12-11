using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Piko.App;

/// The call, live, in a small window that stays on top. Windows draws it from the call's own window;
/// Piko never reads or records the picture. A minimised call window shows its last frame.
sealed class CallPicture : Window
{
    [StructLayout(LayoutKind.Sequential)] struct Box { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct Extent { public int Width, Height; }
    [StructLayout(LayoutKind.Sequential)] struct Look { public uint Flags; public Box To, From; public byte Opacity; public int Visible, ClientOnly; }
    [DllImport("dwmapi.dll")] static extern int DwmRegisterThumbnail(nint to, nint from, out nint id);
    [DllImport("dwmapi.dll")] static extern int DwmUnregisterThumbnail(nint id);
    [DllImport("dwmapi.dll")] static extern int DwmUpdateThumbnailProperties(nint id, ref Look look);
    [DllImport("dwmapi.dll")] static extern int DwmQueryThumbnailSourceSize(nint id, out Extent size);
    [DllImport("user32.dll")] static extern bool GetClientRect(nint window, out Box box);

    nint thumbnail;
    readonly nint handle;

    /// The call app's window, or 0.
    public static nint Find(string app)
    {
        string[] names = app switch
        {
            "Teams" => ["ms-teams", "Teams"],
            "Browser call" => ["msedge", "chrome", "firefox", "brave"],
            _ => [app],
        };
        foreach (var name in names)
            foreach (var process in Process.GetProcessesByName(name))
                if (process.MainWindowHandle != 0) return process.MainWindowHandle;
        return 0;
    }

    public CallPicture(nint source)
    {
        Title = "Piko call";
        Content = new Grid { Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Black) };
        handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        ((OverlappedPresenter)AppWindow.Presenter).IsAlwaysOnTop = true;
        this.Size(420, 270);
        if (DwmRegisterThumbnail(handle, source, out thumbnail) != 0) thumbnail = 0;
        SizeChanged += (_, _) => Fit();
        Activated += (_, _) => Fit();
        Closed += (_, _) => { if (thumbnail != 0) DwmUnregisterThumbnail(thumbnail); thumbnail = 0; };
    }

    public bool Working => thumbnail != 0;

    void Fit()
    {
        if (thumbnail == 0 || !GetClientRect(handle, out var area) || DwmQueryThumbnailSourceSize(thumbnail, out var size) != 0 || size.Width <= 0 || size.Height <= 0) return;
        var scale = Math.Min((double)area.Right / size.Width, (double)area.Bottom / size.Height);
        int w = (int)(size.Width * scale), h = (int)(size.Height * scale), x = (area.Right - w) / 2, y = (area.Bottom - h) / 2;
        var look = new Look { Flags = 0x1 | 0x4 | 0x8, To = new Box { Left = x, Top = y, Right = x + w, Bottom = y + h }, Opacity = 255, Visible = 1 };
        DwmUpdateThumbnailProperties(thumbnail, ref look);
    }
}
