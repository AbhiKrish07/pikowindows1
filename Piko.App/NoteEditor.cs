using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Piko.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace Piko.App;

/// The page editor: Markdown styled as you type, lists that continue themselves, checkboxes you can tick.
/// What is saved is the same plain text the Mac saves.
sealed class NoteEditor
{
    readonly RichEditBox box = new() { TextWrapping = TextWrapping.Wrap, FontSize = 14, PlaceholderText = "The first line is the title", AcceptsReturn = true };
    string styled = "\0";
    bool styling;
    public Grid View { get; } = new() { RowSpacing = 6 };
    public event Action<string>? Changed;

    public NoteEditor(bool toolbar = true)
    {
        View.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        View.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        if (toolbar)
        {
            var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            void Tool(string label, string tip, Action run)
            {
                var button = new Button { Content = label, MinWidth = 34, MinHeight = 28, Padding = new Thickness(8, 2, 8, 2) };
                ToolTipService.SetToolTip(button, tip);
                button.Click += (_, _) => { run(); box.Focus(FocusState.Programmatic); };
                tools.Children.Add(button);
            }
            Tool("H", "Heading", () => Prefix("## "));
            Tool("B", "Bold (Ctrl+B)", () => Wrap("**"));
            Tool("I", "Italic (Ctrl+I)", () => Wrap("*"));
            Tool("☐", "Checkbox", () => Prefix(Lists.Open));
            Tool("•", "Bullet", () => Prefix("• "));
            Tool("`", "Code", () => Wrap("`"));
            View.Children.Add(tools);
        }
        Grid.SetRow(box, 1);
        View.Children.Add(box);

        // Pasting keeps the words only.
        box.Paste += async (_, e) =>
        {
            e.Handled = true;
            var clip = Clipboard.GetContent();
            if (clip.Contains(StandardDataFormats.Text)) box.Document.Selection.TypeText(await clip.GetTextAsync());
        };
        box.TextChanged += (_, _) =>
        {
            if (styling) return;
            var text = Text;
            if (text == styled) return;
            Style(text);
            Changed?.Invoke(text);
        };
        box.PreviewKeyDown += OnKey;
        box.AddHandler(UIElement.TappedEvent, new TappedEventHandler(Tapped), true);
    }

    public bool Enabled { set => box.IsEnabled = value; }
    public void Focus() => box.Focus(FocusState.Programmatic);

    public string Text
    {
        get
        {
            box.Document.GetText(TextGetOptions.None, out var text);
            if (text.EndsWith('\r')) text = text[..^1];
            return text.Replace('\r', '\n').Replace('\v', '\n');
        }
        set
        {
            if (Text == value) return;
            // Marked first, so showing a page is not mistaken for typing in it.
            styled = value;
            box.Document.SetText(TextSetOptions.None, value);
            Style(value);
        }
    }

    void Style(string text)
    {
        styled = text;
        styling = true;
        var document = box.Document;
        document.BatchDisplayUpdates();
        var ink = Doodle.Ink.Color;
        var all = document.GetRange(0, text.Length + 1).CharacterFormat;
        all.Size = 11;
        all.Bold = all.Italic = FormatEffect.Off;
        all.Strikethrough = FormatEffect.Off;
        all.Name = "Segoe UI";
        all.ForegroundColor = ink;
        foreach (var mark in Markup.Find(text))
        {
            var f = document.GetRange(mark.Start, mark.Start + mark.Length).CharacterFormat;
            switch (mark.Style)
            {
                case MarkStyle.Title: f.Size = 20; f.Bold = FormatEffect.On; break;
                case MarkStyle.Heading: f.Size = 16; f.Bold = FormatEffect.On; break;
                case MarkStyle.Subheading: f.Size = 13; f.Bold = FormatEffect.On; break;
                case MarkStyle.Bold: f.Bold = FormatEffect.On; break;
                case MarkStyle.Italic: f.Italic = FormatEffect.On; break;
                case MarkStyle.Code: f.Name = "Consolas"; break;
                case MarkStyle.Quote: f.Italic = FormatEffect.On; f.ForegroundColor = Doodle.Soft.Color; break;
                case MarkStyle.Done: f.Strikethrough = FormatEffect.On; f.ForegroundColor = Doodle.Soft.Color; break;
                case MarkStyle.Link: f.ForegroundColor = Draw.Rgb(0x3B82F6); break;
                case MarkStyle.Faint: f.ForegroundColor = Draw.Fade(ink, 0.35); break;
            }
        }
        document.ApplyDisplayUpdates();
        styling = false;
    }

    void Apply(Edit change)
    {
        var range = box.Document.GetRange(change.Location, change.Location + change.Length);
        range.SetText(TextSetOptions.None, change.Text.Replace('\n', '\r'));
        var end = change.Location + change.Text.Length;
        box.Document.Selection.SetRange(end, end);
    }

    void Prefix(string mark)
    {
        var text = Text;
        var at = Math.Min(box.Document.Selection.StartPosition, text.Length);
        var start = at == 0 ? 0 : text.LastIndexOf('\n', at - 1) + 1;
        Apply(new Edit(start, 0, mark));
        box.Document.Selection.SetRange(at + mark.Length, at + mark.Length);
    }

    void Wrap(string mark)
    {
        var selection = box.Document.Selection;
        var text = Text;
        int start = Math.Min(selection.StartPosition, text.Length), end = Math.Min(selection.EndPosition, text.Length);
        Apply(new Edit(start, end - start, mark + text[start..end] + mark));
        if (start == end) box.Document.Selection.SetRange(start + mark.Length, start + mark.Length);
    }

    /// A click on a checkbox ticks it.
    void Tapped(object sender, TappedRoutedEventArgs e)
    {
        var text = Text;
        var at = box.Document.Selection.StartPosition;
        if (box.Document.Selection.Length != 0) return;
        if (Markup.Toggle(text, Math.Min(at, text.Length)) is { } change && (at == change.Location || at == change.Location + 1)) Apply(change);
    }

    void OnKey(object sender, KeyRoutedEventArgs e)
    {
        var selection = box.Document.Selection;
        var text = Text;
        var cursor = Math.Min(selection.StartPosition, text.Length);
        if (Keys.Down(VirtualKey.Control))
        {
            // Rich formatting from the keyboard would not be saved, so these write Markdown instead.
            if (e.Key == VirtualKey.B) { e.Handled = true; Wrap("**"); }
            else if (e.Key == VirtualKey.I) { e.Handled = true; Wrap("*"); }
            else if (e.Key == VirtualKey.U) e.Handled = true;
            else if (e.Key == VirtualKey.Enter && Markup.Toggle(text, cursor) is { } tick) { e.Handled = true; Apply(tick); }
            return;
        }
        if (selection.Length != 0) return;
        Edit? edit = e.Key switch
        {
            VirtualKey.Enter => Keys.Down(VirtualKey.Shift) ? Lists.OnShiftReturn(text, cursor) : Lists.OnReturn(text, cursor),
            VirtualKey.Space => Lists.OnSpace(text, cursor),
            _ => null,
        };
        if (edit is not { } change) return;
        e.Handled = true;
        Apply(change);
    }
}

/// A small page that stays on top of your work.
sealed class StickyWindow : Window
{
    readonly Store store;
    readonly NoteEditor editor = new(toolbar: false);
    readonly ComboBox pages = new() { MinWidth = 180 };
    Guid? current;
    bool filling;

    public StickyWindow(Store store, Action<Guid?> expand)
    {
        this.store = store;
        Title = "Piko sticky note";
        var fresh = new Button { Content = "New" };
        fresh.Click += (_, _) => NewPage();
        var open = new Button { Content = new FontIcon { Glyph = "", FontSize = 12 } };
        ToolTipService.SetToolTip(open, "Open in the pocket");
        open.Click += (_, _) => { expand(current); Close(); };
        var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        top.Children.Add(pages);
        top.Children.Add(fresh);
        top.Children.Add(open);
        var root = new Grid { Padding = new Thickness(10), RowSpacing = 8, Background = Doodle.Background, RequestedTheme = Doodle.Mode };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.Children.Add(top);
        Grid.SetRow(editor.View, 1);
        root.Children.Add(editor.View);
        Content = root;
        ((Microsoft.UI.Windowing.OverlappedPresenter)AppWindow.Presenter).IsAlwaysOnTop = true;
        this.Size(340, 380);

        pages.SelectionChanged += (_, _) =>
        {
            if (filling || pages.SelectedIndex < 0) return;
            current = (Guid)((ComboBoxItem)pages.SelectedItem).Tag;
            Reload();
        };
        editor.Changed += text => { if (current is { } id) store.Update(id, i => i.Text = text); };
        current = store.Items.FirstOrDefault(i => i.Kind == Kind.Note)?.Id;
        if (current is null) NewPage();
        else Reload();
    }

    void NewPage()
    {
        var page = new Item(Kind.Note, "");
        store.Add(page);
        current = page.Id;
        Reload();
        editor.Focus();
    }

    public void Reload()
    {
        filling = true;
        pages.Items.Clear();
        foreach (var note in store.Items.Where(i => i.Kind == Kind.Note))
        {
            var item = new ComboBoxItem { Content = note.Title, Tag = note.Id };
            pages.Items.Add(item);
            if (note.Id == current) pages.SelectedItem = item;
        }
        filling = false;
        var page = store.Items.FirstOrDefault(i => i.Id == current);
        editor.Enabled = page is not null;
        editor.Text = page?.Text ?? "";
    }
}
