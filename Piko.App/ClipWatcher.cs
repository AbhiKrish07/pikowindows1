using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Piko.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Piko.App;

/// Looks once a second for a new copy. Anything an app marks as private is never read.
sealed class ClipWatcher
{
    [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterClipboardFormatW(string name);
    [DllImport("user32.dll")] static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll")] static extern bool OpenClipboard(nint owner);
    [DllImport("user32.dll")] static extern nint GetClipboardData(uint format);
    [DllImport("user32.dll")] static extern bool CloseClipboard();
    [DllImport("kernel32.dll")] static extern nint GlobalLock(nint memory);
    [DllImport("kernel32.dll")] static extern bool GlobalUnlock(nint memory);

    readonly ClipHistory history;
    readonly Func<bool> enabled;
    uint last = GetClipboardSequenceNumber();
    DispatcherQueueTimer? timer;
    public event Action? Changed;
    /// Plain text that was just copied, never anything a password manager marked as secret.
    public event Action<string>? Copied;

    public ClipWatcher(ClipHistory history, Func<bool> enabled)
    {
        this.history = history;
        this.enabled = enabled;
    }

    public void Start(DispatcherQueue queue)
    {
        timer = queue.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(1);
        timer.Tick += async (_, _) => await Poll();
        timer.Start();
    }

    /// The marks password managers put on a copy.
    static bool Private()
    {
        if (IsClipboardFormatAvailable(RegisterClipboardFormatW("ExcludeClipboardContentFromMonitorProcessing"))) return true;
        if (IsClipboardFormatAvailable(RegisterClipboardFormatW("Clipboard Viewer Ignore"))) return true;
        var may = RegisterClipboardFormatW("CanIncludeInClipboardHistory");
        if (!IsClipboardFormatAvailable(may)) return false;
        // When in doubt, leave it alone.
        if (!OpenClipboard(0)) return true;
        try
        {
            var data = GetClipboardData(may);
            var pointer = data == 0 ? 0 : GlobalLock(data);
            if (pointer == 0) return true;
            var allowed = Marshal.ReadInt32(pointer) != 0;
            GlobalUnlock(data);
            return !allowed;
        }
        finally { CloseClipboard(); }
    }

    async Task Poll()
    {
        var number = GetClipboardSequenceNumber();
        if (number == last) return;
        last = number;
        if (!enabled() || Private()) return;
        try
        {
            var content = Clipboard.GetContent();
            if (content.Contains(StandardDataFormats.StorageItems))
            {
                var items = await content.GetStorageItemsAsync();
                if (items.Count == 0) return;
                history.Add(new Clip { Kind = "file", Text = items.Count > 1 ? $"{items[0].Name} +{items.Count - 1}" : items[0].Name, Path = items[0].Path });
            }
            else if (content.Contains(StandardDataFormats.Text))
            {
                var text = await content.GetTextAsync();
                if (string.IsNullOrWhiteSpace(text)) return;
                Copied?.Invoke(text);
                history.Add(new Clip { Kind = ClipHistory.Classify(text), Text = text.Length > 4000 ? text[..4000] : text });
            }
            else if (content.Contains(StandardDataFormats.Bitmap))
            {
                var clip = new Clip { Kind = "image", Text = "Image" };
                var reference = await content.GetBitmapAsync();
                using var source = await reference.OpenReadAsync();
                var decoder = await BitmapDecoder.CreateAsync(source);
                var scale = Math.Min(1, 1200.0 / Math.Max(decoder.PixelWidth, decoder.PixelHeight));
                var size = new BitmapTransform { ScaledWidth = (uint)(decoder.PixelWidth * scale), ScaledHeight = (uint)(decoder.PixelHeight * scale) };
                using var pixels = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, size, ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage);
                using var png = new InMemoryRandomAccessStream();
                var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, png);
                encoder.SetSoftwareBitmap(pixels);
                await encoder.FlushAsync();
                Directory.CreateDirectory(history.Folder);
                clip.Path = Path.Combine(history.Folder, $"{clip.Id}.png");
                png.Seek(0);
                using (var file = File.Create(clip.Path)) await png.AsStreamForRead().CopyToAsync(file);
                history.Add(clip);
            }
            else return;
            Changed?.Invoke();
        }
        catch (Exception e) { System.Diagnostics.Debug.WriteLine(e); } // another app holding the clipboard
    }

    /// Puts a clip back without logging it again.
    public async Task Copy(Clip clip)
    {
        var data = new DataPackage();
        try
        {
            if (clip.Kind is "image" or "screenshot" && clip.Path is { } picture)
                data.SetBitmap(RandomAccessStreamReference.CreateFromFile(await Windows.Storage.StorageFile.GetFileFromPathAsync(picture)));
            else if (clip.Kind == "file" && clip.Path is { } file)
                data.SetStorageItems([await Windows.Storage.StorageFile.GetFileFromPathAsync(file)]);
            else data.SetText(clip.Text);
            Clipboard.SetContent(data);
            Clipboard.Flush();
            last = GetClipboardSequenceNumber();
        }
        catch (Exception e) { System.Diagnostics.Debug.WriteLine(e); } // the file has gone
    }
}
