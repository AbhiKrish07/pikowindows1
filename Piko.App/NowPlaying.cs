using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media.Imaging;
using Piko.Core;
using Windows.Media.Control;

namespace Piko.App;

/// Whatever player Windows reports (Spotify, browsers, Apple Music…), with synced lyrics for the song.
sealed class NowPlaying
{
    readonly LyricsLoader loader;
    GlobalSystemMediaTransportControlsSessionManager? manager;
    PlayerReport? report;
    string key = "";
    bool asking, demo;

    public string Title { get; private set; } = "";
    public string Artist { get; private set; } = "";
    public double Duration { get; private set; }
    public bool Playing => report?.Playing == true;
    public bool Any => report is not null;
    public BitmapImage? Cover { get; private set; }
    /// The same picture as a file in memory, for drawing the lyric styles.
    public byte[]? CoverBytes { get; private set; }
    public LyricsResult Lyrics { get; private set; } = new(LyricsState.None, new Song([]), "");
    /// The song, its state or its lyrics changed.
    public event Action? Changed;

    public NowPlaying(LyricsLoader loader) => this.loader = loader;

    static double Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
    public double Elapsed => report is null ? 0 : Math.Min(report.Elapsed(Now), Duration > 0 ? Duration : double.MaxValue);

    public void Start(DispatcherQueue queue)
    {
        var timer = queue.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(1);
        timer.Tick += async (_, _) => await Refresh();
        timer.Start();
    }

    async Task SetCover(byte[] bytes)
    {
        var image = new BitmapImage();
        using var stream = new MemoryStream(bytes);
        await image.SetSourceAsync(stream.AsRandomAccessStream());
        Cover = image;
        CoverBytes = bytes;
    }

    /// A made-up song for screenshots; nothing is read from the PC or the network.
    public async Task Demo()
    {
        // A drawn cover: a sunset gradient with a pale disc.
        var device = Microsoft.Graphics.Canvas.CanvasDevice.GetSharedDevice();
        using var picture = new Microsoft.Graphics.Canvas.CanvasRenderTarget(device, 600, 600, 96);
        using (var s = picture.CreateDrawingSession())
        {
            using var sunset = Draw.Linear(s, new(0, 0), new(600, 600), Draw.Rgb(0xC9903A), Draw.Rgb(0xB9504F), Draw.Rgb(0x7B68E8));
            s.FillRectangle(0, 0, 600, 600, sunset);
            s.FillCircle(300, 300, 120, Draw.White(0.88));
        }
        using var png = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        await picture.SaveAsync(png, Microsoft.Graphics.Canvas.CanvasBitmapFileFormat.Png);
        using var bytes = new MemoryStream();
        png.Seek(0);
        await png.AsStreamForRead().CopyToAsync(bytes);
        await SetCover(bytes.ToArray());
        demo = true;
        Title = "Paper Lanterns";
        Artist = "The Made-Up Band";
        Duration = 214;
        report = new PlayerReport(Title, 42.4, 0, true);
        Lyrics = new(LyricsState.Synced, new Song(Lrc.Parse(
            "[00:30.00]Lanterns on the water\n[00:35.00]carry every word\n[00:40.00]I never said out loud\n[00:45.00]and the night keeps count\n[00:50.00]of all the little lights\n[00:55.00]drifting home")), "");
        Changed?.Invoke();
    }

    public async Task Refresh()
    {
        if (demo || asking) return;
        asking = true;
        try
        {
            manager ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            var session = manager.GetCurrentSession();
            var info = session is null ? null : await session.TryGetMediaPropertiesAsync();
            if (session is null || info is null || info.Title.Length == 0)
            {
                if (report is null) return;
                report = null;
                Title = Artist = key = "";
                Cover = null;
                CoverBytes = null;
                Lyrics = new(LyricsState.None, new Song([]), "");
                Changed?.Invoke();
                return;
            }
            var timeline = session.GetTimelineProperties();
            var playing = session.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            var stamp = timeline.LastUpdatedTime.ToUnixTimeMilliseconds() / 1000.0;
            var was = Playing;
            Duration = (timeline.EndTime - timeline.StartTime).TotalSeconds;
            report = new PlayerReport(info.Title, timeline.Position.TotalSeconds, stamp > 0 ? stamp : Now, playing);
            var now = Lrc.Key(info.Artist, info.Title);
            if (now == key)
            {
                if (was != playing) Changed?.Invoke();
                return;
            }
            key = now;
            Title = info.Title;
            Artist = info.Artist;
            Cover = null;
            CoverBytes = null;
            Lyrics = new(LyricsState.Loading, new Song([]), "");
            Changed?.Invoke();
            if (info.Thumbnail is { } thumbnail)
            {
                using var stream = await thumbnail.OpenReadAsync();
                using var bytes = new MemoryStream();
                await stream.AsStreamForRead().CopyToAsync(bytes);
                await SetCover(bytes.ToArray());
                Changed?.Invoke();
            }
            var found = await loader.Load(info.Artist, info.Title, Duration);
            if (key != now) return;
            Lyrics = found;
            Changed?.Invoke();
        }
        catch (Exception e)
        {
            // A player closing mid-question, or a Windows edition without media controls.
            System.Diagnostics.Debug.WriteLine(e);
        }
        finally { asking = false; }
    }

    async Task Tell(Func<GlobalSystemMediaTransportControlsSession, Task> what)
    {
        if (demo || manager?.GetCurrentSession() is not { } session) return;
        await what(session);
        await Refresh();
    }

    public Task Toggle() => Tell(async s => await s.TryTogglePlayPauseAsync());
    public Task Next() => Tell(async s => await s.TrySkipNextAsync());
    public Task Previous() => Tell(async s => await s.TrySkipPreviousAsync());
    public Task Seek(double share) => Tell(async s => await s.TryChangePlaybackPositionAsync((long)(share * Duration * TimeSpan.TicksPerSecond)));
}
