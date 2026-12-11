using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Win32;
using Piko.Core;

namespace Piko.App;

sealed class AppSettings
{
    public bool ShowPet { get; set; } = true;
    public bool ShowIsland { get; set; } = true;
    /// A floating capsule instead of a notch.
    public bool Pill { get; set; }
    public bool FollowScreen { get; set; }
    public bool ClipHistory { get; set; } = true;
    /// Idle minutes before ambient mode starts by itself; 0 is never.
    /// Where coding agents may work. Empty until the person chooses.
    public string AgentFolder { get; set; } = "";
    public int Theme { get; set; }
    /// 0 is off.
    public int Sounds { get; set; }
    public int Persona { get; set; }
    /// Off by default: on many keyboards Ctrl+Alt is AltGr.
    public bool TalkOnCtrlAlt { get; set; }
    public bool HandsFree { get; set; }
    public bool OfferHelp { get; set; }
    public bool Speaks { get; set; } = true;
    public bool DownloadNotices { get; set; } = true;
    public bool VolumeNotices { get; set; }
    public bool WispBeside { get; set; }
    public bool Lite { get; set; }
    public bool DeskTodo { get; set; }
    public bool DeskMusic { get; set; }
    public bool DeskClock { get; set; }
    public bool Dock { get; set; }
    /// A video to play behind the desktop icons; empty for none.
    public string Wallpaper { get; set; } = "";
    public int IslandFont { get; set; }
    public int IslandSkin { get; set; }
    public double RestWidth { get; set; } = 1;
    public double HoverWidth { get; set; } = 1;
    public double NoticeWidth { get; set; } = 1;
    public string CalendarFeed { get; set; } = "";
    public string OwnTitle { get; set; } = "";
    public string OwnText { get; set; } = "";
    public string OwnLink { get; set; } = "";
    public string OwnDate { get; set; } = "";
    public Dictionary<string, List<string>> Phrases { get; set; } = [];
    public List<string> Widgets { get; set; } = [.. Piko.Core.Widgets.Standard];
    /// Addresses or programs for the Quick access widget.
    public List<string> Quick { get; set; } = [];
    /// Only sent to the weather service, and only if filled in.
    public string City { get; set; } = "";
    public int SaverMinutes { get; set; } = 3;
    string file = "";

    public static AppSettings Load(string folder)
    {
        var path = Path.Combine(folder, "windows-settings.json");
        AppSettings? read = null;
        try { if (File.Exists(path)) read = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path)); }
        catch (Exception e) when (e is IOException or JsonException) { }
        read ??= new();
        read.file = path;
        return read;
    }

    public void Save() => File.WriteAllText(file, JsonSerializer.Serialize(this));
}

/// What the settings window asks the rest of the app to do.
sealed record SettingsActions(Action<PetState> Mood, Func<int> Streak, Action HearIt, Action ClearActions, Action ForgetAll,
    Func<string, Task> Export, Action Welcome, Action DeleteAll, Action ClearPlayed, Action StartSaver, Func<bool> Digest, Action<bool> SetDigest,
    Func<List<Piko.Assistant.Coder>> Agents, Action<List<Piko.Assistant.Coder>> SaveAgents);

/// Only settings that do something.
sealed class SettingsWindow : Window
{
    const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";

    static bool StartsWithWindows
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(Run);
            return key?.GetValue("Piko") is not null;
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(Run);
            if (value) key.SetValue("Piko", $"\"{Environment.ProcessPath}\"");
            else key.DeleteValue("Piko", false);
        }
    }

    public SettingsWindow(AppSettings app, AmbientSettings ambient, Action applied, Func<bool> claudeConnected, Action toggleClaude, SettingsActions act)
    {
        Title = "Piko settings";
        // Sections down the side, one shown at a time.
        var sections = new ListView { Padding = new Thickness(6, 12, 6, 12) };
        var pages = new List<StackPanel>();
        StackPanel panel = null!;
        void Head(string text)
        {
            panel = new StackPanel { Padding = new Thickness(24, 16, 24, 24), Spacing = 10 };
            panel.Children.Add(new TextBlock { Text = text, FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.Bold });
            pages.Add(panel);
            sections.Items.Add(text);
        }
        void Switch(string title, bool on, Action<bool> set)
        {
            var toggle = new ToggleSwitch { Header = title, IsOn = on };
            toggle.Toggled += (_, _) => set(toggle.IsOn);
            panel.Children.Add(toggle);
        }
        void Slide(string title, double value, double low, double high, Action<double> set)
        {
            var slider = new Slider { Header = title, Minimum = low, Maximum = high, Value = value, StepFrequency = 0.5 };
            slider.ValueChanged += (_, e) => set(e.NewValue);
            panel.Children.Add(slider);
        }

        Head("Look");
        var theme = new ComboBox { Header = "Theme for the pocket and Wisp (applies when reopened)", MinWidth = 200 };
        foreach (var name in Doodle.Names) theme.Items.Add(name);
        theme.SelectedIndex = Math.Clamp(app.Theme, 0, 2);
        theme.SelectionChanged += (_, _) => { app.Theme = Doodle.Theme = theme.SelectedIndex; app.Save(); };
        panel.Children.Add(theme);

        var sounds = new ComboBox { Header = "Typing and click sounds", MinWidth = 200 };
        foreach (var pack in Enum.GetValues<SoundPack>()) sounds.Items.Add(pack.ToString());
        sounds.SelectedIndex = Math.Clamp(app.Sounds, 0, sounds.Items.Count - 1);
        sounds.SelectionChanged += (_, _) => { app.Sounds = sounds.SelectedIndex; app.Save(); applied(); };
        panel.Children.Add(sounds);

        Head("Wisp");
        var character = new ComboBox { Header = "Character", MinWidth = 200 };
        foreach (var persona in Persona.All) character.Items.Add(persona.Name);
        character.SelectedIndex = Math.Clamp(app.Persona, 0, Persona.All.Length - 1);
        character.SelectionChanged += (_, _) => { app.Persona = character.SelectedIndex; app.Save(); applied(); };
        panel.Children.Add(character);
        Button Press(string title, Action run)
        {
            var button = new Button { Content = title };
            button.Click += (_, _) => run();
            panel.Children.Add(button);
            return button;
        }
        async void Sure(string title, string detail, string yes, Action run)
        {
            var dialog = new ContentDialog
            {
                XamlRoot = Content.XamlRoot, Title = title, Content = detail, PrimaryButtonText = yes, CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close,
            };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary) run();
        }
        Press("Hear it", act.HearIt);
        Press("Clear what Wisp did", () => Sure("Clear the list of what Wisp did?", "This cannot be undone.", "Clear", act.ClearActions));
        Press("Forget everything", () => Sure("Forget everything Wisp remembers about you?", "The memories move to the pocket's trash.", "Forget", act.ForgetAll));
        Switch("Evening digest at 9 pm: sends calendar, recent mail and tasks to your AI service", act.Digest(), act.SetDigest);
        Switch("A little Wisp stays beside the mouse", app.WispBeside, v => { app.WispBeside = v; app.Save(); applied(); });
        Switch("Lite mode: no pet, desktop lyrics, listening or offers", app.Lite, v => { app.Lite = v; app.Save(); applied(); });
        Switch("Wisp answers out loud", app.Speaks, v => { app.Speaks = v; app.Save(); applied(); });
        Switch("Talk by holding Ctrl+Alt", app.TalkOnCtrlAlt, v => { app.TalkOnCtrlAlt = v; app.Save(); applied(); });
        Switch("Hands-free: say “Hey Wisp” (keeps the microphone listening)", app.HandsFree, v => { app.HandsFree = v; app.Save(); applied(); });
        Switch("Offer help when I copy an error or a long text", app.OfferHelp, v => { app.OfferHelp = v; app.Save(); applied(); });

        Head("Pet");
        panel.Children.Add(new TextBlock { Text = act.Streak() == 1 ? "Task streak: 1 day" : $"Task streak: {act.Streak()} days" });
        panel.Children.Add(new TextBlock { Text = "Try a mood" });
        foreach (var mood in Enum.GetValues<PetState>()) Press(mood.ToString(), () => act.Mood(mood));

        Head("On screen");
        Switch("Wisp on the desktop", app.ShowPet, v => { app.ShowPet = v; app.Save(); applied(); });
        Switch("Island at the top", app.ShowIsland, v => { app.ShowIsland = v; app.Save(); applied(); });
        Switch("Island follows the screen you're on", app.FollowScreen, v => { app.FollowScreen = v; app.Save(); applied(); });
        Switch("Tell me when a download finishes", app.DownloadNotices, v => { app.DownloadNotices = v; app.Save(); applied(); });
        Switch("Show the volume when it changes", app.VolumeNotices, v => { app.VolumeNotices = v; app.Save(); applied(); });
        Switch("Floating pill shape", app.Pill, v => { app.Pill = v; app.Save(); applied(); });
        Switch("Keep what I copy (passwords from password managers are skipped)", app.ClipHistory, v => { app.ClipHistory = v; app.Save(); });
        // A test run never touches the real startup list.
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PIKO_DATA_DIR")))
            Switch("Start Piko when Windows starts", StartsWithWindows, v => StartsWithWindows = v);

        int[] waits = [0, 1, 3, 5, 10];
        var saver = new ComboBox { Header = "Screen saver (ambient mode when idle)", MinWidth = 200 };
        foreach (var m in waits) saver.Items.Add(m == 0 ? "Never" : $"After {m} min");
        saver.SelectedIndex = Math.Max(0, Array.IndexOf(waits, app.SaverMinutes));
        saver.SelectionChanged += (_, _) => { app.SaverMinutes = waits[saver.SelectedIndex]; app.Save(); };
        panel.Children.Add(saver);

        Switch("Keep the screen on while it shows", ambient.KeepAwake, v => { ambient.KeepAwake = v; ambient.Save(); });
        Press("Start now", act.StartSaver);

        Head("Desktop");
        Switch("To-do card on the desktop", app.DeskTodo, v => { app.DeskTodo = v; app.Save(); applied(); });
        Switch("Music card on the desktop", app.DeskMusic, v => { app.DeskMusic = v; app.Save(); applied(); });
        Switch("Clock card on the desktop", app.DeskClock, v => { app.DeskClock = v; app.Save(); applied(); });
        Switch("Dock on the right edge (your taskbar stays as it is)", app.Dock, v => { app.Dock = v; app.Save(); applied(); });
        Press("Choose a live wallpaper video…", async () =>
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker();
            foreach (var kind in new[] { ".mp4", ".m4v", ".mov", ".wmv" }) picker.FileTypeFilter.Add(kind);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            if (await picker.PickSingleFileAsync() is not { } video) return;
            app.Wallpaper = video.Path;
            app.Save();
            applied();
        });
        Press("Stop the live wallpaper", () => { app.Wallpaper = ""; app.Save(); applied(); });

        Head("Screen edge light");
        Switch("Edge light", ambient.EdgeLight, v => { ambient.EdgeLight = v; ambient.Save(); });
        var colour = new ComboBox { Header = "Colour", MinWidth = 200 };
        foreach (var c in Enum.GetValues<LightColour>()) colour.Items.Add(c == LightColour.Song ? "Match the song" : c.ToString());
        colour.SelectedIndex = (int)ambient.Light;
        colour.SelectionChanged += (_, _) => { ambient.Light = (LightColour)colour.SelectedIndex; ambient.Save(); };
        panel.Children.Add(colour);
        Slide("Thickness", ambient.LightWidth, 2, 16, v => { ambient.LightWidth = v; ambient.Save(); });
        Slide("Movement", ambient.LightSpeed, 0, 3, v => { ambient.LightSpeed = v; ambient.Save(); });

        Head("Island look");
        void Choose(string header, string[] names, int chosen, Action<int> set)
        {
            var box = new ComboBox { Header = header, MinWidth = 200 };
            foreach (var name in names) box.Items.Add(name);
            box.SelectedIndex = Math.Clamp(chosen, 0, names.Length - 1);
            box.SelectionChanged += (_, _) => { set(box.SelectedIndex); app.Save(); applied(); };
            panel.Children.Add(box);
        }
        void Width(string header, double value, Action<double> set)
        {
            var slider = new Slider { Header = header, Minimum = 80, Maximum = 160, StepFrequency = 5, Value = value * 100 };
            slider.ValueChanged += (_, e) => { set(e.NewValue / 100); app.Save(); applied(); };
            panel.Children.Add(slider);
        }
        Choose("Glass", ["Smoked glass", "Album art glass", "Wallpaper glass"], app.IslandSkin, v => app.IslandSkin = v);
        Choose("Font", ["Rounded", "Standard", "Serif", "Mono"], app.IslandFont, v => app.IslandFont = v);
        Width("Width when resting (%)", app.RestWidth, v => app.RestWidth = v);
        Width("Width under the pointer (%)", app.HoverWidth, v => app.HoverWidth = v);
        Width("Width of messages (%)", app.NoticeWidth, v => app.NoticeWidth = v);
        void Field(string header, string value, Action<string> set)
        {
            var box = new TextBox { Header = header, Text = value };
            box.LostFocus += (_, _) => { set(box.Text.Trim()); app.Save(); applied(); };
            panel.Children.Add(box);
        }
        Field("Calendar feed address (your calendar's secret .ics link)", app.CalendarFeed, v => app.CalendarFeed = v);
        Field("My widget: title", app.OwnTitle, v => app.OwnTitle = v);
        Field("My widget: text", app.OwnText, v => app.OwnText = v);
        Field("My widget: link or program to open", app.OwnLink, v => app.OwnLink = v);
        Field("My widget: count down to (yyyy-mm-dd)", app.OwnDate, v => app.OwnDate = v);

        Head("Island widgets");
        foreach (var (id, title) in Piko.Core.Widgets.All)
        {
            var box = new CheckBox { Content = title, IsChecked = app.Widgets.Contains(id), MinHeight = 24 };
            box.Click += (_, _) =>
            {
                app.Widgets.Remove(id);
                if (box.IsChecked == true) app.Widgets.Add(id);
                app.Save();
            };
            panel.Children.Add(box);
        }
        var quick = new TextBox { Header = "Quick access (one address or program per line)", AcceptsReturn = true, Height = 90, Text = string.Join("\r", app.Quick) };
        quick.LostFocus += (_, _) => { app.Quick = quick.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(); app.Save(); };
        panel.Children.Add(quick);
        var city = new TextBox { Header = "City for the weather widget (sent to open-meteo.com)", Text = app.City };
        city.LostFocus += (_, _) => { app.City = city.Text.Trim(); app.Save(); };
        panel.Children.Add(city);

        Head("Lyrics");
        Switch("Lyrics on the desktop", ambient.DesktopLyrics, v => { ambient.DesktopLyrics = v; ambient.Save(); applied(); });
        var offset = new Slider { Header = "Timing (seconds earlier or later)", Minimum = -5, Maximum = 5, StepFrequency = 0.25, Value = ambient.LyricOffset };
        offset.ValueChanged += (_, e) => { ambient.LyricOffset = e.NewValue; ambient.Save(); };
        panel.Children.Add(offset);
        var behind = new ComboBox { Header = "Behind ambient mode", MinWidth = 200 };
        foreach (var name in new[] { "My wallpaper", "My picture", "Album art", "See-through (frosted)" }) behind.Items.Add(name);
        behind.SelectedIndex = (int)ambient.Backdrop;
        behind.SelectionChanged += (_, _) => { ambient.Backdrop = (Behind)behind.SelectedIndex; ambient.Save(); };
        panel.Children.Add(behind);
        var choose = new Button { Content = "Choose my picture…" };
        choose.Click += async (_, _) =>
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker();
            foreach (var kind in new[] { ".jpg", ".jpeg", ".png", ".bmp" }) picker.FileTypeFilter.Add(kind);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            if (await picker.PickSingleFileAsync() is not { } file) return;
            ambient.PicturePath = file.Path;
            ambient.Save();
            behind.SelectedIndex = (int)Behind.Picture;
        };
        panel.Children.Add(choose);
        var blur = new Slider { Header = "Blur the picture", Minimum = 0, Maximum = 40, Value = ambient.PictureBlur };
        blur.ValueChanged += (_, e) => { ambient.PictureBlur = e.NewValue; ambient.Save(); };
        panel.Children.Add(blur);
        Switch("Desktop lyrics on every screen (applies when switched on again)", ambient.AllScreens, v => { ambient.AllScreens = v; ambient.Save(); applied(); });
        Switch("Wisp sings along above the pet", ambient.SingAlong, v => { ambient.SingAlong = v; ambient.Save(); });

        Press("Clear listening history", () => Sure("Clear listening history?", "This cannot be undone.", "Clear", act.ClearPlayed));

        Head("Agents");
        var agents = act.Agents();
        var list = new StackPanel { Spacing = 6 };
        void Listed()
        {
            list.Children.Clear();
            foreach (var agent in agents.ToList())
            {
                var remove = new Button { Content = $"Remove {agent.Name}" };
                remove.Click += (_, _) => { agents.Remove(agent); act.SaveAgents(agents); Listed(); };
                list.Children.Add(remove);
            }
        }
        Listed();
        panel.Children.Add(new TextBlock { Text = "Add your own coding agent. It gets the task on standard input and runs only after you allow the plan.", TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(list);
        TextBox Ask(string header)
        {
            var box = new TextBox { Header = header };
            panel.Children.Add(box);
            return box;
        }
        var called = Ask("Name");
        var program = Ask("Program (name on PATH, or full path)");
        var arguments = Ask("Arguments");
        var good = Ask("What is it good at?");
        Press("Add agent", () =>
        {
            if (called.Text.Trim().Length == 0 || program.Text.Trim().Length == 0) return;
            var id = "own-" + (agents.Count + 1) + "-" + new string(called.Text.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
            agents.Add(new(id, called.Text.Trim(), arguments.Text.Trim(), good.Text.Trim(), program.Text.Trim()));
            act.SaveAgents(agents);
            called.Text = program.Text = arguments.Text = good.Text = "";
            Listed();
        });

        Head("Your data");
        Press("Export as Markdown and JSON…", async () =>
        {
            var picker = new Windows.Storage.Pickers.FolderPicker();
            picker.FileTypeFilter.Add("*");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            if (await picker.PickSingleFolderAsync() is { } folder) await act.Export(folder.Path);
        });
        Press("Show the welcome tour", act.Welcome);
        Press("Delete all data…", () => Sure("Delete all your pages, tasks and reminders?",
            "This also empties the trash and removes the copies in Documents\\Piko Notes. It cannot be undone.", "Delete everything", act.DeleteAll));

        Head("About");
        panel.Children.Add(new TextBlock { Text = $"Piko {typeof(SettingsWindow).Assembly.GetName().Version?.ToString(3)} beta" });
        Press("Open the data folder (holds crash.log)", () => System.Diagnostics.Process.Start("explorer.exe",
            $"\"{(Environment.GetEnvironmentVariable("PIKO_DATA_DIR") is { Length: > 0 } test ? test : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Piko", "PocketPet"))}\""));

        Head("Claude Code");
        var claude = new Button();
        void Label() => claude.Content = claudeConnected() ? "Disconnect" : "Connect approvals";
        claude.Click += (_, _) => { toggleClaude(); Label(); };
        Label();
        panel.Children.Add(claude);

        var shown = new ScrollViewer();
        sections.SelectionChanged += (_, _) =>
        {
            shown.Content = pages[Math.Max(0, sections.SelectedIndex)];
            shown.ChangeView(null, 0, null, true);
        };
        sections.SelectedIndex = 0;
        var layout = new Grid();
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        layout.Children.Add(sections);
        Grid.SetColumn(shown, 1);
        layout.Children.Add(shown);
        Content = layout;
        Frost.Over(this);
        this.Size(720, 600);
    }
}
