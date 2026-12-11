using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Piko.Core;

namespace Piko.App;

/// What the workspace's header buttons do, given by the app.
sealed record PocketActions(Action Ambient, Action Settings, Action Wisp, Action<int> Theme, string Notes, Func<List<(string Title, string Detail)>> Routines, Func<List<(string Title, string Detail)>> Did, Func<string, Task<string>> Reply, Func<Task<string>> Learn);

/// The pocket. Port of the Mac's StudioWorkspace (Studio.swift): pages in the middle, everything else one
/// click away in the sidebar. Every theme shares the layout; only the paint differs.
sealed class NotesWindow : Window
{
    readonly Store store;
    readonly Vault vault;
    readonly PocketActions actions;
    readonly Grid root = new();
    readonly TextBox search = new() { PlaceholderText = "Quick search", FontSize = 12.5, MinHeight = 28 };
    readonly TextBox add = new() { PlaceholderText = "Add a note, link, “remember …” or “remind me …”", FontSize = 13.5 };
    readonly StackPanel side = new() { Spacing = 1 };
    readonly Grid content = new();
    readonly Stack<(PocketView, string, Guid?)> back = new();
    readonly HashSet<string> closed = [];
    NoteEditor editor = new();
    PocketView view = PocketView.All;
    string argument = "";
    Guid? open;
    (Guid Id, string Text, FrameworkElement View)? drawn;
    bool chatting;
    readonly List<string> said = [];
    Border? panelSide;

    /// Wisp beside the page.
    void Chat()
    {
        if (panelSide is not null) { root.Children.Remove(panelSide); panelSide = null; }
        while (root.ColumnDefinitions.Count > 2) root.ColumnDefinitions.RemoveAt(2);
        if (!chatting) return;
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(280) });
        var inside = new Grid { RowSpacing = 8, Padding = new Thickness(12, 38, 12, 12) };
        Rows(inside, Star, GridLength.Auto);
        var words = Doodle.Text(said.Count == 0 ? "Ask me about your day, or tell me to add something." : string.Join("\n\n", said), 13);
        words.TextWrapping = TextWrapping.Wrap;
        words.IsTextSelectionEnabled = true;
        var scroll = new ScrollViewer { Content = words };
        var ask = new TextBox { PlaceholderText = "Ask Wisp", AcceptsReturn = false };
        ask.KeyDown += async (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter || ask.Text.Trim() is not { Length: > 0 } question) return;
            e.Handled = true;
            ask.Text = "";
            said.Add("You: " + question);
            words.Text = string.Join("\n\n", said) + "\n\nThinking…";
            said.Add("Wisp: " + await actions.Reply(question));
            words.Text = string.Join("\n\n", said);
            Reload();
        };
        Put(inside, scroll, 0);
        Put(inside, ask, 1);
        panelSide = new Border { Child = inside, BorderBrush = Doodle.Soft, BorderThickness = new Thickness(0.5, 0, 0, 0) };
        Grid.SetColumn(panelSide, 2);
        root.Children.Add(panelSide);
    }

    public NotesWindow(Store store, Vault vault, PocketActions actions)
    {
        this.store = store;
        this.vault = vault;
        this.actions = actions;
        Title = "Piko";
        ExtendsContentIntoTitleBar = true;
        Content = root;
        this.Size(1040, 700);
        search.TextChanged += (_, _) => ShowContent();
        var jump = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = Windows.System.VirtualKey.K, Modifiers = Windows.System.VirtualKeyModifiers.Control };
        jump.Invoked += (_, e) => { e.Handled = true; search.Focus(FocusState.Programmatic); search.SelectAll(); };
        root.KeyboardAccelerators.Add(jump);
        add.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Enter) Add(); };
        Build();
    }

    /// Made again when the theme changes.
    void Build()
    {
        foreach (var kept in new FrameworkElement[] { search, add, side, content })
            if (kept.Parent is Border border) border.Child = null;
            else if (kept.Parent is Panel panel) panel.Children.Remove(kept);
            else if (kept.Parent is ScrollViewer scroll) scroll.Content = null;
        editor = Editor();
        editor.Changed += Keep;
        drawn = null;
        panelSide = null;
        root.Children.Clear();
        root.ColumnDefinitions.Clear();
        root.Background = Doodle.Background;
        root.RequestedTheme = Doodle.Mode;
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var left = new Grid { Padding = new Thickness(8, 38, 8, 10) };
        Rows(left, GridLength.Auto, GridLength.Auto, Star);
        var name = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(8, 0, 8, 10) };
        name.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse
        {
            Width = 18, Height = 18, VerticalAlignment = VerticalAlignment.Center,
            Fill = new LinearGradientBrush
            {
                GradientStops =
                {
                    new GradientStop { Color = Windows.UI.Color.FromArgb(255, 0x9A, 0xC8, 0xFF), Offset = 0 },
                    new GradientStop { Color = Windows.UI.Color.FromArgb(255, 0x6A, 0x5C, 0xE0), Offset = 1 },
                },
            },
        });
        name.Children.Add(Doodle.Text("Piko", 14, bold: true));
        Put(left, name, 0);
        var finder = new Grid { ColumnSpacing = 6, Margin = new Thickness(0, 0, 0, 8) };
        Columns(finder, Star, GridLength.Auto);
        finder.Children.Add(Doodle.Box(Doodle.Bare(search)));
        var fresh = Icon("", "New page", () => NewPage());
        var freshBox = Doodle.Box(fresh);
        Grid.SetColumn(freshBox, 1);
        finder.Children.Add(freshBox);
        Put(left, finder, 1);
        Put(left, new ScrollViewer { Content = side, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden }, 2);
        var leftEdge = new Border { Child = left, BorderBrush = Doodle.Line, BorderThickness = new Thickness(0, 0, 1, 0) };
        root.Children.Add(leftEdge);
        Grid.SetColumn(content, 1);
        root.Children.Add(content);
        Reload();
    }

    static GridLength Star => new(1, GridUnitType.Star);
    static void Rows(Grid grid, params GridLength[] heights) { foreach (var h in heights) grid.RowDefinitions.Add(new RowDefinition { Height = h }); }
    static void Columns(Grid grid, params GridLength[] widths) { foreach (var w in widths) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = w }); }
    static void Put(Grid grid, FrameworkElement child, int row) { Grid.SetRow(child, row); grid.Children.Add(child); }

    static Button Icon(string glyph, string tip, Action run)
    {
        var button = Doodle.Plain(new Button { Content = new FontIcon { Glyph = glyph, FontSize = 12 }, Width = 28, Height = 28, Padding = new Thickness(0) });
        ToolTipService.SetToolTip(button, tip);
        button.Click += (_, _) => run();
        return button;
    }

    void Go(PocketView to, string with = "", Guid? page = null)
    {
        back.Push((view, argument, open));
        (view, argument, open) = (to, with, page);
        search.Text = "";
        Reload();
    }

    public void Select(Guid id) => Go(view, argument, id);

    public void NewPage(string? folder = null)
    {
        var page = new Item(Kind.Note, "") { Folder = folder ?? (view == PocketView.Folder ? argument : null) };
        store.Add(page);
        Go(view, argument, page.Id);
        editor.Focus();
    }

    /// Today's journal page, made the first time it is opened.
    void Journal()
    {
        var day = DateTime.Now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        if (store.Items.FirstOrDefault(i => i.Kind == Kind.Note && i.Folder == "Journal" && i.Heading == day) is { } found) { Select(found.Id); return; }
        var page = new Item(Kind.Note, day + "\n") { Folder = "Journal" };
        store.Add(page);
        Select(page.Id);
    }

    Item? Page => store.Items.FirstOrDefault(i => i.Id == open);

    public void Reload()
    {
        Sidebar();
        ShowContent();
    }

    void Row(string text, string glyph, bool selected, Action run, int count = 0, double indent = 0)
    {
        var line = new Grid { ColumnSpacing = 8 };
        Columns(line, GridLength.Auto, Star, GridLength.Auto);
        line.Children.Add(new FontIcon { Glyph = glyph, FontSize = 12, Foreground = selected ? Doodle.Ink : Doodle.Soft });
        var label = Doodle.Text(text, 13, bold: selected);
        Grid.SetColumn(label, 1);
        line.Children.Add(label);
        if (count > 0)
        {
            var number = Doodle.Text(count.ToString(), 11, soft: true);
            Grid.SetColumn(number, 2);
            line.Children.Add(number);
        }
        var button = Doodle.Plain(new Button
        {
            Content = line, Height = 28, Padding = new Thickness(8 + indent, 0, 8, 0), CornerRadius = new CornerRadius(6),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
        }, selected ? Doodle.Wash(0.08) : null);
        button.Click += (_, _) => run();
        side.Children.Add(button);
    }

    void Header(string text)
    {
        var label = Doodle.Text(text, 11, soft: true, bold: true);
        label.Margin = new Thickness(8, 14, 8, 3);
        side.Children.Add(label);
    }

    static string Glyph(Kind kind) => kind switch { Kind.Link => "", Kind.File => "", Kind.Memory => "", Kind.Reminder => "", _ => "" };
    static string Plural(Kind kind) => kind == Kind.Memory ? "Memories" : kind + "s";

    void Sidebar()
    {
        side.Children.Clear();
        var now = DateTimeOffset.Now;
        bool At(PocketView v, string with = "") => open is null && view == v && argument == with;
        var notes = store.Items.Where(i => i.Kind == Kind.Note).ToList();
        Row("All pages", "", At(PocketView.All), () => Go(PocketView.All), notes.Count);
        Row("Journal", "", Page?.Folder == "Journal", Journal);
        Row("Tasks", "", At(PocketView.Tasks), () => Go(PocketView.Tasks), Tasks.Open(store.Items).Count);
        Row("Due today", "", At(PocketView.Today), () => Go(PocketView.Today), PocketViews.Items(store, PocketView.Today, "", now).Count);

        var favorites = notes.Where(i => i.Pinned == true).ToList();
        if (favorites.Count > 0) Header("Favorites");
        foreach (var page in favorites) Row(page.Title, "", open == page.Id, () => Select(page.Id));

        Header("Organize");
        foreach (var folder in store.Folders)
        {
            Row(folder, closed.Contains(folder) ? "" : "", At(PocketView.Folder, folder), () =>
            {
                if (At(PocketView.Folder, folder) && !closed.Remove(folder)) closed.Add(folder);
                Go(PocketView.Folder, folder);
            });
            if (!closed.Contains(folder))
                foreach (var page in notes.Where(i => i.Folder == folder).Take(8)) Row(page.Title, "", open == page.Id, () => Select(page.Id), 0, 22);
        }

        Header("Wisp");
        Row("Ask Wisp", "\uE8BD", chatting, () => { chatting = !chatting; Chat(); Sidebar(); });
        Row("Learn from my pages", "\uE8D4", false, async () => { var told = await actions.Learn(); Reload(); chatting = true; said.Add("Wisp: " + told); Chat(); });
        Row("About you", "\uE77B", At(PocketView.Kind, Kind.Memory.ToString()), () => Go(PocketView.Kind, Kind.Memory.ToString()));
        Row("Routines", "\uE823", At(PocketView.Routines), () => Go(PocketView.Routines), actions.Routines().Count);
        Row("What Wisp did", "\uE81C", At(PocketView.Did), () => Go(PocketView.Did));

        Header("Collected");
        foreach (var kind in new[] { Kind.Link, Kind.File, Kind.Memory, Kind.Reminder })
            Row(Plural(kind), Glyph(kind), At(PocketView.Kind, kind.ToString()), () => Go(PocketView.Kind, kind.ToString()),
                PocketViews.Items(store, PocketView.Kind, kind.ToString(), now).Count);

        var tags = PocketViews.Tags(store);
        if (tags.Count > 0) Header("Tags");
        foreach (var tag in tags) Row(tag[1..], "", At(PocketView.Tag, tag), () => Go(PocketView.Tag, tag));

        Header("");
        Row("Notes folder", "", false, () => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(actions.Notes) { UseShellExecute = true }));
        Row("Trash", "", At(PocketView.Trash), () => Go(PocketView.Trash), store.Trash.Count);
    }

    string Heading => view switch
    {
        PocketView.All => "All pages",
        PocketView.Tasks => "Tasks",
        PocketView.Today => "Due today",
        PocketView.Trash => "Trash",
        PocketView.Routines => "Routines",
        PocketView.Did => "What Wisp did",
        PocketView.Kind => Plural(Enum.Parse<Kind>(argument)),
        _ => argument,
    };

    UIElement TopBar()
    {
        var bar = new Grid { Padding = new Thickness(14, 30, 14, 10), ColumnSpacing = 6 };
        Columns(bar, GridLength.Auto, Star, GridLength.Auto);
        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var previous = Icon("", "Back", () =>
        {
            if (!back.TryPop(out var last)) return;
            (view, argument, open) = last;
            Reload();
        });
        previous.IsEnabled = back.Count > 0;
        left.Children.Add(previous);
        var page = Page;
        if (page?.Folder is { } folder) left.Children.Add(Doodle.Text(folder + "  /", 13, soft: true));
        left.Children.Add(Doodle.Text(page is null ? Heading : page.Title, 13, bold: true));
        if (page is { Kind: Kind.Note })
        {
            left.Children.Add(Icon(page.Pinned == true ? "" : "", page.Pinned == true ? "Remove from favorites" : "Add to favorites",
                () => { store.Update(page.Id, i => i.Pinned = i.Pinned == true ? null : true); Reload(); }));
            left.Children.Add(PageMenu(page));
        }
        bar.Children.Add(left);

        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var themes = new MenuFlyout();
        for (var i = 0; i < Doodle.Names.Length; i++)
        {
            var index = i;
            var item = new MenuFlyoutItem { Text = Doodle.Names[i] };
            item.Click += (_, _) => { actions.Theme(index); Build(); };
            themes.Items.Add(item);
        }
        static StackPanel Labelled(string glyph, string text)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            row.Children.Add(new FontIcon { Glyph = glyph, FontSize = 12 });
            row.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
            return row;
        }
        var theme = Doodle.Pill(Labelled("", Doodle.Names[Doodle.Theme]), null);
        theme.Flyout = themes;
        right.Children.Add(theme);
        right.Children.Add(Doodle.Pill(Labelled("", "Ambient"), actions.Ambient));
        right.Children.Add(Doodle.Pill(Labelled("", "Settings"), actions.Settings));
        right.Children.Add(Icon("", "Ask Wisp", actions.Wisp));
        Grid.SetColumn(right, 2);
        bar.Children.Add(right);
        return new Border { Child = bar, BorderBrush = Doodle.Line, BorderThickness = new Thickness(0, 0, 0, 1) };
    }

    Button PageMenu(Item page)
    {
        var menu = new MenuFlyout();
        MenuFlyoutItem Entry(string text, Action run)
        {
            var item = new MenuFlyoutItem { Text = text };
            item.Click += (_, _) => run();
            return item;
        }
        void Move(string? to)
        {
            store.Update(page.Id, i => i.Folder = to);
            Reload();
        }
        var move = new MenuFlyoutSubItem { Text = "Move to" };
        move.Items.Add(Entry("No folder", () => Move(null)));
        foreach (var name in store.Folders) move.Items.Add(Entry(name, () => Move(name)));
        move.Items.Add(Entry("New folder…", async () =>
        {
            var name = new TextBox { PlaceholderText = "Folder name" };
            var dialog = new ContentDialog { XamlRoot = root.XamlRoot, Title = "New folder", Content = name, PrimaryButtonText = "Move page there", CloseButtonText = "Cancel" };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary && name.Text.Trim().Length > 0) Move(name.Text.Trim());
        }));
        menu.Items.Add(move);
        menu.Items.Add(Entry("Copy", () => Copy(page.Text)));
        menu.Items.Add(Entry("Add picture…", AddPicture));
        menu.Items.Add(Entry("Add table", () => Append("| Item | Notes |\n| --- | --- |\n|  |  |")));
        menu.Items.Add(Entry("Add whiteboard", () =>
        {
            if (vault.Attach(System.Text.Encoding.UTF8.GetBytes("{\"nodes\":[],\"edges\":[]}"), "Whiteboard.canvas") is { } name) Append($"![[{name}]]");
        }));
        menu.Items.Add(Entry("Export as Markdown…", () => Export(page)));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Entry("Move to Trash", () => { store.Remove(page.Id); open = null; Reload(); }));
        var button = Icon("", "More", () => { });
        button.Flyout = menu;
        return button;
    }

    static void Copy(string text)
    {
        var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
        data.SetText(text);
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
    }

    void ShowContent()
    {
        content.Children.Clear();
        content.RowDefinitions.Clear();
        Rows(content, GridLength.Auto, Star, GridLength.Auto);
        Put(content, (FrameworkElement)TopBar(), 0);
        var searching = search.Text.Trim().Length > 0;
        if (!searching && Page is { } page) { Put(content, Document(page), 1); return; }

        var body = new StackPanel { MaxWidth = 820, Padding = new Thickness(22, 0, 22, 20) };
        var head = new Grid { Margin = new Thickness(10, 22, 10, 8) };
        var title = searching ? "Results" : Heading;
        head.Children.Add(Doodle.Text(title, 26, bold: true));
        Button? action = !searching && view == PocketView.All ? Doodle.Pill("New page", () => NewPage(), filled: true)
            : !searching && view == PocketView.Trash && store.Trash.Count > 0 ? Doodle.Pill("Empty Trash", EmptyTrash) : null;
        if (action is not null)
        {
            action.HorizontalAlignment = HorizontalAlignment.Right;
            head.Children.Add(action);
        }
        body.Children.Add(head);

        if (!searching && view == PocketView.Tasks) TaskRows(body);
        else if (!searching && view is PocketView.Routines or PocketView.Did)
        {
            var rows = view == PocketView.Routines ? actions.Routines() : actions.Did();
            if (rows.Count == 0) body.Children.Add(Empty(view == PocketView.Routines ? "Ask Wisp: “every weekday at 9, tell me what's due”." : "Everything Wisp does for you is listed here, kept on this PC only."));
            foreach (var (what, detail) in rows)
            {
                var line = new StackPanel { Margin = new Thickness(10, 6, 10, 6) };
                var head2 = Doodle.Text(what, 13.5);
                var small = Doodle.Text(detail, 11.5, soft: true);
                head2.TextWrapping = small.TextWrapping = TextWrapping.Wrap;
                line.Children.Add(head2);
                line.Children.Add(small);
                body.Children.Add(line);
            }
        }
        else
        {
            var items = searching ? store.Search(search.Text) : PocketViews.Items(store, view, argument, DateTimeOffset.Now);
            if (items.Count == 0) body.Children.Add(Empty(searching ? "Nothing matches." : view == PocketView.Trash ? "Deleted pages wait here." : "Nothing here yet."));
            foreach (var (name, group) in PocketViews.Groups(items, DateTimeOffset.Now))
            {
                var label = Doodle.Text(name, 11, soft: true, bold: true);
                label.Margin = new Thickness(10, 14, 10, 4);
                body.Children.Add(label);
                foreach (var item in group.Take(200)) body.Children.Add(Line(item));
            }
        }
        Put(content, new ScrollViewer { Content = body }, 1);
        if (!searching && view is PocketView.Tasks or PocketView.Trash or PocketView.Routines or PocketView.Did) return;
        Put(content, Composer(), 2);
    }

    static TextBlock Empty(string words)
    {
        var text = Doodle.Text(words, 13, soft: true);
        text.Margin = new Thickness(10);
        return text;
    }

    /// One line to add anything; the phrasing decides what it becomes.
    FrameworkElement Composer()
    {
        if (add.Parent is Panel old) old.Children.Remove(add);
        var line = new Grid { ColumnSpacing = 8, Padding = new Thickness(8, 3, 12, 3) };
        Columns(line, GridLength.Auto, Star, GridLength.Auto);
        line.Children.Add(Icon("", "Add a file", ChooseFile));
        Grid.SetColumn(add, 1);
        line.Children.Add(Doodle.Bare(add));
        var hint = Doodle.Text("↩", 12, soft: true);
        Grid.SetColumn(hint, 2);
        line.Children.Add(hint);
        var box = Doodle.Box(line, 10);
        box.MaxWidth = 776;
        box.Margin = new Thickness(22, 12, 22, 12);
        box.HorizontalAlignment = HorizontalAlignment.Stretch;
        return box;
    }

    void Add()
    {
        if (add.Text.Trim().Length == 0) return;
        var c = CaptureParser.Parse(add.Text.Trim());
        Item? item = c.Kind switch
        {
            CaptureKind.Note => new Item(Kind.Note, c.Text),
            CaptureKind.Link => new Item(Kind.Link, c.Text),
            CaptureKind.Memory => new Item(Kind.Memory, c.Text),
            CaptureKind.Reminder => new Item(Kind.Reminder, c.Text, c.At),
            _ => null,
        };
        if (item is null) { add.PlaceholderText = "Add a time, such as “at 5pm”."; add.Text = ""; return; }
        if (view == PocketView.Folder) item.Folder = argument;
        store.Add(item);
        add.Text = "";
        Reload();
    }

    async void ChooseFile()
    {
        var picker = new Windows.Storage.Pickers.FileOpenPicker();
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        if (await picker.PickSingleFileAsync() is not { } file) return;
        store.Add(Item.ForFile(file.Path));
        Reload();
    }

    UIElement Line(Item item)
    {
        var trash = view == PocketView.Trash && search.Text.Trim().Length == 0;
        var line = new Grid { ColumnSpacing = 10, Height = 44, Padding = new Thickness(10, 0, 10, 0), CornerRadius = new CornerRadius(8), Background = Doodle.Clear };
        Columns(line, GridLength.Auto, Star, GridLength.Auto, GridLength.Auto);
        void Place(FrameworkElement e, int column) { Grid.SetColumn(e, column); line.Children.Add(e); }

        if (item.Kind == Kind.Reminder && !trash)
        {
            Place(Icon(item.Done ? "" : "", item.Done ? "Mark not done" : "Mark done",
                () => { store.Update(item.Id, i => i.Done = !i.Done); Reload(); }), 0);
        }
        else Place(new FontIcon { Glyph = Glyph(item.Kind), FontSize = 13, Foreground = Doodle.Soft, Width = 28 }, 0);

        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var title = Doodle.Text(item.Kind == Kind.Note ? item.Title : item.Text.ReplaceLineEndings(" "), 13.5, bold: true);
        if (item.Done) title.TextDecorations = Windows.UI.Text.TextDecorations.Strikethrough;
        words.Children.Add(title);
        if (item.Kind == Kind.Note && item.Body.Trim().Length > 0) words.Children.Add(Doodle.Text(Wiki.Preview(item.Body), 11.5, soft: true));
        Place(words, 1);
        if (item.Folder is { } folder)
            Place(new Border
            {
                Child = Doodle.Text(folder, 11, soft: true), BorderBrush = Doodle.Line, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9), Padding = new Thickness(7, 1, 7, 2), VerticalAlignment = VerticalAlignment.Center,
            }, 2);

        var date = Doodle.Text((item.Due ?? item.Created).LocalDateTime.ToString(item.Due is null ? "d MMM" : "d MMM, t"), 11.5, soft: true);
        // The date gives way to copy and delete while the pointer is on the row.
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Visibility = Visibility.Collapsed };
        if (trash) tools.Children.Add(Doodle.Pill("Put back", () => { store.Restore(item.Id); Reload(); }));
        else
        {
            tools.Children.Add(Icon("", "Copy", () => Copy(item.Text)));
            tools.Children.Add(Icon("", "Delete", () => { store.Remove(item.Id); Reload(); }));
        }
        var end = new Grid { MinWidth = 90 };
        date.HorizontalAlignment = tools.HorizontalAlignment = HorizontalAlignment.Right;
        end.Children.Add(date);
        end.Children.Add(tools);
        Place(end, 3);

        line.PointerEntered += (_, _) => { line.Background = Doodle.Wash(0.05); tools.Visibility = Visibility.Visible; date.Visibility = Visibility.Collapsed; };
        line.PointerExited += (_, _) => { line.Background = Doodle.Clear; tools.Visibility = Visibility.Collapsed; date.Visibility = Visibility.Visible; };
        words.Tapped += (_, _) => { if (!trash) Select(item.Id); };
        return line;
    }

    void TaskRows(StackPanel body)
    {
        var tasks = Tasks.Open(store.Items).Take(100).ToList();
        if (tasks.Count == 0) body.Children.Add(Empty("No open tasks. Type [] at the start of a line in any page."));
        foreach (var task in tasks)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(10, 4, 10, 4) };
            line.Children.Add(Icon("", "Mark done", () =>
            {
                store.Update(task.NoteId, i => i.Text = i.Text[..task.Location] + Lists.Done + i.Text[(task.Location + Lists.Open.Length)..]);
                Reload();
            }));
            var words = new StackPanel();
            words.Children.Add(Doodle.Text(task.Text, 13.5));
            var detail = string.Join(" · ", new[] { task.NoteTitle, task.At?.LocalDateTime.ToString("d MMM, t") ?? "" }.Where(s => s.Length > 0));
            if (detail.Length > 0) words.Children.Add(Doodle.Text(detail, 11.5, soft: true));
            words.Tapped += (_, _) => Select(task.NoteId);
            line.Children.Add(words);
            body.Children.Add(line);
        }
    }

    async void EmptyTrash()
    {
        var dialog = new ContentDialog
        {
            XamlRoot = root.XamlRoot, Title = $"Permanently delete {store.Trash.Count} pages?", Content = "This cannot be undone.",
            PrimaryButtonText = "Delete", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        store.EmptyTrash();
        Reload();
    }

    FrameworkElement Document(Item item)
    {
        var page = new Grid { Padding = new Thickness(40, 22, 40, 22), MaxWidth = 800, RowSpacing = 10 };
        Rows(page, Star, GridLength.Auto);
        if (item.Kind == Kind.Note)
        {
            FrameworkElement body;
            var blocks = Block.Parse(item.Text);
            if (blocks.Any(b => b.Kind != BlockKind.Text))
            {
                // Typing in a part keeps the same view, so the cursor stays where it is.
                if (drawn is not { } kept || kept.Id != item.Id || kept.Text != item.Text)
                    drawn = (item.Id, item.Text, new ScrollViewer { Content = Rendered(item.Id, blocks) });
                var view = drawn.Value.View;
                if (view.Parent is Panel holder) holder.Children.Remove(view);
                body = view;
            }
            else
            {
                if (editor.View.Parent is Panel old) old.Children.Remove(editor.View);
                editor.Text = item.Text;
                body = editor.View;
            }
            Put(page, body, 0);
            var links = Wiki.Backlinks(item, store.Items);
            if (links.Count > 0)
            {
                var from = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                from.Children.Add(Doodle.Text("Linked from", 11, soft: true, bold: true));
                foreach (var link in links.Take(6)) from.Children.Add(Doodle.Pill(link.Title, () => Select(link.Id)));
                Put(page, from, 1);
            }
            return page;
        }

        var panel = new StackPanel { Spacing = 10 };
        var title = Doodle.Text(item.Text, 26, bold: true);
        title.TextWrapping = TextWrapping.Wrap;
        title.IsTextSelectionEnabled = true;
        panel.Children.Add(title);
        panel.Children.Add(Doodle.Text($"{item.Kind} · {item.Created.LocalDateTime:g}", 12, soft: true));
        if (item.Path is { } path) panel.Children.Add(Doodle.Text(path, 12));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (item.Kind == Kind.Reminder)
            buttons.Children.Add(Doodle.Pill(item.Done ? "Mark not done" : "Mark done", () => { store.Update(item.Id, i => i.Done = !i.Done); Reload(); }, filled: true));
        if (item.Kind is Kind.Link or Kind.File) buttons.Children.Add(Doodle.Pill("Open", () => Launch(item), filled: true));
        buttons.Children.Add(Doodle.Pill("Copy", () => Copy(item.Text)));
        buttons.Children.Add(Doodle.Pill("Delete", () => { store.Remove(item.Id); open = null; Reload(); }));
        panel.Children.Add(buttons);
        Put(page, panel, 0);
        return page;
    }

    static async void Launch(Item item)
    {
        try
        {
            if (item.Kind == Kind.Link && Uri.TryCreate(item.Text.Trim(), UriKind.Absolute, out var url) && url.Scheme is "http" or "https")
                await Windows.System.Launcher.LaunchUriAsync(url);
            else if (item.Path is { } path)
                await Windows.System.Launcher.LaunchFileAsync(await Windows.Storage.StorageFile.GetFileFromPathAsync(path));
        }
        catch (Exception e) { System.Diagnostics.Debug.WriteLine(e); } // moved or deleted
    }

    void Append(string block)
    {
        if (Page is not { } page) return;
        store.Update(page.Id, i => i.Text = i.Text.TrimEnd('\n') + "\n\n" + block + "\n");
        Reload();
    }

    async void AddPicture()
    {
        var picker = new Windows.Storage.Pickers.FileOpenPicker();
        foreach (var kind in new[] { ".png", ".jpg", ".jpeg", ".gif", ".webp" }) picker.FileTypeFilter.Add(kind);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        if (await picker.PickSingleFileAsync() is not { } file) return;
        // A copy goes beside the pages, as on the Mac.
        if (vault.Attach(await File.ReadAllBytesAsync(file.Path), file.Name) is { } name)
        {
            Append($"![[{name}]]");
        }
    }

    NoteEditor Editor(bool toolbar = true) => new(toolbar) { Pages = () => store.Items.Where(i => i.Kind == Kind.Note && i.Id != open).Select(i => i.Title) };

    /// The page with its tables and pictures drawn where they are, all of it still editable.
    StackPanel Rendered(Guid id, List<Block> blocks)
    {
        // Somewhere to keep writing after a picture or table that ends the page.
        if (blocks[^1].Kind != BlockKind.Text) blocks.Add(new(BlockKind.Text, ""));
        var panel = new StackPanel { Spacing = 10 };
        void Save()
        {
            var text = Block.Join(blocks);
            if (drawn is { } kept && kept.Id == id) drawn = (id, text, kept.View);
            Keep(text);
        }
        void Redraw()
        {
            drawn = null;
            Save();
            ShowContent();
        }
        for (var index = 0; index < blocks.Count; index++)
        {
            var i = index;
            var block = blocks[i];
            if (block.Kind == BlockKind.Table && block.Rows is { Count: > 0 } rows) panel.Children.Add(TableView(rows, Save, Redraw));
            else if (block.Kind == BlockKind.Image && vault.Attachment(block.Value) is { } path && File.Exists(path))
                panel.Children.Add(new Image { Source = new BitmapImage(new Uri(path)), MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Left });
            else if (block.Kind == BlockKind.Text)
            {
                var part = Editor(toolbar: false);
                part.Text = block.Value;
                part.Changed += text => { blocks[i] = new(BlockKind.Text, text); Save(); };
                panel.Children.Add(part.View);
            }
            else if (block.Kind == BlockKind.Board && vault.Attachment(block.Value) is { } file && File.Exists(file)) panel.Children.Add(BoardView.Make(file));
            else panel.Children.Add(Doodle.Text($"[{block.Value}]", 14, soft: true));
        }
        return panel;
    }

    bool asBoard;

    /// A Markdown table you can type in. With a "Status" column it also shows as a board.
    StackPanel TableView(List<List<string>> rows, Action save, Action redraw)
    {
        var holder = new StackPanel { Spacing = 6 };
        var columns = rows.Max(r => r.Count);
        var status = rows[0].FindIndex(c => c.Equals("Status", StringComparison.OrdinalIgnoreCase));
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        if (status >= 0)
        {
            tools.Children.Add(Doodle.Pill("Table", () => { asBoard = false; redraw(); }, filled: !asBoard));
            tools.Children.Add(Doodle.Pill("Board", () => { asBoard = true; redraw(); }, filled: asBoard));
        }
        if (status >= 0 && asBoard)
        {
            var board = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            var names = new[] { "To do", "Doing", "Done" }.Concat(rows.Skip(1).Select(r => r[status]).Where(s => s.Length > 0)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var name in names)
            {
                var column = new StackPanel { Width = 170, Spacing = 6 };
                column.Children.Add(Doodle.Text(name, 12, soft: true, bold: true));
                foreach (var row in rows.Skip(1).Where(r => r[status].Equals(name, StringComparison.OrdinalIgnoreCase) || (r[status].Length == 0 && name == "To do")))
                {
                    var card = Doodle.Pill(row[status == 0 && columns > 1 ? 1 : 0], null);
                    card.HorizontalAlignment = HorizontalAlignment.Stretch;
                    var move = new MenuFlyout();
                    foreach (var to in names)
                    {
                        var entry = new MenuFlyoutItem { Text = "Move to " + to };
                        entry.Click += (_, _) => { row[status] = to; redraw(); };
                        move.Items.Add(entry);
                    }
                    card.Flyout = move;
                    column.Children.Add(card);
                }
                board.Children.Add(column);
            }
            holder.Children.Add(tools);
            holder.Children.Add(new ScrollViewer { Content = board, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled });
            return holder;
        }
        var table = new Grid { HorizontalAlignment = HorizontalAlignment.Left };
        for (var c = 0; c < columns; c++) table.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        for (var r = 0; r < rows.Count; r++)
        {
            table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (var c = 0; c < columns; c++)
            {
                var (row, column) = (r, c);
                var cell = new TextBox { Text = rows[r][c], MinWidth = 120, FontSize = 13, CornerRadius = new CornerRadius(0), FontWeight = r == 0 ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Normal };
                cell.TextChanged += (_, _) =>
                {
                    if (rows[row][column] == cell.Text) return;
                    rows[row][column] = cell.Text;
                    save();
                };
                Grid.SetRow(cell, r);
                Grid.SetColumn(cell, c);
                table.Children.Add(cell);
            }
        }
        tools.Children.Add(Doodle.Pill("+ Row", () => { rows.Add(Enumerable.Repeat("", columns).ToList()); redraw(); }));
        tools.Children.Add(Doodle.Pill("+ Column", () => { foreach (var row in rows) row.Add(""); redraw(); }));
        var more = new MenuFlyout();
        var sort = new MenuFlyoutSubItem { Text = "Sort by" };
        var drop = new MenuFlyoutSubItem { Text = "Remove row" };
        for (var c = 0; c < columns; c++)
        {
            var column = c;
            var entry = new MenuFlyoutItem { Text = rows[0][c].Length > 0 ? rows[0][c] : $"Column {c + 1}" };
            entry.Click += (_, _) => { Tables.Sort(rows, column); redraw(); };
            sort.Items.Add(entry);
        }
        foreach (var row in rows.Skip(1).Take(40))
        {
            var entry = new MenuFlyoutItem { Text = row.FirstOrDefault(c => c.Length > 0) ?? "(empty row)" };
            entry.Click += (_, _) => { rows.Remove(row); redraw(); };
            drop.Items.Add(entry);
        }
        more.Items.Add(sort);
        more.Items.Add(drop);
        if (columns > 1)
        {
            var last = new MenuFlyoutItem { Text = "Remove last column" };
            last.Click += (_, _) => { foreach (var row in rows) row.RemoveAt(row.Count - 1); redraw(); };
            more.Items.Add(last);
        }
        var dots = Doodle.Pill("…", null);
        dots.Flyout = more;
        tools.Children.Add(dots);
        holder.Children.Add(table);
        holder.Children.Add(tools);
        return holder;
    }

    async void Export(Item page)
    {
        var picker = new Windows.Storage.Pickers.FileSavePicker { SuggestedFileName = string.Concat(page.Title.Split(Path.GetInvalidFileNameChars())) };
        picker.FileTypeChoices.Add("Markdown", [".md"]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        if (await picker.PickSaveFileAsync() is { } file) await Windows.Storage.FileIO.WriteTextAsync(file, page.Text);
    }

    void Keep(string text)
    {
        if (Page is not { } page || text == page.Text) return;
        var title = page.Title;
        store.Update(page.Id, i => i.Text = text);
        if (page.Title != title) Sidebar();
    }
}
