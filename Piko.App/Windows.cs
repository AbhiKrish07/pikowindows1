using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Piko.Core;
using Windows.Graphics;
using Windows.System;
using Windows.UI;

namespace Piko.App;

/// The Mac's three themes (Theme.swift): Doodle, Studio Dark and Studio Light.
static class Doodle
{
    public static readonly string[] Names = ["Doodle", "Studio Dark", "Studio Light"];
    public static int Theme;
    static SolidColorBrush Brush(uint rgb) => new(Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
    public static SolidColorBrush Background => Brush(Theme switch { 1 => 0x101011u, 2 => 0xFFFFFFu, _ => 0xEFE4D2u });
    public static SolidColorBrush Ink => Brush(Theme switch { 1 => 0xEDEDEFu, 2 => 0x37352Fu, _ => 0x2A1D17u });
    public static SolidColorBrush Soft => Brush(Theme switch { 1 => 0x8A8F98u, 2 => 0x787774u, _ => 0x7D6E63u });
    public static ElementTheme Mode => Theme == 1 ? ElementTheme.Dark : ElementTheme.Light;
    public static SolidColorBrush Panel => Theme switch { 1 => Fade(0xFFFFFF, 0.045), 2 => Fade(0xFFFFFF, 0.75), _ => Brush(0xFBF7EE) };
    public static SolidColorBrush Line => Theme switch { 1 => Fade(0xFFFFFF, 0.09), 2 => Fade(0x37352F, 0.11), _ => Brush(0x2A1D17) };
    public static SolidColorBrush Accent => Brush(Theme switch { 1 => 0xEDEDEFu, 2 => 0x37352Fu, _ => 0x2A1D17u });
    public static SolidColorBrush Clear => new(Color.FromArgb(0, 0, 0, 0));
    public static SolidColorBrush Wash(double amount) => new(Color.FromArgb((byte)(amount * 255), Ink.Color.R, Ink.Color.G, Ink.Color.B));
    static SolidColorBrush Fade(uint rgb, double amount) => new(Color.FromArgb((byte)(amount * 255), (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
    /// Handwritten for Doodle (the Mac uses Noteworthy), plain for the studio themes.
    public static FontFamily Font => new(Theme == 0 ? "Segoe Print" : "Segoe UI Variable Text, Segoe UI");

    public static TextBlock Text(string text, double size, bool soft = false, bool bold = false) => new()
    {
        Text = text, FontSize = size, FontFamily = Font, Foreground = soft ? Soft : Ink, TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center,
        FontWeight = bold ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
    };

    /// A button with no chrome until the pointer is on it.
    public static T Plain<T>(T button, SolidColorBrush? rest = null) where T : Button
    {
        button.Background = rest ?? Clear;
        button.Foreground = Ink;
        button.FontFamily = Font;
        button.BorderThickness = new Thickness(0);
        button.MinWidth = button.MinHeight = 0;
        button.Resources["ButtonBackgroundPointerOver"] = Wash(0.07);
        button.Resources["ButtonBackgroundPressed"] = Wash(0.12);
        button.Resources["ButtonForegroundPointerOver"] = Ink;
        button.Resources["ButtonForegroundPressed"] = Ink;
        return button;
    }

    /// The Mac's PillButton.
    public static Button Pill(object content, Action? run, bool filled = false)
    {
        var button = new Button
        {
            Content = content, FontFamily = Font, FontSize = 12, MinWidth = 0, MinHeight = 0,
            Padding = Theme == 0 ? new Thickness(13, 3, 13, 5) : new Thickness(10, 5, 10, 5),
            CornerRadius = new CornerRadius(Theme == 0 ? 12 : 6),
            Background = filled ? Accent : Panel, Foreground = filled ? Background : Ink,
            BorderBrush = Line, BorderThickness = new Thickness(Theme == 0 ? 1.5 : 1),
        };
        button.Resources["ButtonBackgroundPointerOver"] = filled ? Accent : Wash(0.07);
        button.Resources["ButtonBackgroundPressed"] = filled ? Accent : Wash(0.12);
        button.Resources["ButtonForegroundPointerOver"] = filled ? Background : Ink;
        button.Resources["ButtonForegroundPressed"] = filled ? Background : Ink;
        button.Resources["ButtonBorderBrushPointerOver"] = Line;
        if (run is not null) button.Click += (_, _) => run();
        return button;
    }

    /// A text box without its own frame, to sit inside a themed panel.
    public static TextBox Bare(TextBox box)
    {
        box.FontFamily = Font;
        box.BorderThickness = new Thickness(0);
        foreach (var state in new[] { "", "PointerOver", "Focused" })
        {
            box.Resources["TextControlBackground" + state] = Clear;
            box.Resources["TextControlForeground" + state] = Ink;
            box.Resources["TextControlPlaceholderForeground" + state] = Soft;
        }
        box.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(0);
        return box;
    }

    public static Border Box(UIElement inside, double radius = 8) => new()
    {
        Child = inside, Background = Panel, BorderBrush = Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(radius),
    };
}

static class WindowSizing
{
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(nint w);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint w);

    static nint Handle(Window w) => WinRT.Interop.WindowNative.GetWindowHandle(w);

    /// Sizes are in the Mac's points, scaled for this display.
    public static void Size(this Window w, int width, int height)
    {
        var scale = GetDpiForWindow(Handle(w)) / 96.0;
        w.AppWindow.Resize(new SizeInt32((int)(width * scale), (int)(height * scale)));
    }

    public static void Show(this Window w)
    {
        w.Activate();
        SetForegroundWindow(Handle(w));
    }
}

/// The quick capture card. Port of CaptureView: type and press Enter, or send it to a recent page.
sealed class CaptureWindow : Window
{
    readonly Store store;
    readonly Action<string> ask;
    readonly Action<Guid, string> addTo;
    readonly List<Item> pages;
    readonly TextBox input = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, FontSize = 16, Height = 52, PlaceholderText = "Save a note, “remember …” or “remind me …”" };
    readonly TextBlock kind = Doodle.Text("Note", 12, bold: true), peek = Doodle.Text("", 11, soft: true);
    readonly StackPanel choices = new() { Spacing = 1 };
    int target;

    public CaptureWindow(Store store, Action<string> ask, Action<Guid, string> addTo)
    {
        this.store = store;
        this.ask = ask;
        this.addTo = addTo;
        pages = store.Items.Where(i => i.Kind == Kind.Note && !i.IsBlank).Take(3).ToList();
        Title = "Piko capture";
        // Frosted glass behind the card.
        SystemBackdrop = new Microsoft.UI.Xaml.Media.DesktopAcrylicBackdrop();

        var panel = new StackPanel { Spacing = 6 };
        var wisp = Doodle.Plain(new Button { Content = "Ask Wisp  Ctrl+↩", FontSize = 11, Padding = new Thickness(6, 1, 6, 1), HorizontalAlignment = HorizontalAlignment.Right });
        wisp.Click += (_, _) => AskWisp();
        panel.Children.Add(wisp);
        panel.Children.Add(Doodle.Bare(input));

        var line = new Grid { ColumnSpacing = 8 };
        foreach (var width in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        line.Children.Add(new Border { Child = kind, Background = Doodle.Wash(0.14), CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 1, 8, 2) });
        var hint = Doodle.Text("↩ save · ↑↓ or click a page · esc", 11, soft: true);
        hint.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(hint, 1);
        line.Children.Add(hint);
        var close = Doodle.Plain(new Button { Content = new FontIcon { Glyph = "\uE8BB", FontSize = 9 }, Width = 22, Height = 22, Padding = new Thickness(0), CornerRadius = new CornerRadius(11) }, Doodle.Wash(0.08));
        close.Click += (_, _) => Close();
        Grid.SetColumn(close, 2);
        line.Children.Add(close);
        panel.Children.Add(line);
        peek.Visibility = Visibility.Collapsed;
        panel.Children.Add(peek);
        panel.Children.Add(choices);

        // A sticker in Doodle: ink line inside a white edge. A soft card in the studio themes.
        var card = new Border
        {
            Child = panel, Background = Doodle.Theme == 0 ? Doodle.Panel : Doodle.Background, Padding = new Thickness(14, 8, 14, 10),
            BorderBrush = Doodle.Line, BorderThickness = new Thickness(Doodle.Theme == 0 ? 2 : 1), CornerRadius = new CornerRadius(10),
        };
        var edge = new Border { Child = card, Padding = new Thickness(Doodle.Theme == 0 ? 4 : 0), Background = new SolidColorBrush(Color.FromArgb(255, 255, 255, 255)), RequestedTheme = Doodle.Mode };
        Content = edge;

        var presenter = (Microsoft.UI.Windowing.OverlappedPresenter)AppWindow.Presenter;
        presenter.SetBorderAndTitleBar(true, false);
        presenter.IsAlwaysOnTop = true;
        presenter.IsResizable = false;
        this.Size(520, 180 + 26 * (pages.Count + 1));

        input.TextChanged += (_, _) => kind.Text = Describe(CaptureParser.Parse(Typed));
        input.PreviewKeyDown += OnKey;
        input.Loaded += (_, _) => input.Focus(FocusState.Programmatic);
        Choices();
    }

    // WinUI text boxes use a lone CR between lines.
    string Typed => input.Text.Replace("\r\n", "\n").Replace('\r', '\n');

    static string Describe(Capture c) => c.Kind switch
    {
        CaptureKind.Link => "Link",
        CaptureKind.Memory => "Memory",
        CaptureKind.Reminder => $"Reminder · {c.At!.Value.LocalDateTime:d MMM, t}",
        CaptureKind.Empty or CaptureKind.Note => "Note",
        _ => "Reminder · add a time, like “in 10 min”",
    };

    void Choices()
    {
        choices.Children.Clear();
        for (var i = 0; i <= pages.Count; i++)
        {
            var n = i;
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(new FontIcon { Glyph = n == 0 ? "\uE70F" : "\uE7C3", FontSize = 12 });
            row.Children.Add(Doodle.Text(n == 0 ? "New" : $"Add to “{pages[n - 1].Title}”", 12));
            var button = Doodle.Plain(new Button
            {
                Content = row, Height = 25, Padding = new Thickness(8, 0, 8, 0), CornerRadius = new CornerRadius(6),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
            }, target == n ? Doodle.Wash(0.14) : null);
            button.Click += (_, _) =>
            {
                target = n;
                if (n > 0) Submit();
                else Choices();
            };
            choices.Children.Add(button);
        }
        peek.Visibility = target > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (target > 0)
        {
            var body = pages[target - 1].Body;
            peek.Text = body.Length == 0 ? "This page is empty so far." : (body.Length > 140 ? body[^140..] : body).ReplaceLineEndings(" ");
        }
    }

    void AskWisp()
    {
        var words = Typed.Trim();
        if (words.Length == 0) return;
        Close();
        ask(words);
    }

    void Submit()
    {
        if (target > 0)
        {
            var (page, words) = (pages[target - 1].Id, Typed);
            Close();
            addTo(page, words);
        }
        else if (Save(Typed)) Close();
    }

    void OnKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape) { e.Handled = true; Close(); }
        else if (e.Key == VirtualKey.Enter && Keys.Down(VirtualKey.Control)) { e.Handled = true; AskWisp(); }
        else if (e.Key == VirtualKey.Enter && !Keys.Down(VirtualKey.Shift)) { e.Handled = true; Submit(); }
        else if (e.Key is VirtualKey.Up or VirtualKey.Down or VirtualKey.Tab && pages.Count > 0 && !Typed.Contains('\n'))
        {
            e.Handled = true;
            target = (target + (e.Key == VirtualKey.Up ? -1 : 1) + pages.Count + 1) % (pages.Count + 1);
            Choices();
        }
    }

    public bool Save(string typed)
    {
        var c = CaptureParser.Parse(typed);
        Item? item = c.Kind switch
        {
            CaptureKind.Note => new Item(Kind.Note, c.Text),
            CaptureKind.Link => new Item(Kind.Link, c.Text),
            CaptureKind.Memory => new Item(Kind.Memory, c.Text),
            CaptureKind.Reminder => new Item(Kind.Reminder, c.Text, c.At),
            _ => null,
        };
        if (item is null) return false;
        store.Add(item);
        if (store.LastError is { } error) { kind.Text = error; return false; }
        return true;
    }
}

static class Keys
{
    public static bool Down(VirtualKey key) =>
        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(global::Windows.UI.Core.CoreVirtualKeyStates.Down);
}
