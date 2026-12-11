using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Windows.Graphics.Imaging;
using Windows.Storage;

namespace Piko.App;

/// Removes a picture's background on this PC, with the small U²-Net model (Apache 2.0).
/// The picture never leaves the machine; only the model is downloaded, once, after you say yes.
static class Cutout
{
    public const string Source = "https://github.com/danielgatis/rembg/releases/download/v0.0.0/u2netp.onnx";
    const int Side = 320;

    public static string Model => Path.Combine(Environment.GetEnvironmentVariable("PIKO_DATA_DIR") is { Length: > 0 } test
        ? test : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Piko"), "u2netp.onnx");

    public static async Task Fetch(HttpClient http)
    {
        var bytes = await http.GetByteArrayAsync(Source);
        // Only the exact file this was tested with.
        if (Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)) != "309C8469258DDA742793DCE0EBEA8E6DD393174F89934733ECC8B14C76F4DDD8")
            throw new IOException("The download is not the model.");
        Directory.CreateDirectory(Path.GetDirectoryName(Model)!);
        await File.WriteAllBytesAsync(Model, bytes);
    }

    /// Writes a PNG beside the picture and returns its path.
    public static async Task<string> Run(string path)
    {
        using var from = await (await StorageFile.GetFileFromPathAsync(path)).OpenReadAsync();
        var decoder = await BitmapDecoder.CreateAsync(from);
        int width = (int)decoder.OrientedPixelWidth, height = (int)decoder.OrientedPixelHeight;
        async Task<byte[]> Pixels(BitmapTransform transform) => (await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight,
            transform, ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage)).DetachPixelData();
        var full = await Pixels(new BitmapTransform());
        var small = await Pixels(new BitmapTransform { ScaledWidth = Side, ScaledHeight = Side, InterpolationMode = BitmapInterpolationMode.Linear });
        var mask = await Task.Run(() => Mask(small));

        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var at = (y * width + x) * 4 + 3;
                full[at] = (byte)(full[at] * mask[y * Side / height * Side + x * Side / width]);
            }

        var to = Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + " no background.png");
        for (var n = 2; File.Exists(to); n++) to = Path.Combine(Path.GetDirectoryName(path)!, $"{Path.GetFileNameWithoutExtension(path)} no background {n}.png");
        var folder = await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(to));
        var file = await folder.CreateFileAsync(Path.GetFileName(to), CreationCollisionOption.FailIfExists);
        using var stream = await file.OpenAsync(FileAccessMode.ReadWrite);
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, (uint)width, (uint)height, 96, 96, full);
        await encoder.FlushAsync();
        return to;
    }

    static float[] Mask(byte[] bgra)
    {
        var input = new DenseTensor<float>([1, 3, Side, Side]);
        float brightest = 1;
        for (var i = 0; i < bgra.Length; i += 4) brightest = Math.Max(brightest, Math.Max(bgra[i], Math.Max(bgra[i + 1], bgra[i + 2])));
        float[] mean = [0.485f, 0.456f, 0.406f], spread = [0.229f, 0.224f, 0.225f];
        for (var y = 0; y < Side; y++)
            for (var x = 0; x < Side; x++)
                for (var c = 0; c < 3; c++)
                    input[0, c, y, x] = (bgra[(y * Side + x) * 4 + 2 - c] / brightest - mean[c]) / spread[c];
        using var session = new InferenceSession(Model);
        using var results = session.Run([NamedOnnxValue.CreateFromTensor(session.InputMetadata.Keys.First(), input)]);
        var out_ = results.First().AsEnumerable<float>().Take(Side * Side).ToArray();
        float low = out_.Min(), high = out_.Max();
        return out_.Select(v => high > low ? (v - low) / (high - low) : 1).ToArray();
    }
}
