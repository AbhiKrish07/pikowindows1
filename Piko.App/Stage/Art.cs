using System.Numerics;
using System.Text;
using System.Runtime.InteropServices;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using Piko.Core;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.Text;

namespace Piko.App;

/// The song's pictures and colours, made once per cover.
sealed class Art
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool SystemParametersInfoW(uint action, uint size, StringBuilder text, uint flags);

    public CanvasBitmap? Cover, Wallpaper;
    /// A chosen picture to use in place of the wallpaper.
    public string Picture = "";
    public float Blur;
    /// A small, heavily blurred copy of the cover.
    public CanvasRenderTarget? Soft;
    public Color Glow, Second, Card;

    public async Task Load(ICanvasResourceCreator device, NowPlaying media)
    {
        var colours = Song.Colours(media.Any ? Lrc.Key(media.Artist, media.Title) : "");
        Glow = media.Any ? Parts.From(colours.Glow) : Draw.Rgb(0x5B6CF0);
        Second = media.Any ? Parts.From(colours.Second) : Draw.Rgb(0x8B3FD6);
        Card = media.Any ? Parts.From(colours.Card) : Draw.Rgb(0x3B3070);
        Cover = null;
        Soft = null;
        var path = new StringBuilder(520);
        if (Wallpaper is null)
        {
            var file = File.Exists(Picture) ? Picture : SystemParametersInfoW(0x0073, (uint)path.Capacity, path, 0) ? path.ToString() : "";
            if (File.Exists(file)) Wallpaper = await CanvasBitmap.LoadAsync(device, file);
            if (Blur > 0 && Wallpaper is { } sharp)
            {
                var blurred = new CanvasRenderTarget(device, (float)sharp.Size.Width, (float)sharp.Size.Height, 96);
                using (var s = blurred.CreateDrawingSession())
                    s.DrawImage(new GaussianBlurEffect { Source = sharp, BlurAmount = Blur, BorderMode = EffectBorderMode.Hard });
                Wallpaper = blurred;
            }
        }
        if (media.CoverBytes is not { } bytes) return;
        using var stream = new MemoryStream(bytes);
        var cover = await CanvasBitmap.LoadAsync(device, stream.AsRandomAccessStream());

        using var small = new CanvasRenderTarget(device, 24, 24, 96);
        using (var s = small.CreateDrawingSession()) s.DrawImage(cover, new Rect(0, 0, 24, 24));
        var (main, other) = CoverColours.Pick(small.GetPixelColors().Select(c => (c.R / 255.0, c.G / 255.0, c.B / 255.0)).ToList());
        var grey = main.S <= 0.1;
        Glow = Parts.From(new(main.H, grey ? main.S : Math.Min(1, Math.Max(0.55, main.S * 1.2)), Math.Min(0.98, Math.Max(0.8, main.B * 1.15))));
        Second = Parts.From(new(other.H, grey ? other.S : Math.Min(0.95, Math.Max(0.45, other.S)), Math.Min(0.7, Math.Max(0.34, other.B))));
        Card = Parts.From(new(main.H, grey ? main.S : Math.Min(0.85, Math.Max(0.4, main.S)), Math.Min(0.52, Math.Max(0.26, main.B * 0.75))));

        using var tiny = new CanvasRenderTarget(device, 96, 96, 96);
        using (var s = tiny.CreateDrawingSession()) s.DrawImage(cover, new Rect(0, 0, 96, 96));
        var soft = new CanvasRenderTarget(device, 96, 96, 96);
        using (var s = soft.CreateDrawingSession())
            s.DrawImage(new GaussianBlurEffect { Source = tiny, BlurAmount = 14, BorderMode = EffectBorderMode.Hard });
        Soft = soft;
        Cover = cover;
    }
}

/// Short names for the drawing the styles repeat.
static class Draw
{
    public static Color Rgb(int hex, double opacity = 1) => Color.FromArgb((byte)(255 * Math.Clamp(opacity, 0, 1)), (byte)(hex >> 16), (byte)(hex >> 8), (byte)hex);
    public static Color White(double opacity = 1) => Rgb(0xFFFFFF, opacity);
    public static Color Black(double opacity = 1) => Rgb(0, opacity);
    public static Color Fade(Color c, double opacity) => Color.FromArgb((byte)(c.A * Math.Clamp(opacity, 0, 1)), c.R, c.G, c.B);

    public static CanvasTextFormat Font(double size, int weight = 400, string family = "Segoe UI", bool italic = false) => new()
    {
        FontSize = (float)Math.Max(1, size),
        FontWeight = new FontWeight((ushort)weight),
        FontFamily = family,
        FontStyle = italic ? FontStyle.Italic : FontStyle.Normal,
        WordWrapping = CanvasWordWrapping.NoWrap,
    };

    public static Size Measure(ICanvasResourceCreator device, string text, CanvasTextFormat font)
    {
        using var layout = new CanvasTextLayout(device, text, font, 10000, 1000);
        return new(layout.LayoutBoundsIncludingTrailingWhitespace.Width, layout.LayoutBounds.Height);
    }

    /// Breaks a verse into rows that fit the width.
    public static List<string> Rows(ICanvasResourceCreator device, string text, CanvasTextFormat font, double width)
    {
        List<string> rows = [];
        var row = "";
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var longer = row.Length == 0 ? word : row + " " + word;
            if (row.Length > 0 && Measure(device, longer, font).Width > width) { rows.Add(row); row = word; }
            else row = longer;
        }
        if (row.Length > 0) rows.Add(row);
        return rows;
    }

    /// Text from its top left corner.
    public static void At(CanvasDrawingSession s, string text, double x, double y, Color colour, CanvasTextFormat font) =>
        s.DrawText(text, (float)x, (float)y, colour, font);

    /// Text centred on a point.
    public static void Centred(CanvasDrawingSession s, string text, double x, double y, Color colour, CanvasTextFormat font)
    {
        var size = Measure(s, text, font);
        At(s, text, x - size.Width / 2, y - size.Height / 2, colour, font);
    }

    /// Whatever `paint` draws, blurred underneath it: a shadow or a glow.
    public static void Shadowed(CanvasDrawingSession s, Color colour, double radius, double dy, Action<CanvasDrawingSession> paint)
    {
        var list = new CanvasCommandList(s);
        using (var inner = list.CreateDrawingSession()) paint(inner);
        s.DrawImage(new ShadowEffect { Source = list, BlurAmount = (float)(radius / 2), ShadowColor = colour }, 0, (float)dy);
        s.DrawImage(list);
    }

    /// A picture filling a rectangle, cropped to keep its shape.
    public static void Fill(CanvasDrawingSession s, CanvasBitmap picture, Rect into, double opacity = 1)
    {
        double pw = picture.Size.Width, ph = picture.Size.Height;
        var scale = Math.Max(into.Width / pw, into.Height / ph);
        double w = into.Width / scale, h = into.Height / scale;
        s.DrawImage(picture, into, new Rect((pw - w) / 2, (ph - h) / 2, w, h), (float)opacity, CanvasImageInterpolation.HighQualityCubic);
    }

    public static CanvasActiveLayer Clip(CanvasDrawingSession s, Rect rect, double radius, double opacity = 1) =>
        s.CreateLayer((float)opacity, CanvasGeometry.CreateRoundedRectangle(s, rect, (float)radius, (float)radius));

    /// The cover with rounded corners, or the Mac's gradient with a note.
    public static void Cover(CanvasDrawingSession s, Art art, Rect r, double radius)
    {
        using var clip = Clip(s, r, radius);
        if (art.Cover is { } picture) { Fill(s, picture, r); return; }
        using var brush = Linear(s, new(r.X, r.Y), new(r.Right, r.Bottom), Rgb(0x52E5FF), Rgb(0x2B6CF6), Rgb(0x6B2FD6));
        s.FillRectangle(r, brush);
        Centred(s, "♪", r.X + r.Width / 2, r.Y + r.Height / 2, White(0.9), Font(r.Width * 0.42, 700, "Segoe UI Symbol"));
    }

    public static CanvasLinearGradientBrush Linear(ICanvasResourceCreator device, Point from, Point to, params Color[] colours)
    {
        var stops = colours.Select((c, i) => new CanvasGradientStop { Color = c, Position = colours.Length == 1 ? 0 : (float)i / (colours.Length - 1) }).ToArray();
        return new CanvasLinearGradientBrush(device, stops)
        {
            StartPoint = new Vector2((float)from.X, (float)from.Y),
            EndPoint = new Vector2((float)to.X, (float)to.Y),
        };
    }

    public static CanvasRadialGradientBrush Radial(ICanvasResourceCreator device, double x, double y, double radius, Color inner, Color outer) =>
        new(device, inner, outer) { Center = new Vector2((float)x, (float)y), RadiusX = (float)radius, RadiusY = (float)radius };

    public static void Round(CanvasDrawingSession s, Rect r, double radius, Color colour) => s.FillRoundedRectangle(r, (float)radius, (float)radius, colour);

    public static void Line(CanvasDrawingSession s, double x1, double y1, double x2, double y2, Color colour, double width, bool roundCap = false)
    {
        using var style = new CanvasStrokeStyle { StartCap = roundCap ? CanvasCapStyle.Round : CanvasCapStyle.Flat, EndCap = roundCap ? CanvasCapStyle.Round : CanvasCapStyle.Flat };
        s.DrawLine((float)x1, (float)y1, (float)x2, (float)y2, colour, (float)width, style);
    }

    public static void Dot(CanvasDrawingSession s, double x, double y, double radius, Color colour) => s.FillCircle((float)x, (float)y, (float)radius, colour);

    /// Rotates and moves what is drawn until disposed.
    public static IDisposable Turn(CanvasDrawingSession s, double x, double y, double degrees, double scale = 1)
    {
        var before = s.Transform;
        s.Transform = Matrix3x2.CreateScale((float)scale) * Matrix3x2.CreateRotation((float)(degrees * Math.PI / 180)) * Matrix3x2.CreateTranslation((float)x, (float)y) * before;
        return new Restore(s, before);
    }

    sealed class Restore(CanvasDrawingSession s, Matrix3x2 before) : IDisposable
    {
        public void Dispose() => s.Transform = before;
    }
}
