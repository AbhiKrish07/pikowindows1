using System.Runtime.InteropServices;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Streams;

namespace Piko.App;

/// The screen stays on while ambient mode shows, if asked.
static class Awake
{
    [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint flags);
    public static void Keep(bool on) => SetThreadExecutionState(on ? 0x80000003 : 0x80000000);
}

/// The song and the line being sung as a picture. Port of the Mac's lyric card.
static class LyricCard
{
    /// Returns where it was saved.
    public static async Task<string> Save(NowPlaying media, double offset)
    {
        var line = media.Lyrics.State == Piko.Core.LyricsState.Synced && media.Lyrics.Song.Line(media.Elapsed + offset) is { } at
            ? media.Lyrics.Song.Lines[at].Text : media.Title;
        var device = CanvasDevice.GetSharedDevice();
        using var card = new CanvasRenderTarget(device, 1080, 1350, 96);
        CanvasBitmap? cover = null;
        if (media.CoverBytes is { } bytes)
        {
            using var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(bytes);
                await writer.StoreAsync();
            }
            cover = await CanvasBitmap.LoadAsync(device, stream);
        }
        using (var s = card.CreateDrawingSession())
        {
            s.Clear(Draw.Rgb(0x15131C));
            if (cover is not null) s.DrawImage(cover, new Windows.Foundation.Rect(190, 130, 700, 700), cover.Bounds);
            using var big = Draw.Font(58, 700);
            big.WordWrapping = CanvasWordWrapping.WholeWord;
            big.HorizontalAlignment = CanvasHorizontalAlignment.Center;
            big.VerticalAlignment = CanvasVerticalAlignment.Center;
            s.DrawText(line, new Windows.Foundation.Rect(90, 860, 900, 310), Draw.White(1), big);
            using var small = Draw.Font(30, 500);
            small.HorizontalAlignment = CanvasHorizontalAlignment.Center;
            s.DrawText($"{media.Title} · {media.Artist}", new Windows.Foundation.Rect(90, 1220, 900, 50), Draw.White(0.6), small);
        }
        cover?.Dispose();
        var name = $"Piko lyric - {string.Concat(media.Title.Split(Path.GetInvalidFileNameChars()))}.png";
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), name);
        await card.SaveAsync(path, CanvasBitmapFileFormat.Png);
        var data = new DataPackage();
        data.SetBitmap(RandomAccessStreamReference.CreateFromFile(await Windows.Storage.StorageFile.GetFileFromPathAsync(path)));
        Clipboard.SetContent(data);
        return path;
    }
}

/// Feedback is a GitHub issue. The words go on the clipboard, never into the address.
sealed class FeedbackWindow : Window
{
    public FeedbackWindow(Func<string> did, Func<string> crashes)
    {
        Title = "Send feedback";
        var panel = new StackPanel { Padding = new Thickness(20), Spacing = 10 };
        var words = new TextBox { PlaceholderText = "What happened, or what would you like?", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 180 };
        var include = new CheckBox { Content = "Include what Wisp recently did (read it before you post)" };
        var logs = new CheckBox { Content = "Include the crash log (read it before you post)" };
        var send = new Button { Content = "Copy and open GitHub" };
        send.Click += (_, _) =>
        {
            var data = new DataPackage();
            data.SetText($"{words.Text}\r\n\r\nPiko {typeof(FeedbackWindow).Assembly.GetName().Version?.ToString(3)} beta · Windows {Environment.OSVersion.Version}"
                + (include.IsChecked == true ? "\r\n\r\nWhat Wisp did:\r\n" + did() : "")
                + (logs.IsChecked == true ? "\r\n\r\nCrash log:\r\n" + crashes() : ""));
            Clipboard.SetContent(data);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://github.com/AbhiKrish07/pikowindows1/issues/new") { UseShellExecute = true });
            Close();
        };
        panel.Children.Add(words);
        panel.Children.Add(include);
        panel.Children.Add(logs);
        panel.Children.Add(new TextBlock { Text = "Issues are public. Paste with Ctrl+V on the page that opens.", TextWrapping = TextWrapping.Wrap, Opacity = 0.7 });
        panel.Children.Add(send);
        Content = panel;
        Frost.Over(this);
        this.Size(460, 460);
    }
}
