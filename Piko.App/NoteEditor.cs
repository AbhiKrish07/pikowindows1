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
    int shownLine = -2;
    public Grid View { get; } = new() { RowSpacing = 6 };
    public event Action<string>? Changed;
    /// Page titles offered after "[[".
    public Func<IEnumerable<string>> Pages { get; set; } = () => [];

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
        // The page sits on the theme's paper, without a field's frame.
        box.BorderThickness = new Thickness(0);
        foreach (var state in new[] { "", "PointerOver", "Focused" })
        {
            box.Resources["TextControlBackground" + state] = Doodle.Clear;
            box.Resources["TextControlPlaceholderForeground" + state] = Doodle.Soft;
        }
        box.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(0);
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
            var typed = text.Length == styled.Length + 1;
            Style(text);
            Changed?.Invoke(text);
            var cursor = box.Document.Selection.StartPosition;
            if (typed && SlashChoices.Trigger(text, cursor) is > 0 and var length) Menu(cursor - length, length);
        };
        box.PreviewKeyDown += OnKey;
        // The marks come back on the line you are in.
        box.SelectionChanged += (_, _) => Reveal();
        box.GotFocus += (_, _) => Reveal();
        box.LostFocus += (_, _) => Reveal();
        box.AddHandler(UIElement.TappedEvent, new TappedEventHandler(Tapped), true);
    }

    public bool Enabled { set => box.IsEnabled = value; }

    /// The list under the cursor: type to narrow it, Enter or a click picks, Esc leaves what you typed.
    void Menu(int start, int length)
    {
        var all = length == 1 ? SlashChoices.Blocks(DateTime.Now) : Pages().Distinct().Select(t => new Choice(t, "[[" + t + "]]")).ToArray();
        if (all.Length == 0) return;
        var find = new TextBox { PlaceholderText = length == 1 ? "Add…" : "Link to…" };
        var list = new ListView { MaxHeight = 280, IsItemClickEnabled = true };
        var panel = new StackPanel { Width = 230, Spacing = 6 };
        panel.Children.Add(find);
        panel.Children.Add(list);
        var menu = new Flyout { Content = panel };
        List<Choice> shown = [];
        void Fill()
        {
            shown = all.Where(c => c.Name.Contains(find.Text.Trim(), StringComparison.CurrentCultureIgnoreCase)).Take(30).ToList();
            list.ItemsSource = shown.Select(c => c.Name).ToList();
            list.SelectedIndex = shown.Count > 0 ? 0 : -1;
        }
        void Pick(int index)
        {
            if (index < 0 || index >= shown.Count) return;
            menu.Hide();
            var choice = shown[index];
            Apply(new Edit(start, length, choice.Insert));
            Focus();
            if (choice.Insert == "[[") Menu(start, 2);
        }
        find.TextChanged += (_, _) => Fill();
        find.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter) { e.Handled = true; Pick(list.SelectedIndex); }
            else if (e.Key is VirtualKey.Down or VirtualKey.Up && shown.Count > 0)
            {
                e.Handled = true;
                list.SelectedIndex = (list.SelectedIndex + (e.Key == VirtualKey.Down ? 1 : shown.Count - 1)) % shown.Count;
            }
        };
        list.ItemClick += (_, e) => Pick(shown.FindIndex(c => c.Name == (string)e.ClickedItem));
        Fill();
        box.Document.Selection.GetRect(Microsoft.UI.Text.PointOptions.ClientCoordinates, out var at, out _);
        menu.ShowAt(box, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = new Windows.Foundation.Point(at.Left, at.Bottom + 4) });
    }
    public void Bullet() { Prefix("• "); Focus(); }
    public void ToDo() { Prefix(Lists.Open); Focus(); }
    public void Heading() { Prefix("## "); Focus(); }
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

    int Cursor(string text) => box.FocusState == FocusState.Unfocused ? -1 : Math.Min(box.Document.Selection.StartPosition, text.Length);

    static int LineOf(string text, int cursor) => cursor <= 0 ? cursor : text.LastIndexOf('\n', cursor - 1) + 1;

    void Reveal()
    {
        // Not while text is being dragged over, which would move it under the pointer.
        if (styling || box.Document.Selection.Length != 0) return;
        var text = Text;
        if (text == styled && LineOf(text, Cursor(text)) != shownLine) Style(text);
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
        all.Hidden = FormatEffect.Off;
        all.Name = Doodle.Theme == 0 ? "Segoe Print" : "Segoe UI";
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
        var cursor = Cursor(text);
        shownLine = LineOf(text, cursor);
        foreach (var mark in Markup.Hidden(text, cursor)) document.GetRange(mark.Start, mark.Start + mark.Length).CharacterFormat.Hidden = FormatEffect.On;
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

/// A small page that stays on top of your work. Port of StickyNote.swift.
sealed class StickyWindow : Window
{
    readonly Store store;
    readonly Action<Guid?> expand;
    readonly Grid root = new() { Padding = new Thickness(14), RowSpacing = 8 };
    readonly NoteEditor editor = new(toolbar: false);
    readonly Button pages, folder, pin;
    readonly TextBlock edited;
    Guid? current;

    public StickyWindow(Store store, Action<Guid?> expand)
    {
        this.store = store;
        this.expand = expand;
        Title = "Piko sticky note";
        root.Background = Doodle.Theme == 0 ? Doodle.Panel : Doodle.Background;
        root.RequestedTheme = Doodle.Mode;
        foreach (var height in new[] { GridLength.Auto, GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
            root.RowDefinitions.Add(new RowDefinition { Height = height });

        pages = Doodle.Pill("Pick a page", null);
        var pageMenu = new MenuFlyout();
        pageMenu.Opening += (_, _) =>
        {
            pageMenu.Items.Clear();
            foreach (var note in store.Items.Where(i => i.Kind == Kind.Note).Take(30)) pageMenu.Items.Add(Entry(note.Title, () => { current = note.Id; Reload(); }));
            pageMenu.Items.Add(new MenuFlyoutSeparator());
            pageMenu.Items.Add(Entry("New page", NewPage));
        };
        pages.Flyout = pageMenu;
        pages.MaxWidth = 220;

        folder = Doodle.Pill("No folder", null);
        var folderMenu = new MenuFlyout();
        folderMenu.Opening += (_, _) =>
        {
            folderMenu.Items.Clear();
            folderMenu.Items.Add(Entry("No folder", () => Change(i => i.Folder = null)));
            foreach (var name in store.Folders) folderMenu.Items.Add(Entry(name, () => Change(i => i.Folder = name)));
        };
        folder.Flyout = folderMenu;

        var top = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        top.Children.Add(pages);
        var open = Icon("\uE740", "Open in the pocket", () => { expand(current); Close(); });
        var corner = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        corner.Children.Add(open);
        corner.Children.Add(Icon("\uE711", "Close note", Close));
        top.Children.Add(corner);
        Put(top, 0);

        var second = new Grid();
        second.Children.Add(folder);
        var tools = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        pin = Icon("\uE718", "Pin", () => Change(i => i.Pinned = i.Pinned == true ? null : true));
        tools.Children.Add(pin);
        tools.Children.Add(Icon("\uE8C8", "Copy", () =>
        {
            var data = new DataPackage();
            data.SetText(editor.Text);
            Clipboard.SetContent(data);
        }));
        tools.Children.Add(Icon("\uE74D", "Move to Trash", () =>
        {
            if (current is { } id) store.Remove(id);
            current = store.Items.FirstOrDefault(i => i.Kind == Kind.Note)?.Id;
            Reload();
        }));
        second.Children.Add(tools);
        Put(second, 1);

        edited = Doodle.Text("", 11, soft: true);
        Put(edited, 2);
        Put(editor.View, 3);

        var bottom = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 20 };
        foreach (var (label, run) in new (string, Action)[] { ("• Bullet", editor.Bullet), ("☐ To-do", editor.ToDo), ("Heading", editor.Heading) })
        {
            var button = Doodle.Plain(new Button { Content = label, FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.Bold, Padding = new Thickness(8, 4, 8, 4) });
            button.Click += (_, _) => run();
            bottom.Children.Add(button);
        }
        Put(bottom, 4);

        Content = root;
        var presenter = (Microsoft.UI.Windowing.OverlappedPresenter)AppWindow.Presenter;
        presenter.IsAlwaysOnTop = true;
        presenter.SetBorderAndTitleBar(true, false);
        // With no title bar, the bare paper is what you drag.
        root.PointerPressed += (_, e) =>
        {
            if (!ReferenceEquals(e.OriginalSource, root) && !ReferenceEquals(e.OriginalSource, top) && !ReferenceEquals(e.OriginalSource, second)) return;
            ReleaseCapture();
            SendMessageW(WinRT.Interop.WindowNative.GetWindowHandle(this), 0xA1, 2, 0);
        };
        this.Size(380, 440);
        editor.Changed += text => { if (current is { } id) store.Update(id, i => i.Text = text); };
        current = store.Items.FirstOrDefault(i => i.Kind == Kind.Note)?.Id;
        if (current is null) NewPage();
        else Reload();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool ReleaseCapture();
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern nint SendMessageW(nint window, uint message, nint wParam, nint lParam);

    void Put(FrameworkElement part, int row)
    {
        Grid.SetRow(part, row);
        root.Children.Add(part);
    }

    static MenuFlyoutItem Entry(string text, Action run)
    {
        var item = new MenuFlyoutItem { Text = text };
        item.Click += (_, _) => run();
        return item;
    }

    static Button Icon(string glyph, string tip, Action run)
    {
        var button = Doodle.Plain(new Button { Content = new FontIcon { Glyph = glyph, FontSize = 13 }, Width = 30, Height = 28, Padding = new Thickness(0) });
        ToolTipService.SetToolTip(button, tip);
        button.Click += (_, _) => run();
        return button;
    }

    void Change(Action<Item> change)
    {
        if (current is { } id) store.Update(id, change);
        Reload();
    }

    void NewPage()
    {
        var page = new Item(Kind.Note, "");
        store.Add(page);
        current = page.Id;
        Reload();
        editor.Focus();
    }

    /// Opens a page, adding the captured words to its end.
    public void Show(Guid id, string adding)
    {
        current = id;
        if (adding.Trim().Length > 0) store.Update(id, i => i.Text = i.Text.TrimEnd('\n') + "\n" + adding.Trim());
        Reload();
    }

    public void Reload()
    {
        var page = store.Items.FirstOrDefault(i => i.Id == current);
        pages.Content = page?.Title ?? "Pick a page";
        folder.Content = page?.Folder ?? "No folder";
        pin.Content = new FontIcon { Glyph = page?.Pinned == true ? "\uE841" : "\uE718", FontSize = 13 };
        edited.Text = page is null ? "" : $"Edited as you type · {page.Created.LocalDateTime:g}";
        editor.Enabled = page is not null;
        editor.Text = page?.Text ?? "";
    }
}
