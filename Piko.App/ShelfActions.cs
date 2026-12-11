using System.IO.Compression;
using System.Diagnostics;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Storage;

namespace Piko.App;

/// What can be done to a file on the shelf. The original is never changed: results are new files beside it.
static class ShelfActions
{
    /// A path that is not taken yet.
    static string Fresh(string path)
    {
        var (folder, name, ext) = (Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path), Path.GetExtension(path));
        for (var n = 2; File.Exists(path) || Directory.Exists(path); n++) path = Path.Combine(folder, $"{name} {n}{ext}");
        return path;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int MessageBoxW(nint window, string text, string title, uint type);
    static bool Ask(string question) => MessageBoxW(0, question, "Piko", 0x4 | 0x20 | 0x10000 | 0x40000) == 6;

    static string Zip(string path)
    {
        var to = Fresh(Path.ChangeExtension(path, ".zip"));
        using var zip = ZipFile.Open(to, ZipArchiveMode.Create);
        zip.CreateEntryFromFile(path, Path.GetFileName(path));
        return to;
    }

    static async Task<string> Convert(string path, string ext)
    {
        var to = Fresh(Path.ChangeExtension(path, ext));
        using var from = await (await StorageFile.GetFileFromPathAsync(path)).OpenReadAsync();
        var picture = await (await BitmapDecoder.CreateAsync(from)).GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
        var folder = await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(to));
        var file = await folder.CreateFileAsync(Path.GetFileName(to), CreationCollisionOption.FailIfExists);
        using var stream = await file.OpenAsync(FileAccessMode.ReadWrite);
        var encoder = await BitmapEncoder.CreateAsync(ext == ".png" ? BitmapEncoder.PngEncoderId : BitmapEncoder.JpegEncoderId, stream);
        encoder.SetSoftwareBitmap(picture);
        await encoder.FlushAsync();
        return to;
    }

    public static MenuFlyout Menu(string path, Action<string> made)
    {
        var menu = new MenuFlyout();
        void Add(string text, Func<Task> run)
        {
            var item = new MenuFlyoutItem { Text = text };
            item.Click += async (_, _) =>
            {
                try { await run(); }
                catch (Exception e) { Debug.WriteLine(e); made(""); } // moved, in use or not a picture
            };
            menu.Items.Add(item);
        }
        Add("Show in folder", () => { Process.Start("explorer.exe", $"/select,\"{path}\""); return Task.CompletedTask; });
        Add("Copy file", async () =>
        {
            var data = new DataPackage();
            data.SetStorageItems([await StorageFile.GetFileFromPathAsync(path)]);
            Clipboard.SetContent(data);
        });
        if (Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".webp" or ".heic")
            Add("Remove background", async () =>
            {
                if (!File.Exists(Cutout.Model))
                {
                    if (!Ask("Removing backgrounds needs a 4.4 MB model, downloaded once from the rembg project on GitHub. Your picture stays on this PC. Download it?")) return;
                    using var http = new HttpClient();
                    await Cutout.Fetch(http);
                }
                made(await Cutout.Run(path));
            });
        Add("Compress to zip", () => { made(Zip(path)); return Task.CompletedTask; });
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is ".png" or ".bmp" or ".webp" or ".heic") Add("Make a JPEG", async () => made(await Convert(path, ".jpg")));
        if (ext is ".jpg" or ".jpeg" or ".bmp" or ".webp" or ".heic") Add("Make a PNG", async () => made(await Convert(path, ".png")));
        return menu;
    }
}
