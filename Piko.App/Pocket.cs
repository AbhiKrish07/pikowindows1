using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Piko.Core;

namespace Piko.App;

/// The pocket, laid out like the Mac's Studio: a sidebar of views and folders, the chosen list or page,
/// and one bar that takes anything.
sealed class NotesWindow : Window
{
    readonly Store store;
    readonly Vault vault;
    readonly TextBox search = new() { PlaceholderText = "Search" };
    readonly StackPanel side = new() { Spacing = 2 };
    readonly Grid main = new() { Padding = new Thickness(24, 16, 24, 12), RowSpacing = 10 };
    readonly TextBox add = new() { PlaceholderText = "Add a note, link, \"remember …\" or \"remind me …\"" };
    readonly NoteEditor editor = new();
    PocketView view = PocketView.Home;
    string folder = "";
    Guid? current;
    bool reading;

    public NotesWindow(Store store, Vault vault)
    {
        this.store = store;
        this.vault = vault;
        Title = "Piko";
        var left = new Grid { RowSpacing = 8, Padding = new Thickness(12) };
        foreach (var height in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
            left.RowDefinitions.Add(new RowDefinition { Height = height });
        left.Children.Add(search);
        var scroll = new ScrollViewer { Content = side };
        Grid.SetRow(scroll, 1);
        left.Children.Add(scroll);
        var fresh = Quiet("＋  New page", NewPage);
        Grid.SetRow(fresh, 2);
        left.Children.Add(fresh);

        var right = new Grid { RowSpacing = 0 };
        right.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        right.Children.Add(main);
        add.Margin = new Thickness(24, 0, 24, 14);
        Grid.SetRow(add, 1);
        right.Children.Add(add);

        var root = new Grid { Background = Doodle.Background, RequestedTheme = Doodle.Mode };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        root.Children.Add(left);
        Grid.SetColumn(right, 1);
        root.Children.Add(right);
        Content = root;
        this.Size(980, 660);

        search.TextChanged += (_, _) => { current = null; Reload(); };
        add.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter || add.Text.Trim().Length == 0) return;
            var c = CaptureParser.Parse(add.Text.Trim());
            Item? item = c.Kind switch
            {
                CaptureKind.Note => new Item(Kind.Note, c.Text),
                CaptureKind.Link => new Item(Kind.Link, c.Text),
                CaptureKind.Memory => new Item(Kind.Memory, c.Text),
                CaptureKind.Reminder => new Item(Kind.Reminder, c.Text, c.At),
                _ => null,
            };
            if (item is null) { add.Header = "Add a time, such as \"at 5pm\"."; return; }
            add.Header = null;
            if (view == PocketView.Folder) item.Folder = folder;
            store.Add(item);
            add.Text = "";
            Reload();
        };
        editor.Changed += Keep;
        Reload();
    }

    static Button Quiet(string text, Action run)
    {
        var button = new Button
        {
            Content = text, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
            Background = new SolidColorBrush(Draw.Black(0)), BorderThickness = new Thickness(0),
        };
        button.Click += (_, _) => run();
        return button;
    }

    static TextBlock Words(string text, double size, bool soft = false, bool bold = false) => new()
    {
        Text = text, FontSize = size, Foreground = soft ? Doodle.Soft : Doodle.Ink, TextTrimming = TextTrimming.CharacterEllipsis,
        FontWeight = bold ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
    };

    void Go(PocketView to, string inFolder = "")
    {
        view = to;
        folder = inFolder;
        current = null;
        Reload();
    }

    public void Select(Guid id)
    {
        current = id;
        search.Text = "";
        Reload();
    }

    public void NewPage()
    {
        var page = new Item(Kind.Note, "") { Folder = view == PocketView.Folder ? folder : null };
        store.Add(page);
        current = page.Id;
        reading = false;
        search.Text = "";
        Reload();
        editor.Focus();
    }

    Item? Page => store.Items.FirstOrDefault(i => i.Id == current && i.Kind == Kind.Note);

    public void Reload()
    {
        Sidebar();
        main.Children.Clear();
        main.RowDefinitions.Clear();
        if (Page is { } page) ShowPage(page);
        else ShowList();
    }

    void Sidebar()
    {
        side.Children.Clear();
        var now = DateTimeOffset.Now;
        void Row(string title, PocketView to, string inFolder = "")
        {
            var count = PocketViews.Items(store, to, inFolder, "", now).Count;
            var button = Quiet(count > 0 ? $"{title}   {count}" : title, () => Go(to, inFolder));
            if (view == to && folder == inFolder && current is null) button.Background = new SolidColorBrush(Draw.Fade(Doodle.Ink.Color, 0.1));
            side.Children.Add(button);
        }
        Row("Home", PocketView.Home);
        Row("Today", PocketView.Today);
        side.Children.Add(Words("Pocket", 11, soft: true));
        Row("Notes", PocketView.Notes);
        Row("Links", PocketView.Links);
        Row("Files", PocketView.Files);
        Row("Memories", PocketView.Memories);
        Row("Reminders", PocketView.Reminders);
        if (store.Folders.Count > 0) side.Children.Add(Words("Folders", 11, soft: true));
        foreach (var name in store.Folders) Row(name, PocketView.Folder, name);
        Row("Trash", PocketView.Trash);
    }

    void ShowList()
    {
        main.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        main.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        main.Children.Add(Words(view == PocketView.Folder ? folder : view.ToString(), 28, bold: true));
        var rows = new StackPanel { Spacing = 2 };
        var items = PocketViews.Items(store, view, folder, search.Text, DateTimeOffset.Now);
        if (view is PocketView.Home or PocketView.Folder)
            foreach (var group in items.GroupBy(i => i.Kind).OrderBy(g => g.Key))
            {
                rows.Children.Add(Words($"{group.Key}s  {group.Count()}".Replace("Memorys", "Memories"), 12, soft: true, bold: true));
                foreach (var item in group.Take(100)) rows.Children.Add(Line(item));
            }
        else foreach (var item in items.Take(300)) rows.Children.Add(Line(item));
        if (items.Count == 0) rows.Children.Add(Words(search.Text.Length > 0 ? "Nothing matches." : "Nothing here yet.", 13, soft: true));
        var scroll = new ScrollViewer { Content = rows };
        Grid.SetRow(scroll, 1);
        main.Children.Add(scroll);
    }

    UIElement Line(Item item)
    {
        var line = new Grid { ColumnSpacing = 8, Padding = new Thickness(4, 5, 4, 5), Background = new SolidColorBrush(Draw.Black(0)) };
        foreach (var width in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto })
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        void Place(FrameworkElement e, int column)
        {
            e.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(e, column);
            line.Children.Add(e);
        }
        if (item.Kind == Kind.Reminder && view != PocketView.Trash)
        {
            var done = new CheckBox { IsChecked = item.Done, MinWidth = 0 };
            done.Click += (_, _) => { store.Update(item.Id, i => i.Done = done.IsChecked == true); Reload(); };
            Place(done, 0);
        }
        else Place(new FontIcon { FontSize = 13, Glyph = item.Kind switch { Kind.Link => "", Kind.File => "", Kind.Memory => "", Kind.Reminder => "", _ => "" } }, 0);
        var text = Words(item.Title, 14);
        text.Tapped += (_, _) => Open(item);
        Place(text, 1);
        Place(Words((item.Due ?? item.Created).LocalDateTime.ToString(item.Due is null ? "MMM d" : "MMM d, t"), 11, soft: true), 2);
        var trash = view == PocketView.Trash;
        var button = new Button { Content = new FontIcon { Glyph = trash ? "" : "", FontSize = 12 }, Background = new SolidColorBrush(Draw.Black(0)), BorderThickness = new Thickness(0) };
        ToolTipService.SetToolTip(button, trash ? "Put back" : "Delete");
        button.Click += (_, _) =>
        {
            if (trash) store.Restore(item.Id);
            else store.Remove(item.Id);
            Reload();
        };
        Place(button, 3);
        return line;
    }

    async void Open(Item item)
    {
        if (view == PocketView.Trash) return;
        if (item.Kind == Kind.Note) { current = item.Id; Reload(); return; }
        try
        {
            if (item.Kind == Kind.Link && Uri.TryCreate(item.Text.Trim(), UriKind.Absolute, out var url) && url.Scheme is "http" or "https")
                await Windows.System.Launcher.LaunchUriAsync(url);
            else if (item.Kind == Kind.File && item.Path is { } path)
                await Windows.System.Launcher.LaunchFileAsync(await Windows.Storage.StorageFile.GetFileFromPathAsync(path));
        }
        catch (Exception e) { System.Diagnostics.Debug.WriteLine(e); } // moved or deleted
    }

    void ShowPage(Item page)
    {
        main.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        main.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        void Tool(string title, Action run)
        {
            var button = new Button { Content = title };
            button.Click += (_, _) => run();
            bar.Children.Add(button);
        }
        Tool("‹ Back", () => { current = null; Reload(); });

        var menu = new MenuFlyout();
        void Move(string? to)
        {
            store.Update(page.Id, i => i.Folder = to);
            Reload();
        }
        var none = new MenuFlyoutItem { Text = "No folder" };
        none.Click += (_, _) => Move(null);
        menu.Items.Add(none);
        foreach (var name in store.Folders)
        {
            var item = new MenuFlyoutItem { Text = name };
            item.Click += (_, _) => Move(name);
            menu.Items.Add(item);
        }
        var make = new MenuFlyoutItem { Text = "New folder…" };
        make.Click += async (_, _) =>
        {
            var name = new TextBox { PlaceholderText = "Folder name" };
            var dialog = new ContentDialog { XamlRoot = main.XamlRoot, Title = "New folder", Content = name, PrimaryButtonText = "Move page there", CloseButtonText = "Cancel" };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary && name.Text.Trim().Length > 0) Move(name.Text.Trim());
        };
        menu.Items.Add(make);
        bar.Children.Add(new Button { Content = page.Folder ?? "No folder", Flyout = menu });

        Tool(page.Pinned == true ? "Unpin" : "Pin", () => { store.Update(page.Id, i => i.Pinned = i.Pinned != true); Reload(); });
        Tool("Add picture…", AddPicture);
        Tool("Add table", () => Append("| Item | Notes |\n| --- | --- |\n|  |  |"));
        Tool(reading ? "Edit" : "View", () => { reading = !reading; Reload(); });
        Tool("Delete", () => { store.Remove(page.Id); current = null; Reload(); });
        main.Children.Add(bar);

        FrameworkElement body;
        if (reading) body = new ScrollViewer { Content = Rendered(page.Text) };
        else
        {
            editor.Text = page.Text;
            body = editor.View;
        }
        Grid.SetRow(body, 1);
        main.Children.Add(body);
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
        if (vault.Attach(await File.ReadAllBytesAsync(file.Path), file.Name) is { } name) Append($"![[{name}]]");
    }

    /// The page with its tables and pictures drawn.
    StackPanel Rendered(string text)
    {
        var panel = new StackPanel { Spacing = 10 };
        foreach (var block in Block.Parse(text))
        {
            if (block.Kind == BlockKind.Table && block.Rows is { Count: > 0 } rows)
            {
                var table = new Grid { HorizontalAlignment = HorizontalAlignment.Left };
                var columns = rows.Max(r => r.Count);
                for (var c = 0; c < columns; c++) table.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                for (var r = 0; r < rows.Count; r++)
                {
                    table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    for (var c = 0; c < columns; c++)
                    {
                        var words = Words(c < rows[r].Count ? rows[r][c] : "", 13, bold: r == 0);
                        var cell = new Border { Child = words, MinWidth = 120, Padding = new Thickness(8, 4, 8, 4), BorderBrush = Doodle.Soft, BorderThickness = new Thickness(0.5) };
                        Grid.SetRow(cell, r);
                        Grid.SetColumn(cell, c);
                        table.Children.Add(cell);
                    }
                }
                panel.Children.Add(table);
            }
            else if (block.Kind == BlockKind.Image && vault.Attachment(block.Value) is { } path && File.Exists(path))
                panel.Children.Add(new Image { Source = new BitmapImage(new Uri(path)), MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Left });
            else
            {
                var words = Words(block.Kind == BlockKind.Text ? block.Value : $"[{block.Value}]", 14);
                words.TextWrapping = TextWrapping.Wrap;
                words.IsTextSelectionEnabled = true;
                panel.Children.Add(words);
            }
        }
        return panel;
    }

    void Keep(string text)
    {
        if (Page is not { } page || text == page.Text) return;
        store.Update(page.Id, i => i.Text = text);
    }
}
