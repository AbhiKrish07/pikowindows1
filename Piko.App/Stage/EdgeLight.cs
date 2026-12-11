using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.UI.Dispatching;
using Piko.Core;
using Windows.UI;

namespace Piko.App;

/// A line of light down the left side, along the bottom and up the right, over everything, with clicks
/// passing through. Three thin see-through windows, so no full-screen picture is redrawn each frame.
sealed class EdgeLight : IDisposable
{
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);

    sealed record Strip(Layered Surface, int X, int Y);

    readonly List<Strip> strips = [];
    readonly DispatcherQueueTimer timer;
    readonly Func<(Color[] Colours, double Width, double Speed, bool Playing, Beat? Beat)> state;
    readonly float scale;
    readonly List<(Vector2 From, Vector2 To)> path = [];
    readonly Vector2 middle;
    double angle, surge, flare;
    DateTime last = DateTime.UtcNow;

    public EdgeLight(DispatcherQueue queue, Func<(Color[], double, double, bool, Beat?)> state)
    {
        this.state = state;
        scale = Layered.GetDpiForSystem() / 96f;
        int width = GetSystemMetrics(0), height = GetSystemMetrics(1);
        var thick = (int)(48 * scale);
        Add(0, 0, thick, height);
        Add(width - thick, 0, thick, height);
        Add(thick, height - thick, width - thick * 2, thick);
        float w = width / scale, h = height / scale;
        middle = new(w / 2, h / 2);
        Outline(w, h);
        timer = queue.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(1.0 / 24);
        timer.Tick += (_, _) => Frame();
        timer.Start();
        Frame();
    }

    // Clicks pass straight through.
    void Add(int x, int y, int w, int h) => strips.Add(new Strip(new Layered("Static", true, x, y, w, h), x, y));

    /// Short straight pieces, so each can take its own colour. Nothing runs along the top.
    void Outline(float w, float h)
    {
        const float inset = 1.5f, corner = 12, top = 44;
        List<Vector2> points = [];
        void Straight(Vector2 a, Vector2 b)
        {
            var n = Math.Max(1, (int)((b - a).Length() / 10));
            for (var i = 0; i <= n; i++) points.Add(Vector2.Lerp(a, b, (float)i / n));
        }
        void Bend(float cx, float cy, double from, double to)
        {
            for (var i = 1; i < 6; i++)
            {
                var a = (from + (to - from) * i / 6) * Math.PI / 180;
                points.Add(new(cx + corner * (float)Math.Cos(a), cy + corner * (float)Math.Sin(a)));
            }
        }
        Straight(new(inset, top), new(inset, h - inset - corner));
        Bend(inset + corner, h - inset - corner, 180, 90);
        Straight(new(inset + corner, h - inset), new(w - inset - corner, h - inset));
        Bend(w - inset - corner, h - inset - corner, 90, 0);
        Straight(new(w - inset, h - inset - corner), new(w - inset, top));
        for (var i = 1; i < points.Count; i++) path.Add((points[i - 1], points[i]));
    }

    /// The Mac's colour wheel: one colour with a bright patch, turned by `angle`.
    Color Wheel(Color[] colours, Vector2 at)
    {
        var first = colours[0];
        static byte Mix(byte a, double to, double f) => (byte)(a + (to - a) * f);
        var soft = Color.FromArgb(255, Mix(first.R, 255, 0.35), Mix(first.G, 255, 0.35), Mix(first.B, 255, 0.35));
        (double At, Color Colour, double Alpha)[] stops =
        [
            (0, soft, 1), (0.1, first, 1), (0.28, first, 0.85), (0.5, first, 0.7), (0.72, first, 0.85), (0.9, first, 1), (1, soft, 1),
        ];
        var turn = (Math.Atan2(at.Y - middle.Y, at.X - middle.X) + angle) / (2 * Math.PI);
        turn -= Math.Floor(turn);
        var i = 1;
        while (i < stops.Length - 1 && stops[i].At < turn) i++;
        var f = (turn - stops[i - 1].At) / (stops[i].At - stops[i - 1].At);
        Color a = stops[i - 1].Colour, b = stops[i].Colour;
        var alpha = stops[i - 1].Alpha + (stops[i].Alpha - stops[i - 1].Alpha) * f;
        return Color.FromArgb((byte)(255 * Math.Clamp(alpha, 0, 1)), Mix(a.R, b.R, f), Mix(a.G, b.G, f), Mix(a.B, b.B, f));
    }

    void Frame()
    {
        var (colours, thickness, speed, playing, beat) = state();
        var now = DateTime.UtcNow;
        var dt = Math.Min(0.1, (now - last).TotalSeconds);
        last = now;
        double width = thickness, glow = thickness * 1.4, opacity = 0.8;
        if (playing)
        {
            var heard = beat ?? new Beat(0.4, Math.Pow(Math.Max(0, Math.Sin(now.TimeOfDay.TotalSeconds * Math.PI * 2)), 10));
            // A kick lights the whole line at once, then it fades back down.
            surge = Math.Max(surge * Math.Exp(-dt * 6), heard.Kick);
            flare += (heard.Level - flare) * Math.Min(1, dt * 8);
            // The bright patch drifts round slowly and rushes ahead when the beat lands.
            angle -= dt * (0.35 + 0.25 * speed + surge * 3.2);
            var step = Math.Round(Math.Min(surge * 0.9 + flare * 0.5, 1.4) * 4) / 4;
            width = thickness * (0.9 + step * 0.7);
            glow = thickness * (1.6 + step * 2.6);
            opacity = Math.Min(1, 0.8 + surge * 0.2 + flare * 0.2);
        }

        var device = CanvasDevice.GetSharedDevice();
        using var flat = new CanvasStrokeStyle { StartCap = CanvasCapStyle.Flat, EndCap = CanvasCapStyle.Flat };
        foreach (var strip in strips)
        {
            using var line = new CanvasCommandList(device);
            using (var g = line.CreateDrawingSession())
            {
                g.Transform = Matrix3x2.CreateTranslation(-strip.X / scale, -strip.Y / scale);
                foreach (var (from, to) in path) g.DrawLine(from, to, Wheel(colours, from), (float)width, flat);
            }
            using (var s = strip.Surface.Target.CreateDrawingSession())
            {
                s.Clear(Color.FromArgb(0, 0, 0, 0));
                using var halo = new GaussianBlurEffect { Source = line, BlurAmount = (float)(glow / 2) };
                s.DrawImage(halo);
                s.DrawImage(line);
            }
            strip.Surface.Present(opacity);
        }
    }

    public void Dispose()
    {
        timer.Stop();
        foreach (var strip in strips) strip.Surface.Dispose();
        strips.Clear();
    }
}
