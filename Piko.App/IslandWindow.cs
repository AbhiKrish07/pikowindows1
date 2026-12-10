using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Piko.Core;

namespace Piko.App;

/// The notch at the top of the main screen: closed, and a peek on hover. Square top, rounded bottom.
sealed class IslandWindow : Window
{
    const int GwlStyle = -16, GwlExStyle = -20;
    const nint WsPopup = unchecked((int)0x80000000), WsVisible = 0x10000000;
    const nint WsExToolWindow = 0x80, WsExTopmost = 0x8, WsExNoActivate = 0x08000000;

    [StructLayout(LayoutKind.Sequential)] struct Point { public int X, Y; }

    [DllImport("user32.dll")] static extern nint SetWindowLongPtrW(nint w, int index, nint value);
    [DllImport("user32.dll")] static extern bool SetWindowPos(nint w, nint after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern int SetWindowRgn(nint w, nint region, bool redraw);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out Point p);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(nint w);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    [DllImport("gdi32.dll")] static extern nint CreateRoundRectRgn(int left, int top, int right, int bottom, int width, int height);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(nint w, int attribute, ref uint value, int size);

    readonly nint handle;
    readonly NowPlaying media;
    readonly Func<int> pocketCount;
    readonly Func<string?> reminder;
    readonly Grid closed = new() { Padding = new Thickness(14, 0, 14, 0), Height = IslandShape.TopHeight, VerticalAlignment = VerticalAlignment.Top };
    readonly Grid peek = new() { Margin = new Thickness(0, IslandShape.TopHeight, 0, 0), Padding = new Thickness(22, 10, 22, 14), ColumnSpacing = 16, Visibility = Visibility.Collapsed };
    readonly Border smallCover = Parts.Cover(), largeCover = Parts.Cover();
    readonly Equalizer equalizer = new() { HorizontalAlignment = HorizontalAlignment.Right };
    readonly TextBlock count = Parts.Label(12, true), title = Parts.Label(16, true), line = Parts.Label(13, opacity: 0.55), pocket = Parts.Label(11, opacity: 0.55);
    readonly Scrubber scrubber;
    readonly Button toggle;
    IslandMode mode = IslandMode.Closed;
    DateTime since = DateTime.MinValue;

    public IslandWindow(NowPlaying media, Func<int> pocketCount, Func<string?> reminder)
    {
        this.reminder = reminder;
        this.media = media;
        this.pocketCount = pocketCount;
        scrubber = new Scrubber(media);
        Title = "Piko island";

        count.HorizontalAlignment = HorizontalAlignment.Right;
        count.VerticalAlignment = smallCover.VerticalAlignment = equalizer.VerticalAlignment = VerticalAlignment.Center;
        smallCover.HorizontalAlignment = HorizontalAlignment.Left;
        closed.Children.Add(smallCover);
        closed.Children.Add(equalizer);
        closed.Children.Add(count);

        toggle = Parts.Round(Parts.Play, "Play or pause", 17 * 1.3, media.Toggle);
        var transport = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(-10, 0, 0, 0) };
        transport.Children.Add(Parts.Round(Parts.Previous, "Previous track", 17, media.Previous));
        transport.Children.Add(toggle);
        transport.Children.Add(Parts.Round(Parts.Next, "Next track", 17, media.Next));
        // Plain symbols here; the circles belong to the ambient screen.
        foreach (Button b in transport.Children)
        {
            b.Background = Parts.White(0);
            b.Height = b.MinHeight = 28;
        }
        pocket.HorizontalAlignment = HorizontalAlignment.Right;
        pocket.VerticalAlignment = VerticalAlignment.Center;
        var bottom = new Grid();
        bottom.Children.Add(transport);
        bottom.Children.Add(pocket);
        var words = new StackPanel { Spacing = 3 };
        words.Children.Add(title);
        words.Children.Add(line);
        words.Children.Add(scrubber);
        words.Children.Add(bottom);
        peek.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        peek.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(words, 1);
        largeCover.VerticalAlignment = VerticalAlignment.Center;
        peek.Children.Add(largeCover);
        peek.Children.Add(words);

        var root = new Grid { Background = Parts.Black(), RequestedTheme = ElementTheme.Dark };
        root.Children.Add(closed);
        root.Children.Add(peek);
        Content = root;

        handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        AppWindow.IsShownInSwitchers = false;
        SetWindowLongPtrW(handle, GwlStyle, WsPopup | WsVisible);
        SetWindowLongPtrW(handle, GwlExStyle, WsExToolWindow | WsExTopmost | WsExNoActivate);
        uint square = 1, none = 0xFFFFFFFE;
        DwmSetWindowAttribute(handle, 33, ref square, 4); // no Windows 11 corner rounding
        DwmSetWindowAttribute(handle, 34, ref none, 4);   // no border line

        media.Changed += Fill;
        Place();
        Fill();

        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(60);
        timer.Tick += (_, _) => Watch();
        timer.Start();
        Closed += (_, _) => { timer.Stop(); media.Changed -= Fill; };
    }

    double Scale => GetDpiForWindow(handle) / 96.0;

    (int X, int Width, int Height) Frame()
    {
        var (w, h, _) = IslandShape.Size(mode);
        var width = (int)(w * Scale);
        return ((GetSystemMetrics(0) - width) / 2, width, (int)(h * Scale));
    }

    void Place()
    {
        var (x, width, height) = Frame();
        SetWindowPos(handle, -1, x, 0, width, height, 0x0010 | 0x0040); // keep focus where it is, show
        var radius = (int)(IslandShape.Size(mode).Radius * Scale);
        // The region starts above the window, so only the bottom corners are round. Windows owns it afterwards.
        SetWindowRgn(handle, CreateRoundRectRgn(0, -radius * 2, width + 1, height + 1, radius * 2, radius * 2), true);
        peek.Visibility = mode == IslandMode.Peek ? Visibility.Visible : Visibility.Collapsed;
    }

    public void SetMode(IslandMode next)
    {
        mode = next;
        since = DateTime.MinValue;
        Place();
        Fill();
    }

    /// Hover for .12 s to peek; leave for .35 s to close.
    void Watch()
    {
        if (Forced) return;
        GetCursorPos(out var p);
        var (x, width, height) = Frame();
        var inside = p.X >= x && p.X < x + width && p.Y >= 0 && p.Y < height + (int)(12 * Scale);
        var wanted = inside ? IslandMode.Peek : IslandMode.Closed;
        if (wanted == mode) since = DateTime.MinValue;
        else if (since == DateTime.MinValue) since = DateTime.UtcNow;
        else if ((DateTime.UtcNow - since).TotalSeconds >= (inside ? IslandShape.HoverDelay : IslandShape.LeaveDelay)) SetMode(wanted);
        if (mode == IslandMode.Peek) Tick();
    }

    /// Screenshots hold a state still.
    public bool Forced { get; set; }

    void Tick()
    {
        var current = media.Lyrics.Song.Line(media.Elapsed);
        line.Text = current is { } i ? media.Lyrics.Song.Lines[i].Text : media.Any ? media.Artist : "Spotify, a browser or any player";
        scrubber.Set(media.Elapsed, media.Duration);
    }

    void Fill()
    {
        smallCover.Visibility = media.Any ? Visibility.Visible : Visibility.Collapsed;
        Parts.Fill(smallCover, media, IslandShape.TopHeight - 6);
        Parts.Fill(largeCover, media, 92);
        equalizer.Visibility = media.Any ? Visibility.Visible : Visibility.Collapsed;
        equalizer.Set(media.Playing);
        count.Visibility = media.Any ? Visibility.Collapsed : Visibility.Visible;
        count.Text = pocketCount().ToString();
        title.Text = media.Any ? media.Title : "Nothing playing";
        pocket.Text = reminder() ?? $"{pocketCount()} in pocket";
        pocket.MaxWidth = 190;
        ((FontIcon)toggle.Content).Glyph = media.Playing ? Parts.Pause : Parts.Play;
        Tick();
    }
}
