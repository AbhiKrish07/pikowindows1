using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Piko.Assistant;
using Microsoft.UI.Xaml.Media;
using Piko.Core;

namespace Piko.App;

/// The notch at the top of the main screen: closed, and a peek on hover. Square top, rounded bottom.
sealed partial class IslandWindow : Window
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
    readonly TextBlock heading = Parts.Label(12, true);
    bool titled;
    readonly Button toggle;
    IslandMode mode = IslandMode.Closed;
    readonly Grid card = new() { Margin = new Thickness(14, IslandShape.TopHeight, 14, 14), RowSpacing = 7, Visibility = Visibility.Collapsed };
    /// The rainbow around the sides and bottom while Claude is asking.
    readonly Border glow = new() { BorderThickness = new Thickness(4, 0, 4, 4), CornerRadius = new CornerRadius(0, 0, 20, 20), IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    string asking = "";
    Grid rootGrid = null!;
    string lastSong = "";

    public void Connect(IslandHost host) => Attach(host, rootGrid);

    void Focusable(bool yes) => SetWindowLongPtrW(handle, GwlExStyle, WsExToolWindow | WsExTopmost | (yes ? 0 : WsExNoActivate));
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
        notice.HorizontalAlignment = HorizontalAlignment.Center;
        notice.VerticalAlignment = VerticalAlignment.Center;
        notice.MaxWidth = 350;
        closed.Children.Add(notice);
        heading.HorizontalAlignment = HorizontalAlignment.Center;
        heading.VerticalAlignment = VerticalAlignment.Center;
        heading.Margin = new Thickness(32, 0, 32, 0);
        closed.Children.Add(heading);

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
        root.Children.Add(card);
        var ring = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(1, 0) };
        int[] rainbow = [0x52E5FF, 0x4BFF8A, 0xFFE05A, 0xFF8A3D, 0xFF4DA0, 0xB77BFF, 0x52E5FF];
        for (var i = 0; i < rainbow.Length; i++) ring.GradientStops.Add(new GradientStop { Color = Draw.Rgb(rainbow[i]), Offset = i / 6.0 });
        glow.BorderBrush = ring;
        root.Children.Add(glow);
        Content = root;
        rootGrid = root;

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
        timer.Tick += (_, _) => { Watch(); Glass(); };
        timer.Start();
        Closed += (_, _) => { timer.Stop(); media.Changed -= Fill; };
    }

    double Scale => GetDpiForWindow(handle) / 96.0;

    /// The Agents tab is narrower and taller, as on the Mac.
    double Widest => (screenArea.Width > 0 ? screenArea.Width : GetSystemMetrics(0)) / Scale - 40;

    List<List<string>> HomeRows() => Widgets.Rows(host!.Widgets(), Widest);

    (double Width, double Height, double Radius) Shape
    {
        get
        {
            if (Noticing) return (460 * noticeWidth, IslandShape.TopHeight + 7, 12);
            if (mode != IslandMode.Open)
            {
                var (usual, tall, round) = IslandShape.Size(mode);
                if (mode == IslandMode.Closed && media.Any) usual = Math.Max(usual, 300);
                return (usual * (mode == IslandMode.Closed ? restWidth : hoverWidth), tall, round);
            }
            if (tab == IslandTab.Agents) return (640, 38 + 520, 28);
            if (tab == IslandTab.Web) return (900, 38 + 540, 28);
            var (width, height, radius) = IslandShape.Size(mode);
            if (tab != IslandTab.Home || host is null) return (width, height, radius);
            var rows = HomeRows();
            if (rows.Count == 0) return (width, height, radius);
            var shrunk = rows.Sum(r => 162 * (1 - Widgets.Fit(r, Widest)));
            return (Math.Max(620, rows.Max(r => Widgets.Total(r) * Widgets.Fit(r, Widest))), height + 169 * (rows.Count - 1) - shrunk, radius);
        }
    }

    (int X, int Width, int Height) Frame()
    {
        var (w, h, _) = Shape;
        var width = (int)(w * Scale);
        if (screenArea.Width == 0 || !Follow) screenArea = new(0, 0, GetSystemMetrics(0), GetSystemMetrics(1));
        return (screenArea.X + (screenArea.Width - width) / 2, width, (int)(h * Scale));
    }

    bool pill;
    /// Move to whichever screen the pointer is on.
    public bool Follow { get; set; }
    Windows.Graphics.RectInt32 screenArea;

    public bool Pill
    {
        get => pill;
        set
        {
            if (pill == value) return;
            pill = value;
            Place();
        }
    }

    void Place()
    {
        var (x, width, height) = Frame();
        var drop = Pill ? (int)(7 * Scale) : 0;
        SetWindowPos(handle, -1, x, screenArea.Y + drop, width, height, 0x0010 | 0x0040); // keep focus where it is, show
        var radius = (int)((Pill && mode == IslandMode.Closed ? Shape.Height / 2 : Shape.Radius) * Scale);
        // The region starts above the window, so only the bottom corners are round. Windows owns it afterwards.
        SetWindowRgn(handle, CreateRoundRectRgn(0, Pill ? 0 : -radius * 2, width + 1, height + 1, radius * 2, radius * 2), true);
        peek.Visibility = mode == IslandMode.Peek ? Visibility.Visible : Visibility.Collapsed;
        card.Visibility = glow.Visibility = mode == IslandMode.Ask ? Visibility.Visible : Visibility.Collapsed;
        open.Visibility = mode == IslandMode.Open ? Visibility.Visible : Visibility.Collapsed;
        closed.Visibility = mode == IslandMode.Open ? Visibility.Collapsed : Visibility.Visible;
    }

    public void SetMode(IslandMode next)
    {
        if (mode == IslandMode.Open && next != IslandMode.Open) Focusable(false);
        mode = next;
        since = DateTime.MinValue;
        Place();
        Fill();
    }

    /// Hover for .12 s to peek; leave for .35 s to close.
    void Watch()
    {
        if (Forced || mode is IslandMode.Ask or IslandMode.Open) return;
        GetCursorPos(out var p);
        if (Follow && mode == IslandMode.Closed)
        {
            var there = Microsoft.UI.Windowing.DisplayArea.GetFromPoint(new(p.X, p.Y), Microsoft.UI.Windowing.DisplayAreaFallback.Nearest).OuterBounds;
            if (there.X != screenArea.X || there.Y != screenArea.Y)
            {
                screenArea = there;
                Place();
            }
        }
        var (x, width, height) = Frame();
        var inside = p.X >= x && p.X < x + width && p.Y >= screenArea.Y && p.Y < screenArea.Y + height + (int)(12 * Scale);
        var wanted = inside ? IslandMode.Peek : IslandMode.Closed;
        if (wanted == mode) since = DateTime.MinValue;
        else if (since == DateTime.MinValue) since = DateTime.UtcNow;
        else if ((DateTime.UtcNow - since).TotalSeconds >= (inside ? IslandShape.HoverDelay : IslandShape.LeaveDelay)) SetMode(wanted);
        if (mode == IslandMode.Peek) Tick();
    }

    /// Claude Code's question, or null when none is waiting. The whole request can be read first.
    public void ShowAsk(Approval? ask, int waiting, Action<string, bool> answer)
    {
        if (ask is null)
        {
            asking = "";
            if (mode == IslandMode.Ask) SetMode(IslandMode.Closed);
            return;
        }
        if (ask.Id == asking) return;
        asking = ask.Id;
        card.Children.Clear();
        card.RowDefinitions.Clear();
        card.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        card.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        card.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        head.Children.Add(new FontIcon { Glyph = "\uE7BA", FontSize = 14, Foreground = new SolidColorBrush(Draw.Rgb(0xFF9F0A)) });
        var name = Parts.Label(13, true);
        name.Text = ask.Project.Length > 0 ? ask.Project : "Claude Code";
        head.Children.Add(name);
        var tool = Parts.Label(9, true);
        tool.Text = ask.Tool.ToUpperInvariant();
        head.Children.Add(new Border { Child = tool, Background = Parts.White(0.14), CornerRadius = new CornerRadius(8), Padding = new Thickness(6, 2, 6, 2) });
        if (waiting > 1)
        {
            var more = Parts.Label(10, opacity: 0.55);
            more.Text = $"{waiting} waiting";
            head.Children.Add(more);
        }
        card.Children.Add(head);

        var body = new StackPanel { Spacing = 3 };
        void Code(string text, int colour)
        {
            if (text.Length == 0) return;
            body.Children.Add(new TextBlock
            {
                Text = text, FontFamily = new FontFamily("Consolas"), FontSize = 12, TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true, Foreground = new SolidColorBrush(Draw.Rgb(colour)),
            });
        }
        Code(ask.Detail, 0xD9D9D9);
        Code(ask.Removed.Length > 0 ? "\u2212 " + ask.Removed : "", 0xFF7B7B);
        Code(ask.Added.Length > 0 ? "+ " + ask.Added : "", 0x5FE39B);
        var scroll = new Border { Child = new ScrollViewer { Content = body }, Background = Parts.White(0.06), CornerRadius = new CornerRadius(9), Padding = new Thickness(8) };
        Grid.SetRow(scroll, 1);
        card.Children.Add(scroll);

        List<Button> buttons = [];
        Button Make(string title, Windows.UI.Color fill, string reply, bool remember = false)
        {
            var button = new Button
            {
                Content = title, FontSize = 12, Background = new SolidColorBrush(fill), BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(13), Padding = new Thickness(11, 4, 11, 4), IsEnabled = false,
            };
            button.Click += (_, _) => answer(reply, remember);
            buttons.Add(button);
            return button;
        }
        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        left.Children.Add(Make("Deny", Draw.Rgb(0xFF453A, 0.35), "deny"));
        left.Children.Add(Make("Ask in Claude", Draw.White(0.14), "ask"));
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        right.Children.Add(Make("Always this one, until quit", Draw.White(0.14), "allow", true));
        right.Children.Add(Make("Allow once", Draw.Rgb(0x32D74B, 0.55), "allow"));
        var row = new Grid();
        row.Children.Add(left);
        row.Children.Add(right);
        Grid.SetRow(row, 2);
        card.Children.Add(row);
        SetMode(IslandMode.Ask);

        // A short pause so a click already on its way can't approve something unread.
        var pause = DispatcherQueue.CreateTimer();
        pause.Interval = TimeSpan.FromMilliseconds(700);
        pause.IsRepeating = false;
        pause.Tick += (_, _) => { foreach (var b in buttons) b.IsEnabled = true; };
        pause.Start();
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
        notice.Visibility = Noticing ? Visibility.Visible : Visibility.Collapsed;
        if (Noticing) count.Visibility = Visibility.Collapsed;
        title.Text = media.Any ? media.Title : "Nothing playing";
        heading.Text = media.Any ? $"{media.Title}  ·  {media.Artist}" : "";
        heading.Visibility = media.Any && !Noticing && mode == IslandMode.Closed ? Visibility.Visible : Visibility.Collapsed;
        if (titled != media.Any) { titled = media.Any; Place(); }
        // The song on the Home tab, without rebuilding the box someone may be typing in.
        if (tab == IslandTab.Home && mode == IslandMode.Open && lastSong != media.Title + media.Playing) Refresh();
        lastSong = media.Title + media.Playing;
        pocket.Text = reminder() ?? $"{pocketCount()} in pocket";
        pocket.MaxWidth = 190;
        ((FontIcon)toggle.Content).Glyph = media.Playing ? Parts.Pause : Parts.Play;
        Tick();
    }
}
