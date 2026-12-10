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

    /// A made-up song for screenshots; nothing is read from the PC or the network.
    public void Demo()
    {
        demo = true;
        Title = "Paper Lanterns";
        Artist = "The Made-Up Band";
        Duration = 214;
        report = new PlayerReport(Title, 41, 0, true);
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
            Lyrics = new(LyricsState.Loading, new Song([]), "");
            Changed?.Invoke();
            if (info.Thumbnail is { } thumbnail)
            {
                using var stream = await thumbnail.OpenReadAsync();
                var image = new BitmapImage();
                await image.SetSourceAsync(stream);
                Cover = image;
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
