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

/// The Mac's default "Doodle" colours.
/// The Mac's three themes: Doodle, Studio Dark and Studio Light.
static class Doodle
{
    public static readonly string[] Names = ["Doodle", "Studio Dark", "Studio Light"];
    public static int Theme;
    static SolidColorBrush Brush(uint rgb) => new(Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
    public static SolidColorBrush Background => Brush(Theme switch { 1 => 0x101011u, 2 => 0xFFFFFFu, _ => 0xEFE4D2u });
    public static SolidColorBrush Ink => Brush(Theme switch { 1 => 0xEDEDEFu, 2 => 0x37352Fu, _ => 0x2A1D17u });
    public static SolidColorBrush Soft => Brush(Theme switch { 1 => 0x8A8F98u, 2 => 0x787774u, _ => 0x7D6E63u });
    public static ElementTheme Mode => Theme == 1 ? ElementTheme.Dark : ElementTheme.Light;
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

/// Note pages: a searchable list and a plain-text editor with the Mac's list typing.
sealed class NotesWindow : Window
{
    readonly Store store;
    readonly TextBox search = new() { PlaceholderText = "Search" };
    readonly ListView list = new();
    readonly NoteEditor editor = new();
    readonly Button delete = new() { Content = "Move to Trash" };
    Guid? current;
    bool filling;

    sealed record Row(Guid Id, string Title)
    {
        public override string ToString() => Title;
    }

    public NotesWindow(Store store)
    {
        this.store = store;
        Title = "Piko";
        var add = new Button { Content = "New page" };
        add.Click += (_, _) => NewPage();
        delete.Click += (_, _) =>
        {
            if (current is { } id) store.Remove(id);
            current = null;
            Reload();
        };

        var side = new Grid { RowSpacing = 8, Padding = new Thickness(12) };
        foreach (var height in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
            side.RowDefinitions.Add(new RowDefinition { Height = height });
        UIElement[] parts = [add, search, list, delete];
        for (var i = 0; i < parts.Length; i++)
        {
            Grid.SetRow((FrameworkElement)parts[i], i);
            side.Children.Add(parts[i]);
        }

        var root = new Grid { Background = Doodle.Background, RequestedTheme = Doodle.Mode };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        editor.View.Margin = new Thickness(0, 12, 12, 12);
        Grid.SetColumn(editor.View, 1);
        root.Children.Add(side);
        root.Children.Add(editor.View);
        Content = root;
        this.Size(920, 640);

        search.TextChanged += (_, _) => Reload();
        list.SelectionChanged += (_, _) =>
        {
            if (filling || list.SelectedItem is not Row row) return;
            current = row.Id;
            Fill();
        };
        editor.Changed += Keep;
        current = store.Items.FirstOrDefault(i => i.Kind == Kind.Note)?.Id;
        Reload();
    }

    public void Select(Guid id)
    {
        current = id;
        search.Text = "";
        Reload();
    }
    Item? Page => store.Items.FirstOrDefault(i => i.Id == current);

    public void NewPage()
    {
        var page = new Item(Kind.Note, "");
        store.Add(page);
        current = page.Id;
        search.Text = "";
        Reload();
        editor.Focus();
    }

    public void Reload()
    {
        filling = true;
        var rows = store.Search(search.Text, Kind.Note).Select(i => new Row(i.Id, i.Title)).ToList();
        list.ItemsSource = rows;
        list.SelectedItem = rows.FirstOrDefault(r => r.Id == current);
        filling = false;
        Fill();
    }

    /// Shows the current page, leaving the editor alone if it already says the same.
    void Fill()
    {
        var page = Page;
        editor.Enabled = delete.IsEnabled = page is not null;
        editor.Text = page?.Text ?? "";
    }

    void Keep(string text)
    {
        if (Page is not { } page || text == page.Text) return;
        var title = page.Title;
        store.Update(page.Id, i => i.Text = text);
        if (title != Page!.Title) Reload();
    }
}
