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
sealed record IslandHost(Store Store, ClipHistory Clips, ClipWatcher Watcher, Action Ambient, Action Pocket, Action Settings, Func<bool> ClaudeConnected, Action ToggleClaude, Func<Task<List<AgentChange>>> Changes, Func<Task<Usage>> Usage, Jobs Jobs, Func<string> Folder, Action ChooseFolder, Action<string> RunJob, UIElement Web, Func<List<string>> Widgets, Func<List<string>> Quick, Func<string> City, Func<List<Played>> Played, Action SaveWidgets);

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
        block.FontFamily = face;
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

        root.Tapped += (_, _) => { if (!Accept() && mode is IslandMode.Closed or IslandMode.Peek) Open(tab); };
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

    /// The chosen widgets side by side, each on its own pane, wrapping as the Mac does.
    UIElement Home()
    {
        var all = new StackPanel { Spacing = 7 };
        foreach (var row in HomeRows())
        {
            var line = new Grid { ColumnSpacing = 7, Height = 162 };
            foreach (var id in row)
            {
                var inside = id switch { "music" => Music(), "tasks" => TaskTile(), "today" => Today(), "apps" => QuickAccess(), "note" => Mind(), "focus" => Focus(), "clock" => Clock(), var other => Extra(other) };
                if (inside is null) continue;
                // The music keeps its width; the others share what is left in proportion.
                var width = id == "music" && row.Count > 1 ? new GridLength(Widgets.Width(id) + 16) : new GridLength(Widgets.Width(id), GridUnitType.Star);
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
                var tile = Tile(inside);
                tile.Padding = new Thickness(8);
                tile.ContextFlyout = Arrange(id);
                Draggable(tile, id);
                Grid.SetColumn(tile, line.ColumnDefinitions.Count - 1);
                line.Children.Add(tile);
            }
            var fit = Widgets.Fit(row, Widest);
            if (fit >= 1) { all.Children.Add(line); continue; }
            line.Width = Widgets.Total(row) - 24;
            all.Children.Add(new Viewbox { Child = line, Width = line.Width * fit, Height = 162 * fit });
        }
        return all;
    }

    string? dragged;

    /// Drag one widget onto another to move it there.
    void Draggable(Border tile, string id)
    {
        tile.CanDrag = tile.AllowDrop = true;
        tile.DragStarting += (_, e) =>
        {
            dragged = id;
            e.Data.SetText(id);
            e.Data.RequestedOperation = DataPackageOperation.Move;
        };
        tile.DropCompleted += (_, _) => dragged = null;
        tile.DragOver += (_, e) =>
        {
            if (dragged is null) return;
            e.AcceptedOperation = DataPackageOperation.Move;
            e.Handled = true;
        };
        tile.Drop += (_, e) =>
        {
            if (dragged is not { } from || from == id) return;
            e.Handled = true;
            dragged = null;
            var all = host!.Widgets();
            var to = all.IndexOf(id);
            if (to < 0 || !all.Remove(from)) return;
            all.Insert(Math.Min(to, all.Count), from);
            host.SaveWidgets();
            Open(tab);
        };
    }

    /// Right-click a widget to move it or take it away.
    MenuFlyout Arrange(string id)
    {
        var menu = new MenuFlyout();
        void Add(string title, Action<List<string>, int> change)
        {
            var item = new MenuFlyoutItem { Text = title };
            item.Click += (_, _) =>
            {
                var all = host!.Widgets();
                var at = all.IndexOf(id);
                if (at < 0) return;
                change(all, at);
                host.SaveWidgets();
                Open(tab);
            };
            menu.Items.Add(item);
        }
        Add("Move left", (all, at) => { if (at > 0) (all[at - 1], all[at]) = (all[at], all[at - 1]); });
        Add("Move right", (all, at) => { if (at < all.Count - 1) (all[at + 1], all[at]) = (all[at], all[at + 1]); });
        Add("Remove widget", (all, at) => all.RemoveAt(at));
        return menu;
    }

    UIElement Music()
    {
        var cover = Parts.Cover();
        Parts.Fill(cover, media, 118);
        var song = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center, Width = 130 };
        song.Children.Add(Words(media.Any ? media.Title : "Nothing playing", 14, true));
        song.Children.Add(Words(media.Any ? media.Artist : "Play something", 12, false, 0.55));
        var share = media.Duration > 0 ? Math.Clamp(media.Elapsed / media.Duration, 0, 1) : 0;
        var track = new Grid { Height = 4, Margin = new Thickness(0, 6, 0, 0) };
        track.Children.Add(new Border { Background = Parts.White(0.22), CornerRadius = new CornerRadius(2) });
        track.Children.Add(new Border { Background = Parts.White(), CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left, Width = 130 * share });
        song.Children.Add(track);
        var transport = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) };
        transport.Children.Add(Bare(Parts.Previous, "Previous track", 14, async () => await media.Previous()));
        transport.Children.Add(Bare(media.Playing ? Parts.Pause : Parts.Play, "Play or pause", 19, async () => await media.Toggle()));
        transport.Children.Add(Bare(Parts.Next, "Next track", 14, async () => await media.Next()));
        song.Children.Add(transport);
        var music = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, VerticalAlignment = VerticalAlignment.Center };
        music.Children.Add(cover);
        music.Children.Add(song);
        return music;
    }

    /// An icon with no circle behind it.
    static Button Bare(string glyph, string name, double size, Action act)
    {
        var button = Small(glyph, name, act);
        button.Content = new FontIcon { Glyph = glyph, FontSize = size };
        button.Background = Parts.White(0);
        button.Height = 30;
        return button;
    }

    /// The month, what comes next, and yesterday, today and tomorrow.
    UIElement Today()
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var list = new StackPanel { Spacing = 5 };
        var head = new Grid();
        head.Children.Add(Words(DateTime.Now.ToString("MMMM"), 13, true));
        var add = Bare("\uE710", "New reminder", 11, () => Open(IslandTab.Home));
        add.Click += (_, _) => { SetMode(IslandMode.Closed); host!.Pocket(); };
        add.HorizontalAlignment = HorizontalAlignment.Right;
        add.Height = 20;
        head.Children.Add(add);
        list.Children.Add(head);

        var store = host!.Store;
        var agenda = store.Items.Where(i => i.Kind == Kind.Reminder && !i.Done)
            .Select(i => (Title: i.Text, Time: i.Due ?? DateTimeOffset.Now, Colour: 0xF2A33Cu, Id: (Guid?)i.Id))
            .Concat(Piko.Core.Tasks.Open(store.Items).Where(t => t.At is not null).Select(t => (Title: t.Text, Time: t.At!.Value, Colour: 0x5CC8FFu, Id: (Guid?)null)))
            .Concat(Events().Select(e => (Title: e.Title, Time: e.Start, Colour: 0xB48CF2u, Id: (Guid?)null)))
            .OrderBy(e => e.Time).Take(2).ToList();
        if (agenda.Count == 0) list.Children.Add(Words("Nothing coming up.", 11, false, 0.55));
        foreach (var entry in agenda)
        {
            var row = new Grid { ColumnSpacing = 7 };
            foreach (var width in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto }) row.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
            row.Children.Add(new Border { Width = 3, Height = 28, CornerRadius = new CornerRadius(1.5), Background = Hex(entry.Colour) });
            var words = new StackPanel();
            words.Children.Add(Words(entry.Title, 12, true));
            words.Children.Add(Words(entry.Time.LocalDateTime.ToString(entry.Time.LocalDateTime.Date == DateTime.Today ? "t" : "ddd t"), 10, false, 0.55));
            Grid.SetColumn(words, 1);
            row.Children.Add(words);
            if (entry.Id is { } id)
            {
                var done = Bare("\uEA3A", "Mark done", 13, () => { store.Update(id, i => i.Done = true); Refresh(); });
                Grid.SetColumn(done, 2);
                row.Children.Add(done);
            }
            list.Children.Add(row);
        }
        grid.Children.Add(list);

        var days = new Grid { ColumnSpacing = 4 };
        for (var offset = -1; offset <= 1; offset++)
        {
            days.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var day = DateTime.Today.AddDays(offset);
            var cell = new StackPanel();
            foreach (var (text, size, bold, opacity) in new[] { (day.ToString("ddd"), 9.0, false, 0.55), (day.Day.ToString(), 12.0, true, 1.0) })
            {
                var line = Words(text, size, bold, opacity);
                line.HorizontalAlignment = HorizontalAlignment.Center;
                cell.Children.Add(line);
            }
            var box = new Border { Child = cell, Background = Parts.White(offset == 0 ? 0.16 : 0), CornerRadius = new CornerRadius(7), Padding = new Thickness(0, 2, 0, 3) };
            Grid.SetColumn(box, offset + 1);
            days.Children.Add(box);
        }
        Grid.SetRow(days, 1);
        grid.Children.Add(days);
        return grid;
    }

    static Microsoft.UI.Xaml.Media.SolidColorBrush Hex(uint rgb) => new(Windows.UI.Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));

    static readonly uint[][] TileColours = [[0xFFB03A, 0xF2456B], [0x52E5FF, 0x2B6CF6], [0x8F7BFF, 0x4A2FD6], [0x9BE15D, 0x12B886], [0xFF6FA8, 0x8B2FC9]];

    /// Up to five coloured tiles, then Add.
    UIElement QuickAccess()
    {
        var list = new StackPanel { Spacing = 6 };
        list.Children.Add(Words("Quick access", 13, true));
        var grid = new Grid { ColumnSpacing = 8, RowSpacing = 6, HorizontalAlignment = HorizontalAlignment.Left };
        for (var i = 0; i < 3; i++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
        for (var i = 0; i < 2; i++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var quick = host!.Quick().Take(5).ToList();
        for (var i = 0; i <= quick.Count; i++)
        {
            var add = i == quick.Count;
            var what = add ? "" : quick[i];
            var name = add ? "Add" : Path.GetFileNameWithoutExtension(what.TrimEnd('/', '\\'));
            var colours = TileColours[name.Sum(c => c) % TileColours.Length];
            Microsoft.UI.Xaml.Media.Brush fill = add ? Parts.White(0.12) : new Microsoft.UI.Xaml.Media.LinearGradientBrush
            {
                StartPoint = new(0.5, 0), EndPoint = new(0.5, 1),
                GradientStops =
                {
                    new Microsoft.UI.Xaml.Media.GradientStop { Color = Hex(colours[0]).Color, Offset = 0 },
                    new Microsoft.UI.Xaml.Media.GradientStop { Color = Hex(colours[1]).Color, Offset = 1 },
                },
            };
            var face = new Button
            {
                Content = add ? "+" : name.Length > 2 ? name[..2] : name, Width = 40, Height = 36, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0),
                FontSize = 15, FontWeight = Microsoft.UI.Text.FontWeights.Bold, Background = fill, BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(10),
            };
            face.Resources["ButtonBackgroundPointerOver"] = fill;
            face.Click += (_, _) =>
            {
                if (!add) { Launch(what); return; }
                SetMode(IslandMode.Closed);
                host.Settings();
            };
            ToolTipService.SetToolTip(face, add ? "Add an address or program in Settings, or drop one here" : what);
            if (!add)
            {
                var menu = new MenuFlyout();
                var at = i;
                void Entry(string text, Action change)
                {
                    var entry = new MenuFlyoutItem { Text = text };
                    entry.Click += (_, _) => { change(); QuickChanged(); Refresh(); };
                    menu.Items.Add(entry);
                }
                var all = host.Quick();
                if (at > 0) Entry("Move earlier", () => (all[at - 1], all[at]) = (all[at], all[at - 1]));
                if (at + 1 < all.Count) Entry("Move later", () => (all[at + 1], all[at]) = (all[at], all[at + 1]));
                Entry("Remove", () => all.RemoveAt(at));
                face.ContextFlyout = menu;
            }
            else
            {
                face.AllowDrop = true;
                face.DragOver += (_, e) => { e.Handled = true; e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Link; };
                face.Drop += async (_, e) =>
                {
                    e.Handled = true;
                    if (!e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems)) return;
                    foreach (var dropped in await e.DataView.GetStorageItemsAsync()) host.Quick().Insert(0, dropped.Path);
                    QuickChanged();
                    Refresh();
                };
            }
            var cell = new StackPanel { Spacing = 2 };
            cell.Children.Add(face);
            var label = Words(name, 9, false, add ? 0.55 : 1);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            cell.Children.Add(label);
            Grid.SetColumn(cell, i % 3);
            Grid.SetRow(cell, i / 3);
            grid.Children.Add(cell);
        }
        list.Children.Add(grid);
        return list;
    }

    UIElement Mind()
    {
        var list = new StackPanel { Spacing = 6 };
        list.Children.Add(Words("What’s on your mind?", 12, false, 0.55));
        var entry = new TextBox
        {
            PlaceholderText = "Type and press Return", TextWrapping = TextWrapping.Wrap, FontSize = 13, Height = 52,
            Background = Parts.White(0.08), BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(9),
        };
        entry.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter || entry.Text.Trim().Length == 0) return;
            var c = CaptureParser.Parse(entry.Text.Trim());
            host!.Store.Add(c.Kind == CaptureKind.Reminder ? new Item(Kind.Reminder, c.Text, c.At) : new Item(Kind.Note, entry.Text.Trim()));
            Refresh();
        };
        list.Children.Add(entry);
        if (host!.Store.Items.FirstOrDefault(i => !i.IsBlank) is { } last)
        {
            list.Children.Add(Words(last.Title, 12));
            list.Children.Add(Words(Ago(DateTimeOffset.Now - last.Created), 10, false, 0.55));
        }
        return list;
    }

    static string Ago(TimeSpan t) => t.TotalMinutes < 1 ? $"{Math.Max(0, (int)t.TotalSeconds)} sec" : t.TotalHours < 1 ? $"{(int)t.TotalMinutes} min"
        : t.TotalDays < 1 ? $"{(int)t.TotalHours} hr" : $"{(int)t.TotalDays} days";

    int focusMinutes = 25;

    UIElement Focus()
    {
        var panel = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var tag = new Border
        {
            Child = new TextBlock { Text = "Focus", FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Hex(0x8C96FF) },
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(60, 0x6A, 0x74, 0xE0)),
            CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 3, 14, 4), HorizontalAlignment = HorizontalAlignment.Center,
        };
        panel.Children.Add(tag);
        var running = focusEnds != default;
        var left = running ? focusEnds - DateTime.UtcNow : TimeSpan.FromMinutes(focusMinutes);
        var time = Words($"{(int)Math.Max(0, left.TotalMinutes):00}:{Math.Max(0, left.Seconds):00}", 26, true);
        time.FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas");
        time.HorizontalAlignment = HorizontalAlignment.Center;
        panel.Children.Add(time);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
        row.Children.Add(Bare("\uE72C", "Reset", 13, () => { focusEnds = default; focusMinutes = 25; Refresh(); }));
        var go = Small(running ? Parts.Pause : Parts.Play, running ? "Stop" : "Start", () =>
        {
            focusEnds = running ? default : DateTime.UtcNow.AddMinutes(focusMinutes);
            Refresh();
        });
        go.Width = go.Height = 36;
        go.CornerRadius = new CornerRadius(18);
        go.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(255, 0x27, 0x2B, 0x4A));
        row.Children.Add(go);
        row.Children.Add(Bare("\uE710", "Five more minutes", 13, () =>
        {
            if (running) focusEnds = focusEnds.AddMinutes(5);
            else focusMinutes = Math.Min(120, focusMinutes + 5);
            Refresh();
        }));
        panel.Children.Add(row);
        return panel;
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
            card.ContextFlyout = ShelfActions.Menu(item.Path!, made =>
            {
                if (made.Length == 0) { Notice("That didn't work on this file"); return; }
                host.Store.Add(new Item(Kind.File, Path.GetFileName(made)) { Path = made });
                Refresh();
            });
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
