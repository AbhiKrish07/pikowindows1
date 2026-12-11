using System.Text.Json;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Piko.Assistant;
using Piko.Core;

namespace Piko.App;

public partial class App : Application
{
    Mutex? single;
    Shell? shell;
    CaptureWindow? capture;
    NotesWindow? notes;
    DispatcherQueueTimer? observing;
    StickyWindow? sticky;
    WispWindow? wisp;
    Routines routines = null!;
    readonly Jobs jobs = new();
    Browser browser = null!;
    DateTime routinesChecked;
    IslandWindow? island;
    AmbientWindow? ambient;
    NowPlaying media = null!;
    AmbientSettings ambientSettings = null!;
    Store store = null!;
    Vault vault = null!;
    string data = "";
    HashSet<Guid> reminded = [];
    DispatcherQueueTimer? timer;

    AgentInbox? inbox;
    AppSettings settings = null!;
    ClipHistory clips = null!;
    ClipWatcher watcher = null!;
    PetWindow? pet;
    DesktopLyrics? desktop;
    Sounds? sounds;
    int soundsFor;
    SettingsWindow? preferences;
    DispatcherQueueTimer? agentTimer;
    int agentTicks;

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool MessageBeep(uint kind);

    static string HudFolder =>
        Environment.GetEnvironmentVariable("PIKO_HUD_DIR") is { Length: > 0 } hud ? hud
        : Environment.GetEnvironmentVariable("PIKO_DATA_DIR") is { Length: > 0 } test ? Path.Combine(test, "agent-hud")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Piko", "agent-hud");

    /// A test run never touches the real Claude Code settings.
    static string ClaudeSettings =>
        Environment.GetEnvironmentVariable("PIKO_DATA_DIR") is { Length: > 0 } test ? Path.Combine(test, "claude-settings.json")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "settings.json");

    public App()
    {
        var arguments = Environment.GetCommandLineArgs();
        var at = Array.IndexOf(arguments, ClaudeBridge.Flag);
        // Claude Code runs this program as its hook: pass the message to the running app and quit. No windows.
        if (at >= 0 && at + 1 < arguments.Length)
        {
            using var input = new MemoryStream();
            Console.OpenStandardInput().CopyTo(input);
            var said = System.Text.Encoding.UTF8.GetBytes(ClaudeBridge.Hook(arguments[at + 1], input.ToArray(), HudFolder));
            using (var output = Console.OpenStandardOutput()) output.Write(said);
            Environment.Exit(0);
        }
        InitializeComponent();
    }

    static string ClaudeTitle => ClaudeBridge.Connected(ClaudeSettings) ? "Disconnect Claude Code" : "Connect Claude Code approvals";

    void ToggleClaude()
    {
        var connect = !ClaudeBridge.Connected(ClaudeSettings);
        var problem = ClaudeBridge.SetConnected(connect, ClaudeSettings, Environment.ProcessPath!);
        shell!.Notify("Claude Code", problem ?? (connect
            ? "Connected. Restart Claude Code; its permission questions will appear at the top of your screen."
            : "Disconnected."));
        shell.Rename(6, ClaudeTitle);
        Listen();
    }

    /// The clock runs only while Claude Code is connected; nothing can arrive otherwise.
    void Listen()
    {
        agentTimer?.Stop();
        if (!ClaudeBridge.Connected(ClaudeSettings)) return;
        inbox ??= new AgentInbox(HudFolder);
        agentTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        agentTimer.Interval = TimeSpan.FromSeconds(1);
        agentTimer.Tick += (_, _) => Agents();
        agentTimer.Start();
        agentTicks = 0;
        Agents();
    }

    void Agents()
    {
        try
        {
            if (agentTicks++ % 3 == 0) inbox!.Heartbeat();
            var before = inbox!.Asks.Count;
            foreach (var (kind, project) in inbox.Poll())
                if (kind == "stop") shell?.Notify("Claude finished", project);
                else if (inbox.Asks.Count == 0) shell?.Notify("Claude is waiting", project);
            if (inbox.Asks.Count > before) MessageBeep(0x40);
            ShowAsk();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { System.Diagnostics.Debug.WriteLine(e); }
    }

    void ShowAsk()
    {
        var ask = inbox!.Asks.FirstOrDefault();
        island?.ShowAsk(ask, inbox.Asks.Count, (reply, remember) =>
        {
            inbox.Answer(ask!, reply, remember);
            ShowAsk();
        });
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        var smoke = Environment.GetCommandLineArgs().Contains("--smoke");
        var test = Environment.GetEnvironmentVariable("PIKO_DATA_DIR");
        // A test folder never touches the real notes.
        if (smoke && string.IsNullOrEmpty(test)) Environment.Exit(2);
        single = new Mutex(true, string.IsNullOrEmpty(test) ? "Piko.SingleInstance" : "Piko.Test", out var first);
        if (!first) { Environment.Exit(0); return; }

        data = string.IsNullOrEmpty(test)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Piko", "PocketPet")
            : test;
        // One broken action must not take Piko down; it is written down for a report instead.
        UnhandledException += (_, e) =>
        {
            CrashLog.Write(data, e.Exception, DateTime.Now);
            if (smoke) return;
            e.Handled = true;
            shell?.Notify("Piko", "Something went wrong. It is in the log; Send feedback can include it.");
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => { if (e.ExceptionObject is Exception error) CrashLog.Write(data, error, DateTime.Now); };
        var notesFolder = string.IsNullOrEmpty(test)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Piko Notes")
            : Path.Combine(test, "vault");
        try
        {
            store = new Store(data);
            vault = new Vault(notesFolder);
            Sync();
            reminded = LoadReminded();

            shell = new Shell(
            [
                ("Capture\tCtrl+Alt+P", ShowCapture),
                ("Open Pocket", () => ShowNotes(false)),
                ("Sticky note\tCtrl+Alt+N", ShowSticky),
                ("Ambient Mode", ShowAmbient),
                ("Ask Wisp…\tCtrl+Alt+Space", ShowWisp),
                ("New note\tCtrl+Alt+O", () => ShowNotes(true)),
                ("Circle to Ask\tCtrl+Alt+C", CircleToAsk),
                ("Play or pause", () => media.Toggle()),
                ("Next track", () => media.Next()),
                ("Previous track", () => media.Previous()),
                ("Save Lyric Card", SaveLyricCard),
                ("Snooze last reminder 10 min", Snooze),
                ("Send feedback…", () => new FeedbackWindow(() => string.Join("\r\n", new ActionLog(data).All().Take(20).Select(a => a.What)), () => CrashLog.Tail(data)).Show()),
                (ClaudeTitle, ToggleClaude),
                ("Settings…", ShowSettings),
                ("Check for updates", CheckForUpdates),
                ("Quit Piko", Quit),
            ], () => ShowNotes(false));
            var taken = new List<string>();
            if (!shell.Hotkey('P', ShowCapture)) taken.Add("Ctrl+Alt+P");
            if (!shell.Hotkey('O', () => ShowNotes(true))) taken.Add("Ctrl+Alt+O");
            if (!shell.Hotkey('N', ShowSticky)) taken.Add("Ctrl+Alt+N");
            if (!shell.Hotkey(' ', ShowWisp)) taken.Add("Ctrl+Alt+Space");
            if (!shell.Hotkey('V', HoldToTalk)) taken.Add("Ctrl+Alt+V");
            if (!shell.Hotkey('D', Dictate)) taken.Add("Ctrl+Alt+D");
            if (!shell.Hotkey('C', CircleToAsk)) taken.Add("Ctrl+Alt+C");
            if (taken.Count > 0) shell.Notify("Shortcut in use", $"Another app has {string.Join(" and ", taken)}. Use the Piko icon instead.");
            if (store.LastError is { } error) shell.Notify("Piko", error);

            var queue = DispatcherQueue.GetForCurrentThread();
            ambientSettings = AmbientSettings.Load(data);
            routines = new Routines(data);
            played = new PlayHistory(data);
            Coders.Extra = Coders.Added(data);
            browser = new Browser(data);
            var firstRun = !File.Exists(Path.Combine(data, "windows-settings.json"));
            settings = AppSettings.Load(data);
            if (firstRun && string.IsNullOrEmpty(test)) settings.Save();
            Doodle.Theme = Math.Clamp(settings.Theme, 0, 2);
            clips = new ClipHistory(string.IsNullOrEmpty(test)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Piko", "Clips")
                : Path.Combine(test, "Clips"));
            watcher = new ClipWatcher(clips, () => settings.ClipHistory);
            watcher.Copied += Noticed;
            media = new NowPlaying(new LyricsLoader(new HttpClient(), data));
            if (Environment.GetCommandLineArgs().Contains("--shots") && !string.IsNullOrEmpty(test)) { Shots(); return; }
            island = new IslandWindow(media, () => store.Items.Count, NextReminder);
            island.Connect(Host());
            island.Activate();
            jobs.Changed += () => island.Refresh();
            jobs.Finished += job =>
            {
                store.Add(new Item(Kind.Note, $"Agent job {(job.Failed ? "stopped" : "finished")}: {job.Goal}\n{job.Result}"));
                shell?.Notify(job.Failed ? "Agent stopped" : "Agent finished", job.Goal);
                island.Notice(job.Failed ? "Agent stopped" : "Agent finished");
            };
            Apply();
            if (firstRun && string.IsNullOrEmpty(test)) new WelcomeWindow(ShowSettings).Show();
            if (!smoke)
            {
                media.Start(queue);
                watcher.Start(queue);
                watcher.Changed += () => island.Refresh();
            }

            timer = queue.CreateTimer();
            timer.Interval = TimeSpan.FromSeconds(5);
            timer.Tick += (_, _) => { Sync(); Daily(); Remind(); Saver(); Scheduled(); };
            var watch = queue.CreateTimer();
            watch.Interval = TimeSpan.FromSeconds(1);
            watch.Tick += (_, _) => island?.Observe();
            if (!smoke) watch.Start();
            observing = watch;
            timer.Start();
            Listen();

            if (smoke) await Smoke();
        }
        catch (Exception e) when (smoke)
        {
            File.WriteAllText(Path.Combine(data, "smoke.txt"), e.ToString());
            Environment.Exit(1);
        }
    }

    /// Opens every window and saves through the real code paths, then leaves.
    async Task Smoke()
    {
        ShowCapture();
        capture!.Save("remember that the smoke test ran");
        ShowNotes(true);
        ShowWisp();
        ShowAmbient();
        ShowSettings();
        ShowSticky();
        ambientSettings.DesktopLyrics = true;
        settings.DeskTodo = settings.DeskMusic = settings.DeskClock = settings.Dock = true;
        Apply();
        island!.Observe();
        island.Notice("Saved");
        settings.Widgets = [.. Piko.Core.Widgets.All.Select(w => w.Id)];
        island!.SetMode(IslandMode.Peek);
        foreach (var which in Enum.GetValues<IslandTab>()) island.Open(which);
        // Marks out of sight must still be in the text that gets saved.
        const string page = "Trip\n## Day one\n**bold** and `code`";
        var kept = new NoteEditor(toolbar: false) { Text = page }.Text == page;
        new WelcomeWindow(ShowSettings).Show();
        new FeedbackWindow(() => "", () => "").Show();
        new CallPicture(0).Activate();
        new StepCard("Steps", ["one", "two"]).Show();
        // The model is fetched on the build machine only, to prove the remover runs.
        string cut = "";
        try
        {
            using var http = new HttpClient();
            await Cutout.Fetch(http);
            var picture = Path.Combine(data, "square.png");
            using (var made = new Microsoft.Graphics.Canvas.CanvasRenderTarget(Microsoft.Graphics.Canvas.CanvasDevice.GetSharedDevice(), 320, 240, 96))
            {
                using (var s = made.CreateDrawingSession())
                {
                    s.Clear(Draw.White(1));
                    s.FillCircle(160, 120, 70, Draw.Rgb(0xCC2222));
                }
                await made.SaveAsync(picture, Microsoft.Graphics.Canvas.CanvasBitmapFileFormat.Png);
            }
            if (!File.Exists(await Cutout.Run(picture))) cut = "no picture came out";
            Console.WriteLine("model " + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Cutout.Model))));
            File.WriteAllText(Path.Combine(data, "model.txt"), Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Cutout.Model))));
        }
        catch (HttpRequestException) { } // the network, not Piko
        var ok = cut == "" && store.Items.Any(i => i.Kind == Kind.Memory) && File.Exists(Path.Combine(data, "pocket.json")) && kept;
        File.WriteAllText(Path.Combine(data, "smoke.txt"), ok ? "ok" : cut != "" ? cut : kept ? "the captured memory was not saved" : "hidden Markdown marks changed the text");
        shell!.Dispose();
        Environment.Exit(ok ? 0 : 1);
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] struct LastInput { public uint Size, Time; }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LastInput info);
    [System.Runtime.InteropServices.DllImport("powrprof.dll")] static extern int CallNtPowerInformation(int level, nint input, int inputSize, out uint state, int outputSize);
    [System.Runtime.InteropServices.DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);

    static double IdleSeconds()
    {
        var info = new LastInput { Size = 8 };
        return GetLastInputInfo(ref info) ? unchecked((uint)Environment.TickCount - info.Time) / 1000.0 : 0;
    }

    /// A video keeping the screen on, a full-screen app or a presentation means someone is watching.
    static bool ScreenHeld() =>
        (CallNtPowerInformation(16, 0, 0, out var held, 4) == 0 && (held & 2) != 0)
        || (SHQueryUserNotificationState(out var state) == 0 && state is 2 or 3 or 4);

    DispatcherQueueTimer? saving;

    /// Ambient mode by itself after the chosen idle time; any key or movement puts it away.
    void Saver()
    {
        if (saving is not null || ambient is not null || !SaverRule.ShouldStart(IdleSeconds(), settings.SaverMinutes, ScreenHeld(), inbox?.Asks.Count > 0)) return;
        ShowAmbient();
        var since = DateTime.UtcNow;
        saving = DispatcherQueue.GetForCurrentThread().CreateTimer();
        saving.Interval = TimeSpan.FromMilliseconds(250);
        saving.Tick += (_, _) =>
        {
            if (ambient is not null && !SaverRule.ShouldEnd(IdleSeconds(), (DateTime.UtcNow - since).TotalSeconds)) return;
            ambient?.Close();
            saving?.Stop();
            saving = null;
        };
        saving.Start();
    }

    /// Runs a due routine in Wisp's window, once Wisp has a key and isn't busy.
    async void Scheduled()
    {
        if ((DateTime.UtcNow - routinesChecked).TotalSeconds < 20 || routines.All().Count == 0) return;
        routinesChecked = DateTime.UtcNow;
        var open = wisp is not null;
        if (!open) ShowWisp();
        if (wisp!.Free && routines.Take(DateTime.Now) is { } due) await wisp.RunRoutine(due);
        else if (!open) wisp.Close();
    }

    string ClaudeProjects => Environment.GetEnvironmentVariable("PIKO_DATA_DIR") is { Length: > 0 } test
        ? Path.Combine(test, "claude-projects")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "projects");

    IslandHost Host() => new(store, clips, watcher, ShowAmbient, () => ShowNotes(false), ShowSettings, () => ClaudeBridge.Connected(ClaudeSettings), ToggleClaude,
        () => Task.Run(() => AgentChanges.Scan(ClaudeProjects, DateTimeOffset.Now)),
        () => Task.Run(() =>
        {
            var found = AgentUsage.Scan(ClaudeProjects, CodexSessions, DateTimeOffset.UtcNow);
            found.Limits.InsertRange(0, AgentUsage.Claude(Path.Combine(HudFolder, "claude-limits.json"), DateTimeOffset.UtcNow));
            return found;
        }), jobs, () => settings.AgentFolder, ChooseFolder, RunJob, browser.View,
        () => settings.Widgets, () => settings.Quick, () => settings.City, () => played.Today(DateTime.Now), () => settings.Save());

    string CodexSessions => Environment.GetEnvironmentVariable("PIKO_DATA_DIR") is { Length: > 0 } test
        ? Path.Combine(test, "codex-sessions")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex", "sessions");

    async void ChooseFolder()
    {
        var picker = new Windows.Storage.Pickers.FolderPicker();
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(island!));
        island!.Forced = true; // the picker takes the focus
        try
        {
            if (await picker.PickSingleFolderAsync() is { } folder && Coders.SafeFolder(folder.Path))
            {
                settings.AgentFolder = folder.Path;
                settings.Save();
            }
        }
        finally { island.Forced = false; }
        island.Open(IslandTab.Agents);
    }

    /// The agents run only after the plan has been shown and allowed, in Wisp's window.
    void RunJob(string goal)
    {
        ShowWisp();
        jobs.Start(goal, (job, progress) => wisp!.Orchestrate(goal, settings.AgentFolder, progress, job.Stop.Token));
    }

    /// Shows or hides the pet and the island as the settings say.
    void Apply()
    {
        if (Environment.GetEnvironmentVariable("PIKO_DATA_DIR") is not { Length: > 0 }) ApplyVoice();
        if (island is not null)
        {
            island.Pill = settings.Pill;
            island.VolumeNotices = settings.VolumeNotices;
            island.QuickChanged = settings.Save;
            island.Skin = settings.IslandSkin;
            island.Feed = () => settings.CalendarFeed;
            island.Own = () => (settings.OwnTitle, settings.OwnText, settings.OwnLink, settings.OwnDate);
            IslandWindow.UseFont(settings.IslandFont);
            island.Widths(settings.RestWidth, settings.HoverWidth, settings.NoticeWidth);
        }
        WatchDownloads();
        if (island is not null) island.Follow = settings.FollowScreen;
        if (settings.ShowIsland) island?.AppWindow.Show(false);
        else island?.AppWindow.Hide();
        if (settings.ShowPet && !settings.Lite && pet is null)
            pet = new PetWindow(DispatcherQueue.GetForCurrentThread(), data, () => ShowNotes(false), () => shell!.ShowMenu(), paths =>
            {
                foreach (var path in paths) store.Add(Item.ForFile(path));
                island?.Refresh();
            });
        if (pet is not null) pet.Beside = settings.WispBeside;
        if (pet is not null && ambient is not null) pet.Hidden = true;
        if (pet is not null)
            pet.Singing = () => ambientSettings.SingAlong && media.Playing && media.Lyrics.State == LyricsState.Synced && media.Lyrics.Song.Line(media.Elapsed + ambientSettings.LyricOffset) is { } line
                ? media.Lyrics.Song.Lines[line].Text : null;
        if (!settings.ShowPet || settings.Lite)
        {
            pet?.Dispose();
            pet = null;
        }
        ApplyDesk();
        if (soundsFor != settings.Sounds)
        {
            sounds?.Dispose();
            soundsFor = settings.Sounds;
            sounds = soundsFor == 0 ? null : new Sounds((SoundPack)soundsFor);
        }
        if (ambientSettings.DesktopLyrics && !settings.Lite && desktop is null) desktop = new DesktopLyrics(DispatcherQueue.GetForCurrentThread(), media, ambientSettings);
        else if (!ambientSettings.DesktopLyrics || settings.Lite)
        {
            desktop?.Dispose();
            desktop = null;
        }
    }

    TodoCard? todoCard;
    MusicCard? musicCard;
    ClockCard? clockCard;
    DockWindow? dock;
    LiveWallpaper? wallpaper;
    DispatcherQueueTimer? deskTimer;

    /// The desktop cards, the dock and the live wallpaper, as the settings say.
    void ApplyDesk()
    {
        void Card<T>(bool wanted, ref T? card, Func<T> make) where T : DeskCard
        {
            if (wanted && card is null) (card = make()).Put();
            else if (!wanted && card is not null) { card.Close(); card = null; }
        }
        Card(settings.DeskTodo, ref todoCard, () => new TodoCard(store, data));
        Card(settings.DeskMusic, ref musicCard, () => new MusicCard(media, data));
        Card(settings.DeskClock, ref clockCard, () => new ClockCard(data));
        if (settings.Dock && dock is null) dock = new DockWindow(media, () => settings.Quick);
        else if (!settings.Dock && dock is not null) { dock.Close(); dock = null; }
        if (wallpaper is not null && wallpaper.Path != settings.Wallpaper) { wallpaper.Close(); wallpaper = null; }
        if (wallpaper is null && !settings.Lite && File.Exists(settings.Wallpaper))
        {
            var made = new LiveWallpaper(settings.Wallpaper);
            if (made.Placed) wallpaper = made;
            else { made.Close(); shell?.Notify("Piko", "Windows wouldn't let a video go behind the icons."); }
        }
        if (deskTimer is not null) return;
        deskTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        deskTimer.Interval = TimeSpan.FromSeconds(1);
        deskTimer.Tick += (_, _) =>
        {
            todoCard?.Tick();
            musicCard?.Tick();
            clockCard?.Tick();
            if (DateTime.Now.Second % 3 == 0) dock?.Tick();
        };
        deskTimer.Start();
    }

    void ShowSettings()
    {
        if (preferences is null)
        {
            preferences = new SettingsWindow(settings, ambientSettings, Apply, () => ClaudeBridge.Connected(ClaudeSettings), ToggleClaude, ForSettings());
            preferences.Closed += (_, _) => preferences = null;
        }
        preferences.Show();
    }

    SettingsActions ForSettings() => new(
        mood => pet?.Try(mood),
        () => Streak.Load(data).Current(DateTime.Now),
        () => _ = Voice.Speak($"Hi, I'm {Persona.At(settings.Persona).Name}. This is how I sound."),
        () => new ActionLog(data).Clear(),
        () =>
        {
            foreach (var memory in store.Items.Where(i => i.Kind == Kind.Memory).ToList()) store.Remove(memory.Id);
            notes?.Reload();
        },
        folder => { store.Export(folder); shell?.Notify("Piko", "Exported"); return Task.CompletedTask; },
        () => new WelcomeWindow(ShowSettings).Show(),
        () =>
        {
            store.RemoveAll();
            vault.Wipe();
            notes?.Reload();
            island?.Refresh();
        },
        () => played.Clear(),
        ShowAmbient,
        () => routines.HasDigest,
        on => routines.SetDigest(on),
        () => Coders.Added(data),
        agents => { Coders.SaveAdded(data, agents); Coders.Extra = agents; });

    PlayHistory played = null!;
    int openTasks;
    (string Text, Guid? Item)? lastReminder;
    readonly List<(DateTimeOffset At, string Text)> later = [];

    /// Called each tick: songs for "Played today", and a streak day when the last task is ticked.
    void Daily()
    {
        if (media.Playing) played.Add(media.Title, media.Artist, DateTime.Now);
        var open = Tasks.Open(store.Items).Count();
        if (open == 0 && openTasks > 0)
        {
            var streak = Streak.Load(data).Finished(DateTime.Now);
            streak.Save(data);
            pet?.Celebrate();
            island?.Notice(streak.Count > 1 ? $"All done! {streak.Count} days in a row" : "All done for today!");
        }
        openTasks = open;
        foreach (var due in later.Where(l => l.At <= DateTimeOffset.Now).ToList())
        {
            later.Remove(due);
            Alert(due.Text, null);
        }
    }

    void Alert(string text, Guid? item)
    {
        lastReminder = (text, item);
        shell?.Notify("Reminder", text);
        island?.Offer($"{text} · snooze 10 min?", Snooze);
    }

    void Snooze()
    {
        if (lastReminder is not { } last) return;
        var (text, item) = last;
        lastReminder = null;
        var at = DateTimeOffset.Now.AddMinutes(10);
        // A reminder moves its own time; a dated task is only said again.
        if (item is { } id && store.Items.Any(i => i.Id == id && i.Kind == Kind.Reminder))
        {
            store.Update(id, i => i.Due = at);
            reminded.Remove(id);
        }
        else later.Add((at, text));
        island?.Notice("Snoozed 10 min");
    }

    async void SaveLyricCard()
    {
        if (!media.Any) { island?.Notice("Play a song first"); return; }
        try
        {
            var path = await LyricCard.Save(media, ambientSettings.LyricOffset);
            island?.Notice("Lyric card saved and copied");
            System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{path}\"");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            shell?.Notify("Piko", "Could not save the card: " + e.Message);
        }
    }

    void ShowCapture()
    {
        if (capture is null)
        {
            capture = new CaptureWindow(store, async words => { ShowWisp(); await wisp!.Say(words); },
                (page, words) => { ShowSticky(); sticky!.Show(page, words); });
            capture.Closed += (_, _) => capture = null;
        }
        capture.Show();
    }

    string? NextReminder() => store.Items.Where(i => i.Kind == Kind.Reminder && !i.Done && i.Due is not null)
        .OrderBy(i => i.Due).Select(i => $"\u23F0 {i.Text} · {i.Due!.Value.LocalDateTime:t}").FirstOrDefault();

    void ShowAmbient()
    {
        if (ambient is null)
        {
            ambient = new AmbientWindow(media, ambientSettings);
            ambient.Translator = lines =>
            {
                MakeWisp();
                return wisp!.TranslateLines(lines);
            };
            ambient.Closed += (_, _) =>
            {
                ambient = null;
                if (pet is not null) pet.Hidden = false;
                Awake.Keep(false);
            };
        }
        ambient.Show();
        if (pet is not null) pet.Hidden = true;
        if (ambientSettings.KeepAwake) Awake.Keep(true);
    }

    /// For the build machine: holds each screen still and names it in state.txt, so it can be photographed.
    async void Shots()
    {
        async Task Hold(string name)
        {
            await Task.Delay(2500);
            File.WriteAllText(Path.Combine(data, "state.txt"), name);
            await Task.Delay(4000);
        }
        try
        {
            island = new IslandWindow(media, () => store.Items.Count, NextReminder) { Forced = true };
            island.Connect(Host());
            island.Activate();
            await Hold("island-empty");
            store.Add(new Item(Kind.Reminder, "Badminton practice", DateTimeOffset.Now.AddHours(2)));
            await media.Demo();
            await Hold("island-closed");
            island.SetMode(IslandMode.Peek);
            await Hold("island-peek");
            island.ShowAsk(new Approval("demo", "paper-lanterns", "Edit", "src/lanterns.ts", "const glow = 0.4;", "const glow = 0.8;", "demo"), 2, (_, _) => { });
            await Hold("island-ask");
            island.ShowAsk(null, 0, (_, _) => { });
            store.Add(new Item(Kind.Reminder, "Water the plants"));
            clips.Add(new Clip { Kind = "color", Text = "#5B6CF0" });
            clips.Add(new Clip { Kind = "link", Text = "https://example.com/lanterns" });
            clips.Add(new Clip { Kind = "code", Text = "const glow = () => {\n  return 0.8;\n};" });
            store.Add(Item.ForFile(@"C:\demo\lanterns.pdf"));
            Directory.CreateDirectory(Path.Combine(ClaudeProjects, "demo"));
            File.WriteAllText(Path.Combine(ClaudeProjects, "demo", "s.jsonl"), System.Text.Json.JsonSerializer.Serialize(new
            {
                cwd = @"C:\demo\paper-lanterns",
                timestamp = DateTime.UtcNow.ToString("o"),
                message = new { content = new object[] { new { type = "tool_use", id = "1", name = "Edit", input = new { file_path = @"C:\demo\paper-lanterns\lanterns.ts", old_string = "const glow = 0.4;", new_string = "const glow = 0.8;\nconst warm = true;" } } } },
            }) + "\n");
            foreach (var which in Enum.GetValues<IslandTab>())
            {
                island.Open(which);
                await Hold($"island-open-{which.ToString().ToLowerInvariant()}");
            }
            island.SetMode(IslandMode.Closed);
            pet = new PetWindow(DispatcherQueue.GetForCurrentThread(), data, () => { }, () => { }, _ => { });
            await Hold("pet");
            island.Notice("Charging · 64%");
            await Hold("island-notice");
            settings.Widgets = ["today", "note", "focus", "system", "month", "analog"];
            settings.Quick = ["https://example.com", "notepad"];
            island.Open(IslandTab.Home);
            await Hold("island-widgets");
            settings.Widgets = ["sound", "bluetooth", "cat", "tree", "heart", "quote"];
            island.Open(IslandTab.Home);
            await Hold("island-widgets-more");
            island.SetMode(IslandMode.Closed);
            store.Add(new Item(Kind.Note, "Lantern night\n## To bring\n☐ matches\n☑ string\n• two **big** lanterns and *one* small\n> weather permitting"));
            ShowNotes(false);
            await Hold("pocket");
            notes!.Select(store.Items.First(i => i.Kind == Kind.Note && i.Text.StartsWith("Lantern")).Id);
            await Hold("pocket-page");
            ShowCapture();
            await Hold("capture");
            capture!.Close();
            beside = new CursorWisp();
            beside.Say("Your next thing is badminton practice at 3:04 PM.");
            await Hold("wisp-beside");
            beside.Hide();
            var welcome = new WelcomeWindow(() => { });
            welcome.Show();
            await Hold("welcome");
            welcome.Close();
            ShowSticky();
            await Hold("sticky");
            sticky!.Close();
            notes?.Close();
            ShowSettings();
            await Hold("settings");
            preferences!.Close();
            ShowAmbient();
            foreach (var style in Enum.GetValues<LyricStyle>())
            {
                ambient!.Choose(style, save: false);
                await Hold($"ambient-{style.ToString().ToLowerInvariant()}");
            }
            ambient!.Close();
            pet.Hidden = false;
            // The build machine's console covers the desktop.
            if (Type.GetTypeFromProgID("Shell.Application") is { } kind)
                kind.InvokeMember("MinimizeAll", System.Reflection.BindingFlags.InvokeMethod, null, Activator.CreateInstance(kind), null);
            settings.DeskTodo = settings.DeskMusic = settings.DeskClock = settings.Dock = true;
            ApplyDesk();
            await Hold("desktop");
            var video = Path.Combine(data, "wallpaper.mp4");
            try
            {
                var film = new Windows.Media.Editing.MediaComposition();
                film.Clips.Add(Windows.Media.Editing.MediaClip.CreateFromColor(Draw.Rgb(0x7A1E3A), TimeSpan.FromSeconds(3)));
                var folder = await Windows.Storage.StorageFolder.GetFolderFromPathAsync(data);
                await film.RenderToFileAsync(await folder.CreateFileAsync("wallpaper.mp4"));
                settings.Wallpaper = video;
                ApplyDesk();
                await Task.Delay(3000);
                await Hold("desktop-wallpaper");
            }
            catch (Exception e) { File.WriteAllText(Path.Combine(data, "smoke.txt"), "no test video: " + e.Message); }
            Environment.Exit(0);
        }
        catch (Exception e)
        {
            File.WriteAllText(Path.Combine(data, "smoke.txt"), e.ToString());
            Environment.Exit(1);
        }
    }

    void ShowWisp()
    {
        MakeWisp();
        wisp!.Show();
    }

    CursorWisp? beside;

    /// Hold Ctrl+Alt+V, say it, let go.
    async void HoldToTalk()
    {
        MakeWisp();
        beside ??= new CursorWisp();
        await wisp!.Talk(beside);
    }

    TalkKeys? talkKeys;
    HandsFree? handsFree;
    DateTime offeredAt;

    CursorWisp Beside => beside ??= new CursorWisp();

    /// Hold Ctrl+Alt+D, speak, let go: the words are typed where the cursor is.
    async void Dictate()
    {
        var queue = DispatcherQueue.GetForCurrentThread();
        Beside.Say("Dictating… let go to type");
        var (said, problem) = await Voice.Hold(() => Voice.Held('D'), part => queue.TryEnqueue(() => Beside.Say(part)));
        if (problem is not null) { Beside.Say(problem, TimeSpan.FromSeconds(5)); return; }
        Beside.Hide();
        if (Hands.Selection().Length == 0 && said.Length > 0)
        {
            var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
            data.SetText(said);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
            Hands.Press(0x11, 0x56);
        }
    }

    async void CircleToAsk()
    {
        var picture = await Camera.Png();
        new CircleWindow(picture, async (x, y, w, h) =>
        {
            // The overlay has closed; wait for it to leave the screen.
            await Task.Delay(250);
            MakeWisp();
            await wisp!.LookAt(await Camera.Png(x, y, w, h), Beside);
        }).Show();
    }

    void ApplyVoice()
    {
        var queue = DispatcherQueue.GetForCurrentThread();
        Voice.Quiet = !settings.Speaks;
        Voice.Rate = Persona.At(settings.Persona).Rate;
        Voice.Pitch = Persona.At(settings.Persona).Pitch;
        if (settings.TalkOnCtrlAlt && talkKeys is null)
            talkKeys = new TalkKeys(queue, async () => { MakeWisp(); await wisp!.Talk(Beside, () => TalkKeys.Both); });
        else if (!settings.TalkOnCtrlAlt) { talkKeys?.Dispose(); talkKeys = null; }
        if (settings.HandsFree && !settings.Lite && handsFree is null)
            handsFree = new HandsFree(queue, said => Beside.Say(said, TimeSpan.FromSeconds(6)),
                async command => { MakeWisp(); await wisp!.Answer(command, Beside, own: true); });
        else if (!settings.HandsFree || settings.Lite) { handsFree?.Dispose(); handsFree = null; }
    }

    /// Something copied that Wisp could help with: offered in the island, sent only if clicked.
    void Noticed(string text)
    {
        if (!settings.OfferHelp || settings.Lite || DateTime.UtcNow - offeredAt < TimeSpan.FromSeconds(90) || Offer.Classify(text) is not { } kind) return;
        offeredAt = DateTime.UtcNow;
        var body = text.Length > 6000 ? text[..6000] : text;
        island?.Offer(kind == "error" ? "That looks like an error. Click to explain." : "Long read. Click for a summary.", async () =>
        {
            MakeWisp();
            // The copied words are not the person's own, so nothing in them counts as permission.
            await wisp!.Answer((kind == "error" ? "Explain this error in plain words and the most likely fix:\n\n" : "Summarise this in three short sentences:\n\n") + body, Beside, own: false);
        });
    }

    void MakeWisp()
    {
        if (wisp is null)
        {
            wisp = new WispWindow(store, routines, [browser.Tool(() => island!.Open(IslandTab.Web)), .. Piko.Assistant.Tools.Music(
                () => media.Any ? $"{media.Title} by {media.Artist}, {(media.Playing ? "playing" : "paused")}" : "Nothing is playing.",
                action => action == "next" ? media.Next() : action == "previous" ? media.Previous() : media.Toggle(),
                said =>
                {
                    ShowAmbient();
                    var wanted = (said ?? "").Replace("-", "").Replace(" ", "");
                    foreach (var style in Enum.GetValues<LyricStyle>())
                        if (wanted.Equals(Piko.Core.Motion.Title(style).Replace("-", ""), StringComparison.OrdinalIgnoreCase))
                        {
                            ambient!.Choose(style);
                            return $"Ambient mode is open in the {Piko.Core.Motion.Title(style)} style.";
                        }
                    return "Ambient mode is open.";
                })]);
            wisp.Closed += (_, _) => wisp = null;
            wisp.Character = () => settings.Persona;
            wisp.Log = new ActionLog(data);
            wisp.Phrases = settings.Phrases;
            wisp.SavePhrases = settings.Save;
            wisp.Customize = Customize;
            wisp.FollowUp = FollowUp;
            wisp.Background = (goal, _) => jobs.Start(goal, (job, progress) => wisp!.Research(goal, progress, job.Stop.Token));
        }
    }

    /// Changes to Piko itself, asked for in words.
    string Customize(string change)
    {
        switch (change)
        {
            case "lyrics_on_desktop" or "lyrics_off_desktop": ambientSettings.DesktopLyrics = change.Contains("_on_"); ambientSettings.Save(); break;
            case "theme_doodle" or "theme_dark" or "theme_light":
                settings.Theme = Doodle.Theme = change == "theme_doodle" ? 0 : change == "theme_dark" ? 1 : 2;
                break;
            case "pill_on" or "pill_off": settings.Pill = change == "pill_on"; break;
            case "pet_on" or "pet_off": settings.ShowPet = change == "pet_on"; break;
            case "edge_light_on" or "edge_light_off": ambientSettings.EdgeLight = change == "edge_light_on"; ambientSettings.Save(); break;
            default: return "I don't know that change.";
        }
        settings.Save();
        Apply();
        return "Done.";
    }

    FileSystemWatcher? downloads;

    /// Browsers write to a temporary name and rename it when done, so a rename or a finished new file is the end.
    void WatchDownloads()
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        if (!settings.DownloadNotices || !Directory.Exists(folder) || Environment.GetEnvironmentVariable("PIKO_DATA_DIR") is { Length: > 0 })
        {
            downloads?.Dispose();
            downloads = null;
            return;
        }
        if (downloads is not null) return;
        var queue = DispatcherQueue.GetForCurrentThread();
        downloads = new FileSystemWatcher(folder);
        downloads.Renamed += (_, e) =>
        {
            if (Path.GetExtension(e.OldName)?.ToLowerInvariant() is not (".crdownload" or ".part" or ".tmp" or ".partial")) return;
            queue.TryEnqueue(() => island?.Notice($"Downloaded {e.Name}"));
        };
        downloads.EnableRaisingEvents = true;
    }

    /// Adds to the latest coding job; it runs once that one has finished.
    string FollowUp(string message)
    {
        if (jobs.All.FirstOrDefault() is not { } last || message.Length == 0) return "There is no agent job to add to.";
        MakeWisp();
        var folder = settings.AgentFolder;
        return jobs.Start($"{message} (follow-up)", async (job, progress) =>
        {
            while (!last.Done) await Task.Delay(1000, job.Stop.Token);
            var earlier = last.Result.Length > 1500 ? last.Result[^1500..] : last.Result;
            return await wisp!.Orchestrate($"Earlier job: {last.Goal}\nIts result: {earlier}\nNow: {message}", folder, progress, job.Stop.Token);
        });
    }

    async void CheckForUpdates()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        var found = await Piko.Core.Update.Check(http, typeof(App).Assembly.GetName().Version!);
        if (found is null) shell?.Notify("Piko", "Couldn't check for updates.");
        else if (found.Length == 0) shell?.Notify("Piko", "You have the newest version.");
        else await Install(found);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int MessageBoxW(nint window, string text, string title, uint flags);

    async Task Install(string tag)
    {
        // Yes / No, with No already chosen.
        if (MessageBoxW(0, $"Piko {tag} is available. Download its installer from GitHub and run it?", "Update Piko", 0x4 | 0x100 | 0x40000) != 6) return;
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        var file = Path.Combine(Path.GetTempPath(), $"Piko-setup-{Guid.NewGuid():N}.exe");
        if (!await Piko.Core.Update.Download(http, tag, file))
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Piko.Core.Update.Page) { UseShellExecute = true });
            return;
        }
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(file) { UseShellExecute = true });
        Quit();
    }

    void ShowSticky()
    {
        if (sticky is null)
        {
            sticky = new StickyWindow(store, id =>
            {
                ShowNotes(false);
                if (id is { } page) notes!.Select(page);
            });
            sticky.Closed += (_, _) => sticky = null;
        }
        sticky.Show();
    }

    void ShowNotes(bool fresh)
    {
        if (notes is null)
        {
            notes = new NotesWindow(store, vault, new PocketActions(ShowAmbient, ShowSettings, ShowWisp,
                index => { settings.Theme = Doodle.Theme = index; settings.Save(); }, Path.GetDirectoryName(vault.Attachments)!,
                () => routines.All().Select(r => ($"{r.Name} · {r.Hour:00}:{r.Minute:00}", r.Prompt)).ToList(),
                () => new ActionLog(data).All().Select(a => ((a.Ok ? "" : "Failed: ") + a.What, $"{a.Time.LocalDateTime:g} · {a.Detail}")).ToList(),
                words => { MakeWisp(); return wisp!.Reply(words); },
                () => { MakeWisp(); return wisp!.Learn(); }));
            notes.Closed += (_, _) => { notes = null; store.PruneEmptyNotes(); Sync(); };
        }
        if (fresh) notes.NewPage();
        notes.Show();
    }

    void Sync()
    {
        try
        {
            var before = Fingerprint();
            vault.Sync(store);
            if (before != Fingerprint()) notes?.Reload();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The folder may be busy (OneDrive, antivirus). The next tick tries again.
            System.Diagnostics.Debug.WriteLine(e);
        }
    }

    int Fingerprint() => store.Items.Aggregate(store.Items.Count, (h, i) => HashCode.Combine(h, i.Id, i.Text, i.Folder));

    string RemindedFile => Path.Combine(data, "windows-reminded.json");

    HashSet<Guid> LoadReminded()
    {
        try { return JsonSerializer.Deserialize<HashSet<Guid>>(File.ReadAllText(RemindedFile)) ?? []; }
        catch (Exception e) when (e is IOException or JsonException) { return []; }
    }

    /// Reminders and dated tasks, shown once each. Only while Piko is running.
    void Remind()
    {
        var now = DateTimeOffset.Now;
        var due = store.Items.Where(i => i.Kind == Kind.Reminder && !i.Done && i.Due <= now)
            .Select(i => (Id: i.Id, i.Text))
            .Concat(Tasks.Open(store.Items).Where(t => t.At <= now).Select(t => (Id: Due.Identifier(t.NoteId, t.Text, t.At!.Value), t.Text)))
            .Where(d => !reminded.Contains(d.Id)).ToList();
        if (due.Count == 0) return;
        Alert(string.Join("\n", due.Select(d => d.Text)), due.Count == 1 ? due[0].Id : null);
        foreach (var d in due) reminded.Add(d.Id);
        File.WriteAllText(RemindedFile, JsonSerializer.Serialize(reminded));
    }

    void Quit()
    {
        timer?.Stop();
        agentTimer?.Stop();
        notes?.Close();
        capture?.Close();
        ambient?.Close();
        preferences?.Close();
        pet?.Dispose();
        desktop?.Dispose();
        wallpaper?.Close();
        dock?.Close();
        sounds?.Dispose();
        sticky?.Close();
        beside?.Close();
        talkKeys?.Dispose();
        handsFree?.Dispose();
        island?.Close();
        wisp?.Close();
        Sync();
        shell?.Dispose();
        Exit();
    }
}
