using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Piko.Core;

namespace Piko.App;

/// Acrylic that stays frosted when the window is not in use. The stock one turns solid.
sealed class StillGlass : Microsoft.UI.Xaml.Media.SystemBackdrop
{
    DesktopAcrylicController? glass;

    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop target, XamlRoot root)
    {
        base.OnTargetConnected(target, root);
        glass = new DesktopAcrylicController { TintColor = Draw.Rgb(0x101014), TintOpacity = 0.3f, LuminosityOpacity = 0.4f, FallbackColor = Draw.Rgb(0x1C1C22) };
        glass.AddSystemBackdropTarget(target);
        glass.SetSystemBackdropConfiguration(new SystemBackdropConfiguration { IsInputActive = true, Theme = SystemBackdropTheme.Dark });
    }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop target)
    {
        base.OnTargetDisconnected(target);
        glass?.RemoveSystemBackdropTarget(target);
        glass?.Dispose();
        glass = null;
    }
}

/// A frosted card that lives on the desktop, under your windows. Drag it by its glass.
abstract class DeskCard : Window
{
    [DllImport("user32.dll")] static extern bool SetWindowPos(nint w, nint after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll")] static extern nint SendMessageW(nint w, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(nint w);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(nint w, int attribute, ref uint value, int size);

    protected readonly StackPanel Body = new() { Padding = new Thickness(16), Spacing = 8, Background = Parts.White(0), RequestedTheme = ElementTheme.Dark };
    readonly nint handle;
    readonly string file, key;

    protected DeskCard(string folder, string key, int width, int height, int x, int y)
    {
        this.key = key;
        file = Path.Combine(folder, "windows-desk.json");
        Title = "Piko " + key;
        handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var presenter = OverlappedPresenter.CreateForContextMenu();
        AppWindow.SetPresenter(presenter);
        AppWindow.IsShownInSwitchers = false;
        SystemBackdrop = new StillGlass();
        uint round = 2;
        DwmSetWindowAttribute(handle, 33, ref round, 4);
        Content = Body;
        var scale = GetDpiForWindow(handle) / 96.0;
        var at = Places().TryGetValue(key, out var saved) && saved.Length == 2 ? saved : [(int)(x * scale), (int)(y * scale)];
        AppWindow.MoveAndResize(new(at[0], at[1], (int)(width * scale), (int)(height * scale)));
        Body.PointerPressed += (_, e) =>
        {
            if (!ReferenceEquals(e.OriginalSource, Body)) return;
            ReleaseCapture();
            SendMessageW(handle, 0xA1, 2, 0); // returns when the drag ends
            Remember();
        };
        Activated += (_, _) => Sink();
    }

    Dictionary<string, int[]> Places()
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<Dictionary<string, int[]>>(File.ReadAllText(file)) ?? [] : []; }
        catch (Exception e) when (e is IOException or JsonException) { return []; }
    }

    void Remember()
    {
        var all = Places();
        all[key] = [AppWindow.Position.X, AppWindow.Position.Y];
        try { File.WriteAllText(file, JsonSerializer.Serialize(all)); }
        catch (IOException) { }
        Sink();
    }

    /// Back under every other window.
    void Sink() => SetWindowPos(handle, 1, 0, 0, 0, 0, 0x0013);

    public void Put()
    {
        AppWindow.Show(false);
        Activate();
        Sink();
    }

    public abstract void Tick();
}

sealed class TodoCard : DeskCard
{
    readonly Store store;
    int shown;

    public TodoCard(Store store, string folder) : base(folder, "to do", 270, 340, 40, 60)
    {
        this.store = store;
        Tick();
    }

    public override void Tick()
    {
        var reminders = store.Items.Where(i => i.Kind == Kind.Reminder).OrderBy(i => i.Due ?? DateTimeOffset.MaxValue).ToList();
        var tasks = store.Items.Where(i => i.Kind == Kind.Note).SelectMany(Tasks.Find).ToList();
        var rows = reminders.Select(r => (Text: r.Text, r.Done, Flip: (Action)(() => store.Update(r.Id, i => i.Done = !i.Done))))
            .Concat(tasks.Select(t => (t.Text, t.Done, Flip: (Action)(() => store.Update(t.NoteId, i =>
            {
                if (Markup.Toggle(i.Text, t.Location) is { } change) i.Text = change.Apply(i.Text);
            })))))
            .ToList();
        var now = rows.Aggregate(rows.Count, (h, r) => HashCode.Combine(h, r.Text, r.Done));
        if (now == shown && Body.Children.Count > 0) return;
        shown = now;
        Body.Children.Clear();
        var open = rows.Where(r => !r.Done).ToList();
        Body.Children.Add(Parts.Label(14, true));
        ((TextBlock)Body.Children[0]).Text = $"To do  {open.Count}";
        foreach (var row in open.Take(6).Concat(rows.Where(r => r.Done).Take(3)))
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            line.Children.Add(new FontIcon { Glyph = row.Done ? "" : "", FontSize = 14, Foreground = Parts.White(row.Done ? 0.45 : 0.9) });
            var words = Parts.Label(13, opacity: row.Done ? 0.45 : 1);
            words.Text = row.Text;
            words.MaxWidth = 200;
            if (row.Done) words.TextDecorations = Windows.UI.Text.TextDecorations.Strikethrough;
            line.Children.Add(words);
            var button = new Button { Content = line, Padding = new Thickness(0, 2, 0, 2), Background = Parts.White(0), BorderThickness = new Thickness(0) };
            var flip = row.Flip;
            button.Click += (_, _) => { flip(); Tick(); };
            Body.Children.Add(button);
        }
        var add = new TextBox { PlaceholderText = "Add…", FontSize = 12 };
        add.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter || string.IsNullOrWhiteSpace(add.Text)) return;
            var parsed = CaptureParser.Parse("remind me " + add.Text.Trim());
            store.Add(new Item(Kind.Reminder, parsed.Text.Length > 0 ? parsed.Text : add.Text.Trim(), parsed.At));
            Tick();
        };
        Body.Children.Add(add);
    }
}

sealed class MusicCard : DeskCard
{
    readonly NowPlaying media;
    readonly Border cover = Parts.Cover();
    readonly TextBlock title = Parts.Label(15, true), artist = Parts.Label(12, opacity: 0.6);
    readonly Scrubber scrubber;
    readonly Button toggle;

    public MusicCard(NowPlaying media, string folder) : base(folder, "music", 252, 392, 330, 60)
    {
        this.media = media;
        scrubber = new Scrubber(media);
        toggle = Parts.Round(Parts.Play, "Play or pause", 18, media.Toggle);
        var transport = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, HorizontalAlignment = HorizontalAlignment.Center };
        transport.Children.Add(Parts.Round(Parts.Previous, "Previous track", 14, media.Previous));
        transport.Children.Add(toggle);
        transport.Children.Add(Parts.Round(Parts.Next, "Next track", 14, media.Next));
        foreach (var part in new UIElement[] { cover, title, artist, scrubber, transport }) Body.Children.Add(part);
        Tick();
    }

    object? art;

    public override void Tick()
    {
        if (art != (object?)media.Cover || cover.Width != 220)
        {
            art = media.Cover;
            Parts.Fill(cover, media, 220);
        }
        title.Text = media.Any ? media.Title : "Nothing playing";
        artist.Text = media.Any ? media.Artist : "";
        scrubber.Set(media.Elapsed, media.Duration);
        ((FontIcon)toggle.Content).Glyph = media.Playing ? Parts.Pause : Parts.Play;
    }
}

sealed class ClockCard : DeskCard
{
    readonly TextBlock time = Parts.Label(46, true), date = Parts.Label(14, opacity: 0.7);

    public ClockCard(string folder) : base(folder, "clock", 220, 124, 610, 60)
    {
        time.HorizontalAlignment = date.HorizontalAlignment = HorizontalAlignment.Center;
        Body.Spacing = 0;
        Body.Children.Add(time);
        Body.Children.Add(date);
        Tick();
    }

    public override void Tick()
    {
        time.Text = DateTime.Now.ToString("t");
        date.Text = DateTime.Now.ToString("dddd, d MMMM");
    }
}
