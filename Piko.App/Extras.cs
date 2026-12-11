using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Media.Capture;
using Windows.Media.MediaProperties;
using Windows.Storage;

namespace Piko.App;

/// Records your own microphone during a call. It does not capture the other people.
static class CallRecorder
{
    static MediaCapture? capture;
    public static bool Recording => capture is not null;

    static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Piko Context", "Recordings");

    /// Returns what to tell the person.
    public static async Task<string> Start()
    {
        if (capture is not null) return "Already recording";
        var made = new MediaCapture();
        try
        {
            await made.InitializeAsync(new MediaCaptureInitializationSettings { StreamingCaptureMode = StreamingCaptureMode.Audio });
            Directory.CreateDirectory(Folder);
            var folder = await StorageFolder.GetFolderFromPathAsync(Folder);
            var file = await folder.CreateFileAsync($"Call {DateTime.Now:yyyy-MM-dd HH.mm}.m4a", CreationCollisionOption.GenerateUniqueName);
            await made.StartRecordToStorageFileAsync(MediaEncodingProfile.CreateM4a(AudioEncodingQuality.Auto), file);
            capture = made;
            return "Recording your mic. Tell the others.";
        }
        catch (Exception)
        {
            made.Dispose();
            return "Windows wouldn't record. Check microphone privacy.";
        }
    }

    public static async Task<string> Stop()
    {
        if (capture is not { } made) return "";
        capture = null;
        try { await made.StopRecordAsync(); }
        catch (Exception e) { System.Diagnostics.Debug.WriteLine(e); }
        made.Dispose();
        return "Saved in Piko Context, Recordings";
    }
}

/// Shown once, the first time Piko runs: where everything is.
sealed class WelcomeWindow : Window
{
    public WelcomeWindow(Action settings)
    {
        Title = "Welcome to Piko";
        var panel = new StackPanel { Padding = new Thickness(28), Spacing = 10, Background = Doodle.Background, RequestedTheme = Doodle.Mode };
        TextBlock Line(string text, double size = 14, bool soft = false) => new()
        {
            Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, Foreground = soft ? Doodle.Soft : Doodle.Ink,
        };
        panel.Children.Add(Line("Hi, I'm Wisp.", 28));
        panel.Children.Add(Line("Piko lives at the top of your screen and in the tray by the clock."));
        foreach (var (keys, what) in new[]
        {
            ("Ctrl+Alt+P", "save a note, link or reminder"), ("Ctrl+Alt+Space", "ask Wisp"), ("Hold Ctrl+Alt+V", "talk to Wisp"),
            ("Ctrl+Alt+N", "sticky note"), ("Ctrl+Alt+O", "new page"),
        })
            panel.Children.Add(Line($"{keys}  —  {what}"));
        panel.Children.Add(Line("Wisp needs a model: paste an API key in its window, or run Ollama on this PC. Wisp asks before it sends, clicks or changes anything.", 12, true));
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        var open = new Button { Content = "Open settings" };
        open.Click += (_, _) => { settings(); Close(); };
        var done = new Button { Content = "Start using Piko" };
        done.Click += (_, _) => Close();
        row.Children.Add(open);
        row.Children.Add(done);
        panel.Children.Add(row);
        Content = panel;
        Frost.Over(this, panel);
        this.Size(520, 470);
    }
}
