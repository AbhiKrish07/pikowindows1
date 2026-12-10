using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.UI.Composition;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Piko.Core;
using Windows.System;

namespace Piko.App;

/// Ambient mode in the Classic style: the cover on the left, big verses gliding up on the right.
sealed class AmbientWindow : Window
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool SystemParametersInfoW(uint action, uint size, StringBuilder text, uint flags);

    readonly NowPlaying media;
    readonly Grid root = new() { Background = Parts.Black(), RequestedTheme = ElementTheme.Dark, IsTabStop = true };
    readonly Border cover = Parts.Cover();
    readonly Border track = new() { Height = 5, CornerRadius = new CornerRadius(2.5), Background = Parts.White(0.22) };
    readonly Border done = new() { Height = 5, CornerRadius = new CornerRadius(2.5), Background = Parts.White(), HorizontalAlignment = HorizontalAlignment.Left };
    readonly TextBlock title = Parts.Label(19, true), artist = Parts.Label(15, opacity: 0.65), note = Parts.Label(17, opacity: 0.5);
    readonly Canvas verses = new();
    readonly Canvas stage = new();
    readonly StackPanel left = new() { Spacing = 12 };
    readonly Dictionary<int, TextBlock> shown = [];
    readonly Button toggle;
    int now = -1;
    Song? song;

    public AmbientWindow(NowPlaying media)
    {
        this.media = media;
        Title = "Piko ambient";

        // The Mac's default backdrop lets the desktop show through under a light shade: here, the wallpaper picture.
        var path = new StringBuilder(520);
        if (SystemParametersInfoW(0x0073, (uint)path.Capacity, path, 0) && File.Exists(path.ToString()))
            root.Children.Add(new Image { Source = new BitmapImage(new Uri(path.ToString())), Stretch = Stretch.UniformToFill });
        root.Children.Add(new Border { Background = Parts.Black(0.21) });

        var bar = new Grid();
        bar.Children.Add(track);
        bar.Children.Add(done);
        bar.Margin = new Thickness(0, 8, 0, 0);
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

        var close = Parts.Round(Parts.Close, "Close ambient mode", 13, () => { Close(); return Task.CompletedTask; });
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.VerticalAlignment = VerticalAlignment.Top;
        close.Margin = new Thickness(52);
        root.Children.Add(close);

        toggle = Parts.Round(Parts.Play, "Play or pause", 17 * 1.3, media.Toggle);
        var transport = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 17, Margin = new Thickness(64, 0, 0, 52), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom };
        transport.Children.Add(Parts.Round(Parts.Previous, "Previous track", 17, media.Previous));
        transport.Children.Add(toggle);
        transport.Children.Add(Parts.Round(Parts.Next, "Next track", 17, media.Next));
        root.Children.Add(transport);
        Content = root;

        root.KeyDown += (_, e) => { if (e.Key == VirtualKey.Escape) Close(); };
        root.Loaded += (_, _) => root.Focus(FocusState.Programmatic);
        root.SizeChanged += (_, _) => { Clear(); Frame(); };
        AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);

        media.Changed += Frame;
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(1.0 / 15); // the Mac draws this style at 15 frames a second
        timer.Tick += (_, _) => Frame();
        timer.Start();
        Closed += (_, _) => { timer.Stop(); media.Changed -= Frame; };
        Frame();
    }

    void Clear()
    {
        verses.Children.Clear();
        shown.Clear();
        now = -1;
    }

    void Frame()
    {
        double width = root.ActualWidth, height = root.ActualHeight;
        if (width <= 0) return;
        var side = Math.Min(width * 0.3, height * 0.5);
        var synced = media.Lyrics.State == LyricsState.Synced;
        var column = width * 0.44;
        var gap = width * 0.07;
        var x = synced ? (width - side - gap - column) / 2 : (width - side) / 2;

        Parts.Fill(cover, media, side);
        left.Width = side;
        Canvas.SetLeft(left, x);
        Canvas.SetTop(left, (height - side - 90) / 2);
        done.Width = media.Duration > 0 ? side * Math.Min(1, media.Elapsed / media.Duration) : 0;
        title.Text = media.Any ? media.Title : DateTime.Now.ToString("t");
        artist.Text = media.Any ? media.Artist : DateTime.Now.ToString("dddd d MMMM");
        note.Text = media.Any && media.Lyrics.State == LyricsState.Missing ? "No synced lyrics for this song" : "";
        ((FontIcon)toggle.Content).Glyph = media.Playing ? Parts.Pause : Parts.Play;

        if (song != media.Lyrics.Song)
        {
            song = media.Lyrics.Song;
            Clear();
        }
        Canvas.SetLeft(verses, x + side + gap);
        Canvas.SetTop(verses, (height - height * 0.62) / 2 + height * 0.06);
        if (!synced || song.Lines.Count == 0) return;
        var current = song.Line(media.Elapsed) ?? 0;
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
                block.Text = song.Lines[i].Text;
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
            spring.Target = "Translation";
            spring.FinalValue = new Vector3(0, (float)y, 0);
            // A new verse comes in from the bottom of the column.
            if (fresh) visual.Properties.InsertVector3("Translation", new Vector3(0, (float)(height * 0.62), 0));
            block.StartAnimation(spring);
            var fade = compositor.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(1, (float)Song.Opacity(i, now));
            fade.Duration = TimeSpan.FromSeconds(0.45);
            fade.Target = "Opacity";
            if (fresh) visual.Opacity = 0;
            block.StartAnimation(fade);
            y += block.DesiredSize.Height + 26;
        }
    }
}
