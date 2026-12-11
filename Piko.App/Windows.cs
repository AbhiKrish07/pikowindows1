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

sealed class CaptureWindow : Window
{
    readonly Store store;
    readonly TextBox input = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 150, PlaceholderText = "A note, a link, \"remember …\" or \"remind me …\"" };
    readonly TextBlock hint = new() { Foreground = Doodle.Soft, TextWrapping = TextWrapping.Wrap };

    public CaptureWindow(Store store)
    {
        this.store = store;
        Title = "Piko capture";
        var panel = new StackPanel { Padding = new Thickness(16), Spacing = 10, Background = Doodle.Background, RequestedTheme = Doodle.Mode };
        panel.Children.Add(input);
        panel.Children.Add(hint);
        Content = panel;
        this.Size(480, 290);
        input.TextChanged += (_, _) => hint.Text = Describe(CaptureParser.Parse(Typed));
        input.PreviewKeyDown += OnKey;
        input.Loaded += (_, _) => input.Focus(FocusState.Programmatic);
        hint.Text = Describe(new Capture(CaptureKind.Empty));
    }

    // WinUI text boxes use a lone CR between lines.
    string Typed => input.Text.Replace("\r\n", "\n").Replace('\r', '\n');

    static string Describe(Capture c) => c.Kind switch
    {
        CaptureKind.Empty => "Enter saves, Shift+Enter adds a line, Esc closes.",
        CaptureKind.Note => "Saves a note.",
        CaptureKind.Link => "Saves a link.",
        CaptureKind.Memory => "Remembers this.",
        CaptureKind.Reminder => $"Reminds you {c.At!.Value.LocalDateTime:ddd d MMM, HH:mm}.",
        _ => "Add a time, such as \"in 10 min\" or \"at 5pm\".",
    };

    void OnKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape) { e.Handled = true; Close(); }
        else if (e.Key == VirtualKey.Enter && !Keys.Down(VirtualKey.Shift))
        {
            e.Handled = true;
            if (Save(Typed)) Close();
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
        if (store.LastError is { } error) { hint.Text = error; return false; }
        return true;
    }
}

static class Keys
{
    public static bool Down(VirtualKey key) =>
        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(global::Windows.UI.Core.CoreVirtualKeyStates.Down);
}
