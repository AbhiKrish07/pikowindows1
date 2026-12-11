using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Piko.Core;
using Windows.Media.SpeechRecognition;

namespace Piko.App;

/// Push to talk on Ctrl+Alt alone: hold both, with no other key, to talk; let go to send.
sealed class TalkKeys : IDisposable
{
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    static bool Down(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;
    public static bool Both => Down(0x11) && Down(0x12);

    static bool Other()
    {
        // Everything but the mouse buttons and the modifiers themselves.
        for (var key = 0x07; key < 0xFF; key++)
            if (key is not (0x10 or 0x11 or 0x12 or (>= 0xA0 and <= 0xA5) or 0x5B or 0x5C) && Down(key)) return true;
        return false;
    }

    readonly DispatcherQueueTimer timer;
    DateTime since = DateTime.MaxValue;
    bool spent;

    public TalkKeys(DispatcherQueue queue, Action talk)
    {
        timer = queue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(80);
        timer.Tick += (_, _) =>
        {
            if (!Both) { since = DateTime.MaxValue; spent = false; return; }
            if (spent) return;
            if (Other()) { spent = true; return; }
            if (since == DateTime.MaxValue) since = DateTime.UtcNow;
            else if (DateTime.UtcNow - since > TimeSpan.FromMilliseconds(450)) { spent = true; talk(); }
        };
        timer.Start();
    }

    public void Dispose() => timer.Stop();
}

/// "Hey Wisp": keeps the microphone listening, only while switched on.
sealed class HandsFree : IDisposable
{
    readonly WakeDetector wake = new();
    readonly DispatcherQueueTimer timer;
    readonly Action<string> heard;
    SpeechRecognizer? recognizer;
    string transcript = "";
    bool disposed, starting;

    public HandsFree(DispatcherQueue queue, Action<string> woke, Action<string> command)
    {
        heard = woke;
        timer = queue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(300);
        timer.Tick += async (_, _) =>
        {
            if (recognizer is null) { await Start(); return; }
            bool first;
            lock (wake) first = wake.Feed(transcript, DateTime.UtcNow);
            if (first) heard("Yes?");
            string? said;
            lock (wake) said = wake.Finished(DateTime.UtcNow);
            if (said is null) return;
            transcript = "";
            command(said);
        };
        timer.Start();
    }

    async Task Start()
    {
        if (starting || disposed) return;
        starting = true;
        try
        {
            var made = new SpeechRecognizer();
            await made.CompileConstraintsAsync();
            made.HypothesisGenerated += (_, e) => transcript = e.Hypothesis.Text;
            made.ContinuousRecognitionSession.ResultGenerated += (_, e) => transcript = e.Result.Text;
            // Windows ends a session after a quiet stretch; the timer starts another.
            made.ContinuousRecognitionSession.Completed += (_, _) => { if (recognizer == made) recognizer = null; made.Dispose(); };
            await made.ContinuousRecognitionSession.StartAsync();
            if (disposed) made.Dispose();
            else recognizer = made;
        }
        catch (Exception e)
        {
            System.Diagnostics.Debug.WriteLine(e);
            timer.Stop(); // speech is switched off in Windows
            heard("Hands-free can't listen. Check Windows speech and microphone privacy.");
        }
        starting = false;
    }

    public void Dispose()
    {
        disposed = true;
        timer.Stop();
        recognizer?.Dispose();
        recognizer = null;
    }
}

/// Circle to ask: draw round anything on screen and Wisp looks at just that part.
sealed class CircleWindow : Window
{
    public CircleWindow(byte[] picture, Func<int, int, int, int, Task> chosen)
    {
        Title = "Circle to ask";
        var canvas = new Canvas();
        var shade = new Grid { Background = new SolidColorBrush(Windows.UI.Color.FromArgb(70, 0, 0, 0)) };
        var image = new Image { Stretch = Stretch.Fill };
        var root = new Grid();
        root.Children.Add(image);
        root.Children.Add(shade);
        var box = new Border { BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0x52, 0xE5, 0xFF)), BorderThickness = new Thickness(4), CornerRadius = new CornerRadius(14), Visibility = Visibility.Collapsed };
        canvas.Children.Add(box);
        canvas.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));
        root.Children.Add(canvas);
        var hint = new TextBlock { Text = "Drag around what you want to ask about · Esc to cancel", FontSize = 18, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 255, 255)), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 60, 0, 0), VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false };
        root.Children.Add(hint);
        Content = root;
        AppWindow.SetPresenter(Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen);
        root.Loaded += async (_, _) =>
        {
            var source = new BitmapImage();
            using var stream = new MemoryStream(picture);
            await source.SetSourceAsync(stream.AsRandomAccessStream());
            image.Source = source;
            root.Focus(FocusState.Programmatic);
        };
        root.IsTabStop = true;
        root.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Escape) Close(); };
        Windows.Foundation.Point? from = null;
        canvas.PointerPressed += (_, e) => { from = e.GetCurrentPoint(canvas).Position; box.Visibility = Visibility.Visible; canvas.CapturePointer(e.Pointer); };
        canvas.PointerMoved += (_, e) =>
        {
            if (from is not { } a) return;
            var b = e.GetCurrentPoint(canvas).Position;
            Canvas.SetLeft(box, Math.Min(a.X, b.X));
            Canvas.SetTop(box, Math.Min(a.Y, b.Y));
            box.Width = Math.Abs(a.X - b.X);
            box.Height = Math.Abs(a.Y - b.Y);
        };
        canvas.PointerReleased += async (_, e) =>
        {
            if (from is not { } a) return;
            from = null;
            var b = e.GetCurrentPoint(canvas).Position;
            var scale = root.XamlRoot.RasterizationScale;
            int x = (int)(Math.Min(a.X, b.X) * scale), y = (int)(Math.Min(a.Y, b.Y) * scale), w = (int)(Math.Abs(a.X - b.X) * scale), h = (int)(Math.Abs(a.Y - b.Y) * scale);
            Close();
            if (w > 12 && h > 12) await chosen(x, y, w, h);
        };
    }
}
