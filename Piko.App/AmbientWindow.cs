using Microsoft.Graphics.Canvas.Text;
using System.Numerics;
using System.Text.Json;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Composition;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Piko.Core;
using Windows.System;

namespace Piko.App;

enum Behind { Wallpaper, Picture, Cover, Live }

/// What ambient mode remembers, with the Mac's defaults.
sealed class AmbientSettings
{
    public LyricStyle Style { get; set; } = LyricStyle.Classic;
    public bool EdgeLight { get; set; } = true;
    public LightColour Light { get; set; } = LightColour.Song;
    public double LightWidth { get; set; } = 6;
    public double LightSpeed { get; set; } = 1;
    /// Seconds the lyrics run ahead (+) or behind (-).
    public double LyricOffset { get; set; }
    public Behind Backdrop { get; set; } = Behind.Wallpaper;
    public string PicturePath { get; set; } = "";
    public bool DesktopLyrics { get; set; }
    public double PictureBlur { get; set; }
    public bool KeepAwake { get; set; }
    public bool AllScreens { get; set; }
    public bool SingAlong { get; set; }
    string file = "";

    public static AmbientSettings Load(string folder)
    {
        var path = Path.Combine(folder, "windows-ambient.json");
        AmbientSettings? read = null;
        try { if (File.Exists(path)) read = JsonSerializer.Deserialize<AmbientSettings>(File.ReadAllText(path)); }
        catch (Exception e) when (e is IOException or JsonException) { }
        read ??= new();
        read.file = path;
        return read;
    }

    public void Save() => File.WriteAllText(file, JsonSerializer.Serialize(this));
}

/// Ambient mode: the ten lyric styles, the controls around them and the edge light.
sealed class AmbientWindow : Window
{
    readonly NowPlaying media;
    readonly AmbientSettings settings;
    readonly Grid root = new() { Background = Parts.Black(), RequestedTheme = ElementTheme.Dark, IsTabStop = true };
    readonly CanvasControl canvas = new();
    readonly Art art = new();
    readonly Ears ears = new();
    readonly Border cover = Parts.Cover(), smallCover = Parts.Cover(), miniCover = Parts.Cover();
    readonly Border track = new() { Height = 5, CornerRadius = new CornerRadius(2.5), Background = Parts.White(0.22) };
    readonly Border done = new() { Height = 5, CornerRadius = new CornerRadius(2.5), Background = Parts.White(), HorizontalAlignment = HorizontalAlignment.Left };
    readonly TextBlock title = Parts.Label(19, true), artist = Parts.Label(15, opacity: 0.65), note = Parts.Label(17, opacity: 0.5),
        miniTitle = Parts.Label(14, true), miniArtist = Parts.Label(12, opacity: 0.6);
    readonly Canvas verses = new();
    /// Given by the app: lyric lines to the person's language, or null if it couldn't.
    public Func<IReadOnlyList<string>, Task<List<string>?>>? Translator { get; set; }
    List<string>? translated;
    readonly Canvas stage = new();
    readonly StackPanel left = new() { Spacing = 12 };
    readonly StackPanel classicControls = new() { Orientation = Orientation.Horizontal, Spacing = 14, Margin = new Thickness(12, 0, 0, 0) };
    readonly Border miniCard = new() { Background = Parts.Black(0.6), CornerRadius = new CornerRadius(18), Padding = new Thickness(12) };
    readonly Border picker = new() { Background = Parts.Black(0.65), CornerRadius = new CornerRadius(18), Padding = new Thickness(4) };
    readonly StackPanel styles = new() { Orientation = Orientation.Horizontal, Spacing = 4 };
    readonly Dictionary<int, TextBlock> shown = [];
    readonly List<Button> toggles = [];
    EdgeLight? light;
    int now = -1;
    Song? song;
    string artFor = "?";
    double lyricTime;

    public AmbientWindow(NowPlaying media, AmbientSettings settings)
    {
        this.media = media;
        this.settings = settings;
        Title = "Piko ambient";
        if (settings.Backdrop == Behind.Picture) art.Picture = settings.PicturePath;
        art.Blur = (float)settings.PictureBlur;
        // See-through: the live desktop, frosted.
        if (settings.Backdrop == Behind.Live)
        {
            SystemBackdrop = new Microsoft.UI.Xaml.Media.DesktopAcrylicBackdrop();
            root.Background = Parts.Black(0);
        }
        root.Children.Add(canvas);
        canvas.Draw += Paint;

        var bar = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        bar.Children.Add(track);
        bar.Children.Add(done);
        title.HorizontalAlignment = artist.HorizontalAlignment = HorizontalAlignment.Center;
        left.Children.Add(cover);
        left.Children.Add(bar);
        left.Children.Add(title);
        left.Children.Add(artist);
        stage.Children.Add(left);
        stage.Children.Add(verses);
        root.Children.Add(stage);
        note.HorizontalAlignment = HorizontalAlignment.Center;
        note.VerticalAlignment = VerticalAlignment.Bottom;
        note.Margin = new Thickness(0, 0, 0, 120);
        root.Children.Add(note);

        var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(52) };
        top.Children.Add(Parts.Round("\uE74A", "Lyrics earlier", 12, () => Shift(0.25)));
        top.Children.Add(Parts.Round("\uE74B", "Lyrics later", 12, () => Shift(-0.25)));
        var translate = new Button { Content = "Translate", Background = Parts.White(0.12), BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(14) };
        ToolTipService.SetToolTip(translate, "Sends these lyrics to Wisp's model");
        translate.Click += async (_, _) =>
        {
            if (Translator is null || song is null || song.Lines.Count == 0) return;
            var asked = song;
            translate.Content = "Translating…";
            var made = await Translator(asked.Lines.Select(l => l.Text).ToList());
            translate.Content = made is null ? "Couldn't translate" : "Translate";
            if (made is null || song != asked) return;
            translated = made;
            Clear();
        };
        top.Children.Add(translate);
        top.Children.Add(LightMenu());
        top.Children.Add(Parts.Round(Parts.Close, "Close ambient mode", 13, () => { Close(); return Task.CompletedTask; }));
        root.Children.Add(top);

        classicControls.Children.Add(smallCover);
        classicControls.Children.Add(Transport(17));
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, MaxWidth = 190 };
        words.Children.Add(miniTitle);
        words.Children.Add(miniArtist);
        var mini = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        mini.Children.Add(miniCover);
        mini.Children.Add(words);
        mini.Children.Add(Transport(13));
        miniCard.Child = mini;
        classicControls.HorizontalAlignment = miniCard.HorizontalAlignment = HorizontalAlignment.Left;
        classicControls.VerticalAlignment = miniCard.VerticalAlignment = picker.VerticalAlignment = VerticalAlignment.Bottom;
        picker.HorizontalAlignment = HorizontalAlignment.Right;
        foreach (var style in Enum.GetValues<LyricStyle>())
        {
            var button = new Button
            {
                Content = Piko.Core.Motion.Title(style), Tag = style, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                Padding = new Thickness(10, 6, 10, 6), MinWidth = 0, MinHeight = 0, CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(0),
            };
            button.Click += (_, _) => Choose(style);
            styles.Children.Add(button);
        }
        picker.Child = styles;
        var bottom = new Grid { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(52) };
        // Ten names and the player card do not fit side by side on a narrow screen: the card goes above.
        root.SizeChanged += (_, e) =>
        {
            var lift = e.NewSize.Width < 1500 ? 52 : 0;
            classicControls.Margin = new Thickness(12, 0, 0, lift);
            miniCard.Margin = new Thickness(0, 0, 0, lift);
        };
        bottom.Children.Add(classicControls);
        bottom.Children.Add(miniCard);
        bottom.Children.Add(picker);
        root.Children.Add(bottom);
        Content = root;

        root.KeyDown += (_, e) => { if (e.Key == VirtualKey.Escape) Close(); };
        root.Loaded += (_, _) => root.Focus(FocusState.Programmatic);
        root.SizeChanged += (_, _) => { Clear(); Frame(); };
        AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);

        media.Changed += Frame;
        var timer = DispatcherQueue.CreateTimer();
        timer.Tick += (_, _) => { Frame(); timer.Interval = TimeSpan.FromSeconds(1.0 / Fps); };
        timer.Interval = TimeSpan.FromSeconds(1.0 / 15);
        timer.Start();
        Closed += (_, _) =>
        {
            timer.Stop();
            media.Changed -= Frame;
            light?.Dispose();
            light = null;
            canvas.RemoveFromVisualTree();
        };
        Choose(settings.Style, save: false);
        SetLight();
    }

    /// The Mac's frame rates; its Wall rows move outside its own frames, so they need more here.
    double Fps => settings.Style switch
    {
        LyricStyle.Cinema or LyricStyle.Bloom or LyricStyle.Tide or LyricStyle.Stars or LyricStyle.Wall => 24,
        _ => 15,
    };

    Task Shift(double by)
    {
        settings.LyricOffset = Math.Clamp(settings.LyricOffset + by, -5, 5);
        settings.Save();
        Clear();
        Frame();
        return Task.CompletedTask;
    }

    StackPanel Transport(double size)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = size / 2, VerticalAlignment = VerticalAlignment.Center };
        var toggle = Parts.Round(Parts.Play, "Play or pause", size * 1.3, media.Toggle);
        toggles.Add(toggle);
        panel.Children.Add(Parts.Round(Parts.Previous, "Previous track", size, media.Previous));
        panel.Children.Add(toggle);
        panel.Children.Add(Parts.Round(Parts.Next, "Next track", size, media.Next));
        return panel;
    }

    Button LightMenu()
    {
        var menu = new MenuFlyout();
        var on = new ToggleMenuFlyoutItem { Text = "Screen edge light", IsChecked = settings.EdgeLight };
        on.Click += (_, _) => { settings.EdgeLight = on.IsChecked; settings.Save(); SetLight(); };
        menu.Items.Add(on);
        menu.Items.Add(new MenuFlyoutSeparator());
        foreach (var colour in Enum.GetValues<LightColour>())
        {
            var item = new RadioMenuFlyoutItem { Text = colour == LightColour.Song ? "Match the song" : colour.ToString(), IsChecked = settings.Light == colour, GroupName = "light" };
            item.Click += (_, _) => { settings.Light = colour; settings.Save(); };
            menu.Items.Add(item);
        }
        return new Button { Content = "Edge light", Flyout = menu, Background = Parts.White(0.12), BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(14) };
    }

    void SetLight()
    {
        light?.Dispose();
        light = !settings.EdgeLight ? null : new EdgeLight(DispatcherQueue, () =>
        {
            Windows.UI.Color[] colours = EdgeColours.Preset(settings.Light) is { } preset
                ? preset.Select(c => Draw.Rgb(c)).ToArray()
                : [art.Glow.A == 0 ? Draw.Rgb(0x5B6CF0) : art.Glow, art.Second];
            Beat? beat = media.Playing ? ears.Beat(media.Lyrics.Song.Pulse(media.Elapsed)) : null;
            return (colours, settings.LightWidth, settings.LightSpeed, media.Playing, beat);
        });
    }

    public void Choose(LyricStyle style, bool save = true)
    {
        settings.Style = style;
        if (save) settings.Save();
        foreach (Button b in styles.Children)
        {
            var chosen = (LyricStyle)b.Tag == style;
            b.Background = chosen ? Parts.White() : Parts.White(0);
            b.Foreground = chosen ? Parts.Black() : Parts.White();
            // The pointer-over look would otherwise hide the chosen name.
            b.Resources["ButtonBackgroundPointerOver"] = b.Background;
            b.Resources["ButtonForegroundPointerOver"] = b.Foreground;
        }
        Clear();
        Frame();
    }

    /// A style is on the screen: there is music with synced words, or the Cover page.
    bool Staged => media.Any && (media.Lyrics.State == LyricsState.Synced || settings.Style == LyricStyle.Sleeve);

    void Paint(CanvasControl sender, CanvasDrawEventArgs args)
    {
        var s = args.DrawingSession;
        double w = sender.ActualWidth, h = sender.ActualHeight;
        var style = Staged ? settings.Style : LyricStyle.Classic;
        // The Mac's default backdrop lets the desktop show through under a shade: here, the wallpaper picture.
        double? shade = style switch
        {
            LyricStyle.Classic => 0.42, LyricStyle.Stars => 0.34, LyricStyle.Cards => 0.55, LyricStyle.Notebook => 0.22, LyricStyle.Tide => 0.5, _ => null,
        };
        if (shade is { } dim && settings.Backdrop == Behind.Live) s.FillRectangle(0, 0, (float)w, (float)h, Draw.Black(dim * 0.7));
        else if (shade is { } dim2)
        {
            // Album art is shown as it is, only shaded enough to read over.
            var album = settings.Backdrop == Behind.Cover ? art.Cover : null;
            if ((album ?? art.Wallpaper) is { } picture) Draw.Fill(s, picture, new(0, 0, w, h));
            // As on the Mac: the picture takes a little of the cover's colour, then the full shade.
            if (album is null) s.FillRectangle(0, 0, (float)w, (float)h, Draw.Fade(art.Card, 0.45));
            s.FillRectangle(0, 0, (float)w, (float)h, Draw.Black(album is null ? dim2 : Math.Min(dim2, 0.32)));
        }
        var m = new Moment(art, media.Lyrics.Song, lyricTime, ears.Beat(media.Lyrics.Song.Pulse(lyricTime)), w, h, media.Title, media.Artist, media.Duration, media.Playing);
        switch (style)
        {
            case LyricStyle.Stars: Styles.Stars(s, m); break;
            case LyricStyle.Bloom: Styles.Bloom(s, m); break;
            case LyricStyle.Notebook: Styles.Notebook(s, m); break;
            case LyricStyle.Tide: Styles.Tide(s, m); break;
            case LyricStyle.Cards: Styles.Cards(s, m); break;
            case LyricStyle.Wall: Styles.Wall(s, m); break;
            case LyricStyle.Cinema: Styles.Cinema(s, m); break;
            case LyricStyle.Widgets: Styles.Widgets(s, m); break;
            case LyricStyle.Sleeve: Styles.Sleeve(s, m); break;
        }
        // Classic puts the translation under each line; the other styles show it along the bottom.
        if (style != LyricStyle.Classic && translated is { } made && media.Lyrics.Song == song && media.Lyrics.Song.Line(lyricTime) is { } line && line < made.Count)
        {
            using var font = Draw.Font(22, 600);
            font.HorizontalAlignment = CanvasHorizontalAlignment.Center;
            font.WordWrapping = CanvasWordWrapping.WholeWord;
            var box = new Windows.Foundation.Rect(w * 0.1, h - 190, w * 0.8, 70);
            s.DrawText(made[line], new Windows.Foundation.Rect(box.X + 2, box.Y + 2, box.Width, box.Height), Draw.Black(0.7), font);
            s.DrawText(made[line], box, Draw.White(0.9), font);
        }
    }

    void Clear()
    {
        verses.Children.Clear();
        shown.Clear();
        now = -1;
    }

    async void LoadArt()
    {
        var wanted = $"{media.Title}\n{media.Artist}\n{media.CoverBytes?.Length}";
        if (wanted == artFor || !canvas.ReadyToDraw) return;
        artFor = wanted;
        try { await art.Load(canvas, media); }
        catch (Exception e) { System.Diagnostics.Debug.WriteLine(e); } // a cover Windows cannot decode
        canvas.Invalidate();
    }

    void Frame()
    {
        double width = root.ActualWidth, height = root.ActualHeight;
        if (width <= 0) return;
        lyricTime = media.Elapsed + settings.LyricOffset;
        LoadArt();
        canvas.Invalidate();

        var staged = Staged;
        var classic = !staged || settings.Style == LyricStyle.Classic;
        stage.Visibility = classic ? Visibility.Visible : Visibility.Collapsed;
        classicControls.Visibility = staged && settings.Style == LyricStyle.Classic ? Visibility.Visible : Visibility.Collapsed;
        miniCard.Visibility = staged && settings.Style is not (LyricStyle.Classic or LyricStyle.Sleeve) ? Visibility.Visible : Visibility.Collapsed;
        picker.Visibility = media.Any ? Visibility.Visible : Visibility.Collapsed;
        Parts.Fill(smallCover, media, 46);
        Parts.Fill(miniCover, media, 52);
        miniTitle.Text = media.Title;
        miniArtist.Text = media.Artist;
        foreach (var toggle in toggles) ((FontIcon)toggle.Content).Glyph = media.Playing ? Parts.Pause : Parts.Play;
        note.Text = media.Any && classic && media.Lyrics.State == LyricsState.Missing ? "No synced lyrics for this song" : "";
        if (!classic) return;

        var side = Math.Min(width * 0.3, height * 0.5);
        var synced = media.Lyrics.State == LyricsState.Synced;
        var column = width * 0.44;
        var gap = width * 0.07;
        var x = synced ? (width - side - gap - column) / 2 : (width - side) / 2;

        Parts.Fill(cover, media, side);
        left.Width = side;
        Canvas.SetLeft(left, x);
        Canvas.SetTop(left, (height - side - 80) / 2);
        done.Width = media.Duration > 0 ? side * Math.Min(1, media.Elapsed / media.Duration) : 0;
        title.Text = media.Any ? media.Title : DateTime.Now.ToString("t");
        artist.Text = media.Any ? media.Artist : DateTime.Now.ToString("dddd d MMMM");

        if (song != media.Lyrics.Song)
        {
            song = media.Lyrics.Song;
            translated = null;
            Clear();
        }
        Canvas.SetLeft(verses, x + side + gap);
        Canvas.SetTop(verses, (height - height * 0.62) / 2 + height * 0.06);
        if (!synced || song.Lines.Count == 0) return;
        var current = song.Line(lyricTime) ?? 0;
        if (current == now) return;
        now = current;
        Verses(column, height, Math.Min(width / 34, 44));
    }

    /// One before and up to three after the sung verse, each gliding to its place on a spring (.6, .86).
    void Verses(double column, double height, double size)
    {
        int first = Math.Max(0, now - 1), last = Math.Min(song!.Lines.Count, now + 4);
        foreach (var gone in shown.Keys.Where(i => i < first || i >= last).ToList())
        {
            verses.Children.Remove(shown[gone]);
            shown.Remove(gone);
        }
        var y = 0.0;
        for (var i = first; i < last; i++)
        {
            var fresh = !shown.TryGetValue(i, out var block);
            if (fresh)
            {
                block = Parts.Label(size, true);
                block.MaxLines = 0;
                block.TextWrapping = TextWrapping.WrapWholeWords;
                block.Width = column;
                block.Text = translated is null ? song.Lines[i].Text : $"{song.Lines[i].Text}\n{translated[i]}";
                ElementCompositionPreview.SetIsTranslationEnabled(block, true);
                verses.Children.Add(block);
                shown[i] = block;
            }
            block!.Measure(new Windows.Foundation.Size(column, double.PositiveInfinity));
            var visual = ElementCompositionPreview.GetElementVisual(block);
            var compositor = visual.Compositor;
            var spring = compositor.CreateSpringVector3Animation();
            spring.DampingRatio = 0.86f;
            spring.Period = TimeSpan.FromSeconds(0.6);
            spring.FinalValue = new Vector3(0, (float)y, 0);
            // A new verse comes in from the bottom of the column.
            if (fresh) visual.Properties.InsertVector3("Translation", new Vector3(0, (float)(height * 0.62), 0));
            visual.StartAnimation("Translation", spring);
            var fade = compositor.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(1, (float)Song.Opacity(i, now));
            fade.Duration = TimeSpan.FromSeconds(0.45);
            if (fresh) visual.Opacity = 0;
            visual.StartAnimation("Opacity", fade);
            y += block.DesiredSize.Height + 26;
        }
    }
}
