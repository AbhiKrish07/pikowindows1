using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Piko.App;

/// Wisp beside the pointer: a small bubble that follows it while you talk, and shows the answer.
/// It never takes the keyboard.
sealed class CursorWisp : Window
{
    [StructLayout(LayoutKind.Sequential)] struct Spot { public int X, Y; }
    [DllImport("user32.dll")] static extern bool GetCursorPos(out Spot at);
    [DllImport("user32.dll")] static extern bool ShowWindow(nint w, int how);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(nint w);
    [DllImport("user32.dll")] static extern nint GetWindowLongPtrW(nint w, int index);
    [DllImport("user32.dll")] static extern nint SetWindowLongPtrW(nint w, int index, nint value);

    readonly TextBlock text = new() { TextWrapping = TextWrapping.Wrap, FontSize = 13, MaxLines = 12, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly DispatcherTimer follow = new() { Interval = TimeSpan.FromMilliseconds(30) };
    readonly nint handle;
    DateTime? until;
    readonly Waveform wave = new();

    public bool Hearing { set => wave.Hearing = value; }

    public CursorWisp()
    {
        Title = "Wisp beside you";
        var body = new StackPanel { Spacing = 4 };
        body.Children.Add(wave);
        body.Children.Add(text);
        Content = new Border { Background = Doodle.Background, RequestedTheme = Doodle.Mode, Padding = new Thickness(14, 10, 14, 10), Child = body };
        text.Foreground = Doodle.Ink;
        var presenter = OverlappedPresenter.CreateForContextMenu();
        presenter.IsAlwaysOnTop = true;
        AppWindow.SetPresenter(presenter);
        AppWindow.IsShownInSwitchers = false;
        handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        SetWindowLongPtrW(handle, -20, GetWindowLongPtrW(handle, -20) | 0x08000000); // never activates
        follow.Tick += (_, _) => Move();
    }

    public void Say(string words, TimeSpan? lasts = null)
    {
        text.Text = words;
        until = lasts is { } time ? DateTime.UtcNow + time : null;
        var scale = GetDpiForWindow(handle) / 96.0;
        var lines = Math.Min(12, words.Length / 38 + words.Count(c => c == '\n') + 1);
        AppWindow.Resize(new((int)(300 * scale), (int)((52 + lines * 19) * scale)));
        Move();
        ShowWindow(handle, 8); // shown without being activated
        follow.Start();
    }

    void Move()
    {
        if (until is { } end && DateTime.UtcNow > end) { Hide(); return; }
        if (!GetCursorPos(out var at)) return;
        var area = DisplayArea.GetFromPoint(new(at.X, at.Y), DisplayAreaFallback.Nearest).WorkArea;
        var size = AppWindow.Size;
        var x = at.X + 18 + size.Width > area.X + area.Width ? at.X - 18 - size.Width : at.X + 18;
        var y = at.Y + 22 + size.Height > area.Y + area.Height ? at.Y - 22 - size.Height : at.Y + 22;
        AppWindow.Move(new(x, y));
    }

    public void Hide()
    {
        follow.Stop();
        AppWindow.Hide();
    }
}
