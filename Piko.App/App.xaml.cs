using System.Text.Json;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Piko.Core;

namespace Piko.App;

public partial class App : Application
{
    Mutex? single;
    Shell? shell;
    CaptureWindow? capture;
    NotesWindow? notes;
    WispWindow? wisp;
    IslandWindow? island;
    AmbientWindow? ambient;
    NowPlaying media = null!;
    AmbientSettings ambientSettings = null!;
    Store store = null!;
    Vault vault = null!;
    string data = "";
    HashSet<Guid> reminded = [];
    DispatcherQueueTimer? timer;

    public App() => InitializeComponent();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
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
                ("Ambient Mode", ShowAmbient),
                ("Ask Wisp…\tCtrl+Alt+Space", ShowWisp),
                ("New note\tCtrl+Alt+O", () => ShowNotes(true)),
                ("Quit Piko", Quit),
            ], () => ShowNotes(false));
            var taken = new List<string>();
            if (!shell.Hotkey('P', ShowCapture)) taken.Add("Ctrl+Alt+P");
            if (!shell.Hotkey('O', () => ShowNotes(true))) taken.Add("Ctrl+Alt+O");
            if (!shell.Hotkey(' ', ShowWisp)) taken.Add("Ctrl+Alt+Space");
            if (taken.Count > 0) shell.Notify("Shortcut in use", $"Another app has {string.Join(" and ", taken)}. Use the Piko icon instead.");
            if (store.LastError is { } error) shell.Notify("Piko", error);

            var queue = DispatcherQueue.GetForCurrentThread();
            ambientSettings = AmbientSettings.Load(data);
            media = new NowPlaying(new LyricsLoader(new HttpClient(), data));
            if (Environment.GetCommandLineArgs().Contains("--shots") && !string.IsNullOrEmpty(test)) { Shots(); return; }
            island = new IslandWindow(media, () => store.Items.Count, NextReminder);
            island.Activate();
            if (!smoke) media.Start(queue);

            timer = queue.CreateTimer();
            timer.Interval = TimeSpan.FromSeconds(5);
            timer.Tick += (_, _) => { Sync(); Remind(); };
            timer.Start();

            if (smoke) Smoke();
        }
        catch (Exception e) when (smoke)
        {
            File.WriteAllText(Path.Combine(data, "smoke.txt"), e.ToString());
            Environment.Exit(1);
        }
    }

    /// Opens every window and saves through the real code paths, then leaves.
    void Smoke()
    {
        ShowCapture();
        capture!.Save("remember that the smoke test ran");
        ShowNotes(true);
        ShowWisp();
        ShowAmbient();
        island!.SetMode(IslandMode.Peek);
        var ok = store.Items.Any(i => i.Kind == Kind.Memory) && File.Exists(Path.Combine(data, "pocket.json"));
        File.WriteAllText(Path.Combine(data, "smoke.txt"), ok ? "ok" : "the captured memory was not saved");
        shell!.Dispose();
        Environment.Exit(ok ? 0 : 1);
    }

    void ShowCapture()
    {
        if (capture is null)
        {
            capture = new CaptureWindow(store);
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
            ambient.Closed += (_, _) => ambient = null;
        }
        ambient.Show();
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
            island.Activate();
            await Hold("island-empty");
            store.Add(new Item(Kind.Reminder, "Badminton practice", DateTimeOffset.Now.AddHours(2)));
            await media.Demo();
            await Hold("island-closed");
            island.SetMode(IslandMode.Peek);
            await Hold("island-peek");
            island.SetMode(IslandMode.Closed);
            ShowAmbient();
            foreach (var style in Enum.GetValues<LyricStyle>())
            {
                ambient!.Choose(style, save: false);
                await Hold($"ambient-{style.ToString().ToLowerInvariant()}");
            }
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
        if (wisp is null)
        {
            wisp = new WispWindow(store);
            wisp.Closed += (_, _) => wisp = null;
        }
        wisp.Show();
    }

    void ShowNotes(bool fresh)
    {
        if (notes is null)
        {
            notes = new NotesWindow(store);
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
        shell?.Notify("Reminder", string.Join("\n", due.Select(d => d.Text)));
        foreach (var d in due) reminded.Add(d.Id);
        File.WriteAllText(RemindedFile, JsonSerializer.Serialize(reminded));
    }

    void Quit()
    {
        timer?.Stop();
        notes?.Close();
        capture?.Close();
        ambient?.Close();
        island?.Close();
        wisp?.Close();
        Sync();
        shell?.Dispose();
        Exit();
    }
}
