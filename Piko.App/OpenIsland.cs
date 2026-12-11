using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Piko.Assistant;
using Piko.Core;
using Windows.ApplicationModel.DataTransfer;

namespace Piko.App;

enum IslandTab { Home, Shelf, Clips, Agents, Web, Call }

/// What the open island reaches in the rest of the app.
sealed record IslandHost(Store Store, ClipHistory Clips, ClipWatcher Watcher, Action Ambient, Action Pocket, Action Settings, Func<bool> ClaudeConnected, Action ToggleClaude, Func<Task<List<AgentChange>>> Changes, Func<Task<Usage>> Usage, Jobs Jobs, Func<string> Folder, Action ChooseFolder, Action<string> RunJob, UIElement Web, Func<List<string>> Widgets, Func<List<string>> Quick, Func<string> City);

/// The open island: Home, File shelf, Recent copies and Agents.
sealed partial class IslandWindow
{
    readonly Grid open = new() { Margin = new Thickness(12, 0, 12, 12), RowSpacing = 6, Visibility = Visibility.Collapsed };
    readonly Grid body = new();
    readonly StackPanel tabs = new() { Orientation = Orientation.Horizontal, Spacing = 4, HorizontalAlignment = HorizontalAlignment.Left };
    IslandTab tab = IslandTab.Home;
    string clipFilter = "Recent", clipQuery = "";
    IslandHost? host;
    List<AgentChange>? changes;
    Usage? usage;
    string goal = "";
    string openChange = "";
    bool scanning;

    static Button Small(string glyph, string name, Action act)
    {
        var button = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 13 }, Width = 30, Height = 26, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0),
            Background = Parts.White(0.07), BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(13),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, name);
        ToolTipService.SetToolTip(button, name);
        button.Click += (_, _) => act();
        return button;
    }

    static Button Chip(string title, bool chosen, Action act)
    {
        var button = new Button
        {
            Content = title, FontSize = 11, MinWidth = 0, MinHeight = 0, Padding = new Thickness(9, 3, 9, 4), BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(11), Background = Parts.White(chosen ? 0.9 : 0.1), Foreground = chosen ? Parts.Black() : Parts.White(0.85),
        };
        button.Resources["ButtonBackgroundPointerOver"] = button.Background;
        button.Resources["ButtonForegroundPointerOver"] = button.Foreground;
        button.Click += (_, _) => act();
        return button;
    }

    static Border Tile(UIElement child) => new() { Child = child, Background = Parts.White(0.07), CornerRadius = new CornerRadius(16), Padding = new Thickness(12) };

    static TextBlock Words(string text, double size, bool bold = false, double opacity = 1)
    {
        var block = Parts.Label(size, bold, opacity);
        block.Text = text;
        return block;
    }

    public void Attach(IslandHost to, Grid root)
    {
        host = to;
        open.RowDefinitions.Add(new RowDefinition { Height = new GridLength(38) });
        open.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, HorizontalAlignment = HorizontalAlignment.Right };
        right.Children.Add(Small("", "Ambient mode", () => { SetMode(IslandMode.Closed); host.Ambient(); }));
        right.Children.Add(Small("", "Open pocket", () => { SetMode(IslandMode.Closed); host.Pocket(); }));
        right.Children.Add(Small("", "Settings", () => { SetMode(IslandMode.Closed); host.Settings(); }));
        right.Children.Add(Small(Parts.Close, "Close", () => SetMode(IslandMode.Closed)));
        var bar = new Grid { Margin = new Thickness(4, 6, 4, 0) };
        bar.Children.Add(tabs);
        bar.Children.Add(right);
        open.Children.Add(bar);
        Grid.SetRow(body, 1);
        open.Children.Add(body);
        root.Children.Add(open);

        root.Tapped += (_, _) => { if (mode is IslandMode.Closed or IslandMode.Peek) Open(tab); };
        root.AllowDrop = true;
        root.DragOver += (_, e) =>
        {
            if (!e.DataView.Contains(StandardDataFormats.StorageItems) || mode == IslandMode.Ask) return;
            e.AcceptedOperation = DataPackageOperation.Link;
            if (mode != IslandMode.Open || tab != IslandTab.Shelf) Open(IslandTab.Shelf);
        };
        root.Drop += async (_, e) =>
        {
            if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
            foreach (var item in await e.DataView.GetStorageItemsAsync()) host.Store.Add(Item.ForFile(item.Path));
            Open(IslandTab.Shelf);
        };
        root.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Escape) SetMode(IslandMode.Closed); };
        // A click anywhere else closes it.
        Activated += (_, e) => { if (e.WindowActivationState == WindowActivationState.Deactivated && mode == IslandMode.Open && !Forced) SetMode(IslandMode.Closed); };
    }

    public void Open(IslandTab which)
    {
        if (host is null) return;
        tab = which;
        if (which == IslandTab.Agents) Rescan();
        if (mode != IslandMode.Open)
        {
            SetMode(IslandMode.Open);
            // Typing in the island needs the keyboard.
            Focusable(true);
            Activate();
        }
        Place();
        Refresh();
    }

    public void Refresh()
    {
        if (host is null || mode != IslandMode.Open) return;
        tabs.Children.Clear();
        foreach (var (which, glyph, name) in new[] { (IslandTab.Home, "", "Home"), (IslandTab.Shelf, "", "File shelf"), (IslandTab.Clips, "", "Recent copies") })
        {
            var button = Small(glyph, name, () => Open(which));
            button.Background = Parts.White(tab == which ? 0.18 : 0.07);
            tabs.Children.Add(button);
        }
        tabs.Children.Add(Chip("Agents", tab == IslandTab.Agents, () => Open(IslandTab.Agents)));
        tabs.Children.Add(Chip("Web", tab == IslandTab.Web, () => Open(IslandTab.Web)));
        if (call is not null) tabs.Children.Add(Chip("Call", tab == IslandTab.Call, () => Open(IslandTab.Call)));
        // The page stays put; rebuilding it would lose what is being typed.
        if (tab == IslandTab.Web && body.Children.Count == 1 && body.Children[0] == host.Web) return;
        body.Children.Clear();
        body.Children.Add(tab switch
        {
            IslandTab.Web => host.Web,
            IslandTab.Call => Call(),
            IslandTab.Home => Home(),
            IslandTab.Shelf => Shelf(),
            IslandTab.Clips => Recent(),
            _ => Agents(),
        });
    }

    /// The chosen widgets, three to a row.
    UIElement Home()
    {
        var chosen = host!.Widgets();
        var grid = new Grid { ColumnSpacing = 7, RowSpacing = 7 };
        for (var i = 0; i < 3; i++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(i == 0 && chosen.Count > 0 && chosen[0] == "music" ? 330 : 1, i == 0 && chosen.Count > 0 && chosen[0] == "music" ? GridUnitType.Pixel : GridUnitType.Star) });
        for (var i = 0; i < chosen.Count; i++)
        {
            if (i % 3 == 0) grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(162) });
            var inside = chosen[i] switch { "music" => Music(), "tasks" => TaskTile(), "clock" => Clock(), var other => Extra(other) };
            if (inside is null) continue;
            var tile = Tile(inside);
            Grid.SetColumn(tile, i % 3);
            Grid.SetRow(tile, i / 3);
            grid.Children.Add(tile);
        }
        return grid;
    }

    UIElement Music()
    {
        var cover = Parts.Cover();
        Parts.Fill(cover, media, 100);
        var song = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Width = 190 };
        song.Children.Add(Words(media.Any ? media.Title : "Nothing playing", 14, true));
        song.Children.Add(Words(media.Any ? media.Artist : "Play something", 12, false, 0.55));
        var transport = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
        transport.Children.Add(Small(Parts.Previous, "Previous track", async () => await media.Previous()));
        transport.Children.Add(Small(media.Playing ? Parts.Pause : Parts.Play, "Play or pause", async () => await media.Toggle()));
        transport.Children.Add(Small(Parts.Next, "Next track", async () => await media.Next()));
        song.Children.Add(transport);
        var music = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        music.Children.Add(cover);
        music.Children.Add(song);
        return music;
    }

    UIElement TaskTile()
    {
        var list = new StackPanel { Spacing = 2 };
        list.Children.Add(Words("Tasks", 13, true));
        var open = host!.Store.Items.Where(i => i.Kind == Kind.Reminder && !i.Done).OrderBy(i => i.Due ?? DateTimeOffset.MaxValue).Take(3).ToList();
        if (open.Count == 0) list.Children.Add(Words("All done. Add one below.", 11, false, 0.55));
        foreach (var item in open)
        {
            var when = item.Due is { } due ? $"  ·  {due.LocalDateTime:t}" : "";
            var check = new CheckBox { Content = Words(item.Text + when, 12), MinHeight = 24, Padding = new Thickness(6, 0, 0, 0) };
            check.Checked += (_, _) => { host.Store.Update(item.Id, i => i.Done = true); Refresh(); };
            list.Children.Add(check);
        }
        var add = new TextBox { PlaceholderText = "Add a task… \"call Sam at 5pm\"", FontSize = 11, MinHeight = 28, VerticalAlignment = VerticalAlignment.Bottom };
        add.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter || string.IsNullOrWhiteSpace(add.Text)) return;
            var parsed = CaptureParser.Parse("remind me " + add.Text.Trim());
            host.Store.Add(new Item(Kind.Reminder, parsed.Text.Length > 0 ? parsed.Text : add.Text.Trim(), parsed.At));
            Refresh();
        };
        var tasks = new Grid();
        tasks.Children.Add(list);
        tasks.Children.Add(add);
        return tasks;
    }

    static UIElement Clock()
    {
        var clock = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Spacing = 2 };
        foreach (var (text, size, opacity) in new[] { (DateTime.Now.ToString("t"), 23.0, 1.0), (DateTime.Now.ToString("dddd"), 12, 1), (DateTime.Now.ToString("d MMMM"), 11, 0.55) })
        {
            var line = Words(text, size, size > 20, opacity);
            line.HorizontalAlignment = HorizontalAlignment.Center;
            clock.Children.Add(line);
        }
        return clock;
    }

    static ScrollViewer Sideways(StackPanel cards) => new()
    {
        Content = cards, HorizontalScrollMode = ScrollMode.Enabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
        VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
    };

    /// A parked file: click to open, drag it out into another app.
    UIElement Shelf()
    {
        var files = host!.Store.Items.Where(i => i.Kind == Kind.File && i.Path is not null).ToList();
        if (files.Count == 0)
        {
            var empty = Words("Drop files here to keep them close.", 12, false, 0.55);
            empty.HorizontalAlignment = HorizontalAlignment.Center;
            empty.VerticalAlignment = VerticalAlignment.Center;
            return Tile(empty);
        }
        var cards = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var item in files)
        {
            var inside = new StackPanel { Spacing = 6, Width = 110 };
            inside.Children.Add(new FontIcon { Glyph = "", FontSize = 28 });
            var name = Words(item.Text, 11);
            name.HorizontalAlignment = HorizontalAlignment.Center;
            inside.Children.Add(name);
            var remove = Small(Parts.Close, "Remove from shelf (the file stays)", () => { host.Store.Remove(item.Id); Refresh(); });
            remove.HorizontalAlignment = HorizontalAlignment.Center;
            inside.Children.Add(remove);
            var card = Tile(inside);
            card.CanDrag = true;
            card.DragStarting += async (_, e) =>
            {
                var wait = e.GetDeferral();
                try { e.Data.SetStorageItems([await Windows.Storage.StorageFile.GetFileFromPathAsync(item.Path)]); }
                catch (Exception) { e.Cancel = true; } // moved or deleted
                finally { wait.Complete(); }
            };
            card.DoubleTapped += async (_, _) =>
            {
                try { await Windows.System.Launcher.LaunchFileAsync(await Windows.Storage.StorageFile.GetFileFromPathAsync(item.Path)); }
                catch (Exception e) { System.Diagnostics.Debug.WriteLine(e); }
            };
            cards.Children.Add(card);
        }
        return Sideways(cards);
    }

    UIElement Recent()
    {
        var grid = new Grid { RowSpacing = 8 };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var filters = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        foreach (var name in new[] { "Recent", "Code", "Text", "Files", "Images", "Colors", "Links" })
            filters.Children.Add(Chip(name, name == clipFilter, () => { clipFilter = name; Refresh(); }));
        var search = new TextBox { PlaceholderText = "Search", Text = clipQuery, Width = 130, FontSize = 11, MinHeight = 26, HorizontalAlignment = HorizontalAlignment.Right };
        var clear = Chip("Clear", false, () => { host!.Clips.Clear(); Refresh(); });
        clear.Foreground = new SolidColorBrush(Draw.Rgb(0xFF6961));
        ToolTipService.SetToolTip(clear, "Clear everything except starred");
        filters.Children.Add(clear);
        var top = new Grid();
        top.Children.Add(filters);
        top.Children.Add(search);
        grid.Children.Add(top);

        var cards = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        void Fill()
        {
            cards.Children.Clear();
            var kind = clipFilter switch { "Recent" => null, "Files" => "file", "Images" => "image", "Colors" => "color", "Links" => "link", var other => other.ToLowerInvariant() };
            var shown = host!.Clips.Clips.Where(c => (kind is null || c.Kind == kind) && c.Text.Contains(clipQuery.Trim(), StringComparison.CurrentCultureIgnoreCase))
                .OrderByDescending(c => c.Starred).Take(60).ToList();
            foreach (var clip in shown) cards.Children.Add(Card(clip));
            if (shown.Count == 0) cards.Children.Add(Words(host.Clips.Clips.Count == 0 ? "Copy something and it will wait here. Passwords from password managers are never kept." : "Nothing here.", 12, false, 0.55));
        }
        search.TextChanged += (_, _) => { clipQuery = search.Text; Fill(); };
        Fill();
        var scroll = Sideways(cards);
        Grid.SetRow(scroll, 1);
        grid.Children.Add(scroll);
        return grid;
    }

    UIElement Card(Clip clip)
    {
        var inside = new Grid { Width = 150 };
        if (clip.Kind == "image" && clip.Path is { } path && File.Exists(path))
            inside.Children.Add(new Image { Source = new BitmapImage(new Uri(path)), Stretch = Stretch.Uniform, Margin = new Thickness(0, 0, 0, 24) });
        else
        {
            var text = Words(clip.Text, 11);
            text.MaxLines = 4;
            text.TextWrapping = TextWrapping.Wrap;
            text.VerticalAlignment = VerticalAlignment.Top;
            if (clip.Kind == "code") text.FontFamily = new FontFamily("Consolas");
            if (clip.Kind == "color" && uint.TryParse(clip.Text.Trim().TrimStart('#').PadRight(6)[..6], System.Globalization.NumberStyles.HexNumber, null, out var rgb))
                inside.Children.Add(new Border { Background = new SolidColorBrush(Draw.Rgb((int)rgb)), CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 20, 0, 26) });
            inside.Children.Add(text);
        }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom };
        buttons.Children.Add(Small(clip.Starred ? "" : "", "Keep", () => { host!.Clips.Star(clip); Refresh(); }));
        buttons.Children.Add(Small("", "Remove", () => { host!.Clips.Remove(clip); Refresh(); }));
        inside.Children.Add(buttons);
        var card = Tile(inside);
        card.Padding = new Thickness(9);
        card.Tapped += async (_, e) => { e.Handled = true; await host!.Watcher.Copy(clip); SetMode(IslandMode.Closed); };
        return card;
    }

    async void Rescan()
    {
        if (scanning) return;
        scanning = true;
        try
        {
            changes = await host!.Changes();
            usage = await host.Usage();
        }
        finally { scanning = false; }
        if (tab == IslandTab.Agents) Refresh();
    }

    UIElement Agents()
    {
        var connected = host!.ClaudeConnected();
        var panel = new StackPanel { Spacing = 10 };
        var top = new Grid();
        var line = Words(connected ? "Claude Code's permission questions appear here." : "Answer Claude Code's permission questions from here.", 12, false, 0.7);
        line.VerticalAlignment = VerticalAlignment.Center;
        top.Children.Add(line);
        var button = Chip(connected ? "Disconnect" : "Connect Claude Code", true, () => { host.ToggleClaude(); Refresh(); });
        button.HorizontalAlignment = HorizontalAlignment.Right;
        top.Children.Add(button);
        panel.Children.Add(Tile(top));
        panel.Children.Add(Tile(Running()));
        if (usage is { Limits.Count: > 0 }) panel.Children.Add(Tile(Limits(usage.Limits)));
        panel.Children.Add(Tile(Chart()));

        var list = new StackPanel { Spacing = 5 };
        var all = changes ?? [];
        var head = new Grid();
        head.Children.Add(Words("Changes", 12, true));
        if (all.Count > 0)
        {
            var total = Words($"{all.Count} files \u00B7 +{all.Sum(c => c.Added)} \u2212{all.Sum(c => c.Removed)}", 10, false, 0.55);
            total.HorizontalAlignment = HorizontalAlignment.Right;
            head.Children.Add(total);
        }
        list.Children.Add(head);
        if (all.Count == 0) list.Children.Add(Words(changes is null ? "Looking\u2026" : "No files changed by Claude Code in the last day.", 11, false, 0.55));
        foreach (var change in all) list.Children.Add(Row(change));
        panel.Children.Add(Tile(list));
        var whole = new Grid { RowSpacing = 8 };
        whole.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        whole.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        whole.Children.Add(new ScrollViewer { Content = panel });
        var footer = JobEntry();
        Grid.SetRow(footer, 1);
        whole.Children.Add(footer);
        return whole;
    }

    StackPanel Running()
    {
        var list = new StackPanel { Spacing = 4 };
        list.Children.Add(Words("Running now", 11, true, 0.6));
        foreach (var job in host!.Jobs.All.Take(4))
        {
            var line = new Grid();
            var words = Words($"{job.Goal}  \u00B7  {job.Status}", 12);
            words.MaxWidth = 500;
            words.HorizontalAlignment = HorizontalAlignment.Left;
            words.VerticalAlignment = VerticalAlignment.Center;
            ToolTipService.SetToolTip(words, job.Done ? job.Result : job.Status);
            line.Children.Add(words);
            if (!job.Done)
            {
                var cancel = Chip("Cancel", false, () => host.Jobs.Cancel(job));
                cancel.HorizontalAlignment = HorizontalAlignment.Right;
                line.Children.Add(cancel);
            }
            list.Children.Add(line);
        }
        var live = usage?.Live ?? [];
        foreach (var s in live.Take(3))
            list.Children.Add(Words($"\u25CF {s.Agent}  {s.Project}  \u00B7  {(DateTimeOffset.UtcNow - s.Touched < TimeSpan.FromSeconds(25) ? "Working" : $"{(int)(DateTimeOffset.UtcNow - s.Touched).TotalMinutes} min ago")}", 12));
        if (live.Count == 0 && host.Jobs.All.Count == 0) list.Children.Add(Words("Nothing running. Start Claude Code or give your agents a job below.", 11, false, 0.55));
        return list;
    }

    static StackPanel Limits(List<AgentLimit> limits)
    {
        var list = new StackPanel { Spacing = 5 };
        foreach (var l in limits)
        {
            var colour = new SolidColorBrush(Draw.Rgb(l.Used >= 90 ? 0xFF5D5D : l.Used >= 60 ? 0xFFD25A : 0x4BE38A));
            var line = new Grid();
            line.Children.Add(Words($"{l.Agent} \u00B7 {l.Window}", 12));
            var right = Words($"{(int)l.Used}%   {(l.Resets is { } r ? AgentUsage.ResetText(r, DateTimeOffset.UtcNow) : "")}", 11, true);
            right.Foreground = colour;
            right.HorizontalAlignment = HorizontalAlignment.Right;
            line.Children.Add(right);
            list.Children.Add(line);
            list.Children.Add(new ProgressBar { Value = l.Used, Foreground = colour });
        }
        return list;
    }

    StackPanel Chart()
    {
        var now = DateTimeOffset.UtcNow;
        var use = usage?.Tokens ?? [];
        var hours = AgentUsage.Buckets(use, now);
        var top = Math.Max(1, hours.Max(h => h.Values.Sum()));
        var models = use.GroupBy(u => u.Model).OrderByDescending(g => g.Sum(u => u.Tokens)).Select(g => g.Key).ToList();
        int[] colours = [0xD97757, 0x52E5FF, 0xB78CFF, 0x4BE38A, 0xFFD25A];
        var panel = new StackPanel { Spacing = 6 };
        static string Short(long n) => n >= 1_000_000 ? $"{n / 1e6:0.0}M" : n >= 1000 ? $"{n / 1000}k" : n.ToString();
        var head = new Grid();
        head.Children.Add(Words("Token usage", 12, true));
        var total = Words($"24h \u00B7 {Short(use.Sum(u => u.Tokens))} tok", 10, false, 0.55);
        total.HorizontalAlignment = HorizontalAlignment.Right;
        head.Children.Add(total);
        panel.Children.Add(head);
        var key = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        for (var i = 0; i < Math.Min(4, models.Count); i++)
        {
            var name = Words("\u25CF " + models[i].Replace("claude-", ""), 10);
            name.Foreground = new SolidColorBrush(Draw.Rgb(colours[i % colours.Length]));
            key.Children.Add(name);
        }
        panel.Children.Add(key);
        var bars = new Grid { Height = 70, ColumnSpacing = 2 };
        for (var hour = 0; hour < 24; hour++)
        {
            bars.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom };
            for (var i = 0; i < models.Count; i++)
                if (hours[hour].TryGetValue(models[i], out var n))
                    stack.Children.Add(new Border { Height = Math.Max(1.5, 70.0 * n / top), Background = new SolidColorBrush(Draw.Rgb(colours[i % colours.Length])) });
            Grid.SetColumn(stack, hour);
            bars.Children.Add(stack);
        }
        panel.Children.Add(bars);
        if (use.Count == 0) panel.Children.Add(Words("No Claude Code or Codex use in the last day.", 11, false, 0.55));
        return panel;
    }

    Grid JobEntry()
    {
        var row = new Grid { ColumnSpacing = 6 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var entry = new TextBox { PlaceholderText = "Give your agents a job\u2026", Text = goal, FontSize = 12, MinHeight = 30 };
        entry.TextChanged += (_, _) => goal = entry.Text;
        entry.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter || goal.Trim().Length == 0) return;
            var send = goal.Trim();
            goal = entry.Text = "";
            host!.RunJob(send);
        };
        row.Children.Add(entry);
        var folder = host!.Folder();
        var choose = Chip(folder.Length == 0 ? "Choose folder\u2026" : Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)), false, host.ChooseFolder);
        ToolTipService.SetToolTip(choose, folder.Length == 0 ? "Where the agents may work" : folder);
        Grid.SetColumn(choose, 1);
        row.Children.Add(choose);
        return row;
    }

    UIElement Row(AgentChange change)
    {
        var shown = openChange == change.Path;
        var row = new StackPanel { Spacing = 4 };
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Background = Parts.White(0) };
        line.Children.Add(Words(shown ? "\u25BE" : "\u25B8", 10, false, 0.7));
        line.Children.Add(Words(change.Path.Split('/', '\\')[^1], 12, true));
        line.Children.Add(Words(change.Project, 10, false, 0.55));
        var plus = Words($"+{change.Added}", 11);
        plus.Foreground = new SolidColorBrush(Draw.Rgb(0x5FE39B));
        var minus = Words($"\u2212{change.Removed}", 11);
        minus.Foreground = new SolidColorBrush(Draw.Rgb(0xFF7B7B));
        line.Children.Add(plus);
        line.Children.Add(minus);
        line.Children.Add(Words(change.At.LocalDateTime.ToString("t"), 10, false, 0.55));
        line.Tapped += (_, e) => { e.Handled = true; openChange = shown ? "" : change.Path; Refresh(); };
        row.Children.Add(line);
        if (!shown) return row;
        var diff = new StackPanel { Spacing = 4 };
        void Code(string text, string mark, int colour)
        {
            if (text.Length == 0) return;
            var block = Words(string.Join('\n', text.Split('\n').Take(30).Select(l => $"{mark} {l.TrimEnd('\r')}")), 11);
            block.FontFamily = new FontFamily("Consolas");
            block.Foreground = new SolidColorBrush(Draw.Rgb(colour));
            block.TextWrapping = TextWrapping.Wrap;
            block.IsTextSelectionEnabled = true;
            diff.Children.Add(block);
        }
        foreach (var hunk in Enumerable.Reverse(change.Hunks))
        {
            Code(hunk.Removed, "\u2212", 0xFF7B7B);
            Code(hunk.Added, "+", 0x5FE39B);
        }
        row.Children.Add(diff);
        // Opened as text, never run: a changed script must not execute from a click here.
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        buttons.Children.Add(Chip("Open in Notepad", false, () => Start("notepad.exe", change.Path)));
        buttons.Children.Add(Chip("Show in Explorer", false, () => Start("explorer.exe", $"/select,\"{change.Path}\"", raw: true)));
        row.Children.Add(buttons);
        return row;
    }

    static void Start(string program, string argument, bool raw = false)
    {
        // A path from a log is only used if it is a real file here.
        var start = new System.Diagnostics.ProcessStartInfo(program) { UseShellExecute = false };
        if (raw) start.Arguments = argument;
        else if (Path.IsPathFullyQualified(argument) && File.Exists(argument)) start.ArgumentList.Add(argument);
        else return;
        try { System.Diagnostics.Process.Start(start); }
        catch (System.ComponentModel.Win32Exception e) { System.Diagnostics.Debug.WriteLine(e); }
    }
}
