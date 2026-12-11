using System.Runtime.InteropServices;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.UI.Dispatching;
using Piko.Core;

namespace Piko.App;

/// The playing song's lyrics on the desktop: see-through, behind every app, clicks pass through.
/// Stars, Bloom, Notebook, Tide and Pop-ups draw as in ambient mode; the others show the sung line.
sealed class DesktopLyrics : IDisposable
{
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);

    readonly NowPlaying media;
    readonly AmbientSettings settings;
    readonly List<Layered> surfaces = [];
    Layered surface = null!;
    readonly DispatcherQueueTimer timer;
    readonly Art art = new();
    readonly Ears ears = new();
    string artFor = "?", drawn = "?";
    bool busy;

    public DesktopLyrics(DispatcherQueue queue, NowPlaying media, AmbientSettings settings)
    {
        this.media = media;
        this.settings = settings;
        if (settings.AllScreens)
        {
            // Indexed: this list fails when walked with foreach.
            var screens = Microsoft.UI.Windowing.DisplayArea.FindAll();
            for (var i = 0; i < screens.Count; i++)
            {
                var b = screens[i].OuterBounds;
                surfaces.Add(new Layered("Static", true, b.X, b.Y, b.Width, b.Height, onDesktop: true));
            }
        }
        else surfaces.Add(new Layered("Static", true, 0, 0, GetSystemMetrics(0), GetSystemMetrics(1), onDesktop: true));
        timer = queue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(80);
        timer.Tick += async (_, _) => await Frame();
        timer.Start();
    }

    async Task Frame()
    {
        if (busy) return;
        busy = true;
        try
        {
            var wanted = $"{media.Title}\n{media.Artist}\n{media.CoverBytes?.Length}";
            if (wanted != artFor)
            {
                artFor = wanted;
                await art.Load(CanvasDevice.GetSharedDevice(), media);
            }
            Paint();
        }
        catch (Exception e) { System.Diagnostics.Debug.WriteLine(e); }
        finally { busy = false; }
    }

    void Paint()
    {
        var shows = media.Any && media.Lyrics.State == LyricsState.Synced;
        var time = media.Elapsed + settings.LyricOffset;
        var song = media.Lyrics.Song;
        var moving = shows && media.Playing && settings.Style is LyricStyle.Stars or LyricStyle.Bloom or LyricStyle.Notebook or LyricStyle.Tide or LyricStyle.Cards;
        // A still picture is only handed to Windows again when it changes.
        var key = shows ? $"{artFor}{settings.Style}{song.Line(time)}{media.Playing}" : "";
        if (!moving && key == drawn) return;
        drawn = key;
        foreach (var one in surfaces) Draw1(one, shows, song, time);
    }

    void Draw1(Layered one, bool shows, Song song, double time)
    {
        surface = one;
        using (var s = surface.Target.CreateDrawingSession())
        {
            s.Clear(Draw.Black(0));
            if (shows)
            {
                double w = surface.Target.Size.Width, h = surface.Target.Size.Height;
                var m = new Moment(art, song, time, ears.Beat(song.Pulse(time)), w, h, media.Title, media.Artist, media.Duration, media.Playing);
                switch (settings.Style)
                {
                    case LyricStyle.Stars: Styles.Stars(s, m); break;
                    case LyricStyle.Bloom: Styles.Bloom(s, m); break;
                    case LyricStyle.Notebook: Styles.Notebook(s, m); break;
                    case LyricStyle.Tide: Styles.Tide(s, m); break;
                    case LyricStyle.Cards: Styles.Cards(s, m); break;
                    default: Line(s, song, song.Line(time) ?? 0, w, h); break;
                }
            }
        }
        surface.Present();
    }

    static void Line(CanvasDrawingSession s, Song song, int now, double width, double height)
    {
        for (var i = 0; i < 2 && now + i < song.Lines.Count; i++)
        {
            using var font = Draw.Font(i == 0 ? 40 : 24, 700);
            font.WordWrapping = CanvasWordWrapping.WholeWord;
            font.HorizontalAlignment = CanvasHorizontalAlignment.Center;
            var box = new Windows.Foundation.Rect(width * 0.15, height * 0.66 + i * 100, width * 0.7, 110);
            s.DrawText(song.Lines[now + i].Text, new Windows.Foundation.Rect(box.X + 2, box.Y + 2, box.Width, box.Height), Draw.Black(0.6), font);
            s.DrawText(song.Lines[now + i].Text, box, Draw.White(i == 0 ? 1 : 0.5), font);
        }
    }

    public void Dispose()
    {
        timer.Stop();
        foreach (var one in surfaces) one.Dispose();
    }
}
