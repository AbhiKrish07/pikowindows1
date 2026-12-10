using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.Geometry;
using Piko.Core;
using Windows.Foundation;
using Windows.UI;
using static Piko.Core.Motion;

namespace Piko.App;

/// What a style needs to draw one frame.
sealed record Moment(Art Art, Song Song, double Time, Beat Beat, double Width, double Height, string Title, string Artist, double Duration, bool Playing)
{
    public double Progress => Duration > 0 ? Math.Clamp(Time / Duration, 0, 1) : 0;
}

/// Stars, Bloom, Notebook and Tide: the Mac's Canvas styles.
static partial class Styles
{
    // Stars: follows single words, joined into a web.
    public static void Stars(CanvasDrawingSession s, Moment m)
    {
        if (m.Song.Line(m.Time) is not { } now) return;
        if (now > 0) Web(s, m, now - 1, 0.5 * (1 - (m.Time - m.Song.Lines[now].Time) / 0.5));
        Web(s, m, now, 1);
    }

    static void Web(CanvasDrawingSession s, Moment m, int verse, double fade)
    {
        var words = m.Song.Groups[verse];
        if (words.Count == 0 || fade <= 0.01) return;
        // Words are set like a sentence, wrapping onto rows, so they read in order and never collide.
        using var face = Draw.Font(30, 700);
        var widths = words.Select(w => Math.Max(54, Draw.Measure(s, w.Text, face).Width)).ToList();
        double room = m.Width * 0.62, gap = 54, used = 0;
        List<List<int>> rows = [[]];
        for (var i = 0; i < widths.Count; i++)
        {
            if (used + widths[i] > room && rows[^1].Count > 0) { rows.Add([]); used = 0; }
            rows[^1].Add(i);
            used += widths[i] + gap;
        }
        var points = new Vector2[words.Count];
        for (var r = 0; r < rows.Count; r++)
        {
            var x = (m.Width - rows[r].Aggregate(-gap, (sum, i) => sum + widths[i] + gap)) / 2;
            for (var n = 0; n < rows[r].Count; n++)
            {
                var i = rows[r][n];
                var y = m.Height * 0.5 + (r - (rows.Count - 1) / 2.0) * 138 + (n % 2 == 0 ? -20 : 20) + (Noise(verse * 41 + i) - 0.5) * 20;
                points[i] = new((float)(x + widths[i] / 2), (float)(y + Math.Sin(m.Time * 1.1 + i) * 3 * (1 + m.Beat.Level) - 18));
                x += widths[i] + gap;
            }
        }
        Vector2 Extra(int i) => new((float)(points[i].X + 30 + Noise(verse * 17 + i) * 40), (float)(points[i].Y - 28 - Noise(verse * 29 + i) * 34));
        var sung = -1;
        for (var i = 0; i < words.Count; i++) if (words[i].Time <= m.Time) sung = i;
        for (var i = 0; i <= sung; i++)
        {
            var grow = (float)Ease((m.Time - words[i].Time) / 0.25);
            Vector2 p = points[i], side = Extra(i);
            void Thread(Vector2 a, Vector2 b) => s.DrawLine(a, a + (b - a) * grow, Draw.White(0.5 * fade), 1.3f);
            if (i > 0) { Thread(points[i - 1], p); Thread(Extra(i - 1), p); Thread(Extra(i - 1), side); }
            Thread(p, side);
            s.FillCircle(p, 4, Draw.White(fade));
            s.FillCircle(side, 2.5f, Draw.White(fade));
        }
        for (var i = 0; i <= sung; i++)
        {
            var current = i == sung && fade >= 1;
            var p = points[i];
            if (!current)
            {
                using var small = Draw.Font(25, 700);
                Draw.Centred(s, words[i].Text, p.X + 1.5, p.Y + 32, Draw.Black(0.55 * fade), small);
                Draw.Centred(s, words[i].Text, p.X, p.Y + 30, Draw.White(fade * 0.78), small);
                continue;
            }
            var pop = Spring((m.Time - words[i].Time) / 0.28);
            using var big = Draw.Font(30 + 34 * pop + m.Beat.Kick * 6, 700);
            var text = words[i].Text;
            // A real glow only on the sung word.
            Draw.Shadowed(s, m.Art.Glow, 20, 0, g => Draw.Centred(g, text, p.X, p.Y + 42, Draw.White(fade), big));
            // The sight that picks out the word being sung.
            var r = 20 + m.Beat.Kick * 9;
            s.DrawCircle(p, (float)r, Draw.White(), 2.2f);
            foreach (var (dx, dy) in new[] { (1.0, 0.0), (-1, 0), (0, 1), (0, -1) })
                Draw.Line(s, p.X + dx * r * 0.45, p.Y + dy * r * 0.45, p.X + dx * r * 1.5, p.Y + dy * r * 1.5, Draw.White(), 2.2);
        }
    }

    // Bloom: the cover swells to fill the screen and moves with the music.
    public static void Bloom(CanvasDrawingSession s, Moment m)
    {
        double cx = m.Width / 2, cy = m.Height / 2;
        var open = Ease(m.Time % 1000 / 2.5);
        Rect Square(double side, double dx = 0, double dy = 0) => new(cx - side / 2 + dx, cy - side / 2 + dy, side, side);
        if (m.Art.Soft is { } soft) s.DrawImage(soft, Square(m.Width * (1.15 + m.Beat.Level * 0.12)), soft.Bounds, 0.5f);
        var side = m.Height * (0.5 + 0.28 * open) * (1 + m.Beat.Kick * 0.09 + Math.Sin(m.Time * 0.5) * 0.03);
        var picture = (CanvasBitmap?)m.Art.Cover ?? m.Art.Soft;
        if (picture is not null)
        {
            // Two offset copies split the colours on every hit.
            foreach (var (shift, colour) in new[] { (-1.0, Draw.Rgb(0xFF3D8B)), (1.0, Draw.Rgb(0x37E6FF)) })
            {
                using var echo = new CanvasCommandList(s);
                using (var g = echo.CreateDrawingSession()) Draw.Fill(g, picture, Square(side * (1.05 + m.Beat.Kick * 0.1), shift * (10 + 44 * m.Beat.Kick), shift * 6));
                using var tint = new TintEffect { Source = echo, Color = colour };
                using var faded = new OpacityEffect { Source = tint, Opacity = (float)Math.Min(1, 0.16 + m.Beat.Kick * 0.35) };
                var blend = s.Blend;
                s.Blend = CanvasBlend.Add;
                s.DrawImage(faded);
                s.Blend = blend;
            }
            using var turn = Draw.Turn(s, cx, cy, Math.Sin(m.Time * 0.4) * 1.6);
            var r = new Rect(-side / 2, -side / 2, side, side);
            using var clip = Draw.Clip(s, r, 26 * (1 - open) + 8);
            Draw.Fill(s, picture, r);
        }
        // The halftone grid.
        for (var x = 0.0; x < m.Width; x += 13)
            for (var y = 0.0; y < m.Height; y += 13)
                s.FillRectangle((float)x, (float)y, 3.4f, 3.4f, Draw.Black(0.28));
        using (var fall = Draw.Linear(s, new(0, m.Height * 0.6), new(0, m.Height * 0.95), Draw.Black(0), Draw.Black(0.85)))
            s.FillRectangle(new Rect(0, m.Height * 0.6, m.Width, m.Height * 0.4), fall);
        if (m.Song.Line(m.Time) is not { } now) return;
        using var font = Draw.Font(Math.Min(m.Width / 30, 46), 800);
        var rows = Draw.Rows(s, m.Song.Lines[now].Text, font, m.Width * 0.5);
        var k = Ease((m.Time - m.Song.Lines[now].Time) / 0.4);
        Draw.Shadowed(s, Draw.Black(k), 10, 0, g =>
        {
            for (var i = 0; i < rows.Count; i++) Draw.Centred(g, rows[i], cx, m.Height * 0.78 + i * 56 + (1 - k) * 24, Draw.White(k), font);
        });
    }

    static readonly Color Ink = Draw.Rgb(0x1B2440);

    static Rect Page(Moment m) => new(m.Width * 0.22, m.Height * 0.08, m.Width * 0.54, m.Height * 0.78);

    public static void Notebook(CanvasDrawingSession s, Moment m)
    {
        Paper(s, m);
        Writing(s, m);
        Wisp.Paint(s, m.Width * 0.75, m.Height * 0.74, 86, m.Playing ? PetState.Happy : PetState.Sleeping, m.Time, 8);
    }

    /// The paper, binding and tape.
    static void Paper(CanvasDrawingSession s, Moment m)
    {
        var page = Page(m);
        Draw.Shadowed(s, Draw.Black(0.55), 52, 0, g => Draw.Round(g, new(page.X + 12, page.Y + 26, page.Width, page.Height), 7, Draw.Black(0.55)));
        // The pages underneath.
        foreach (var k in new[] { 3.0, 2, 1 })
        {
            var grey = (int)((0.9 - k * 0.05) * 255);
            Draw.Round(s, new(page.X + k * 3, page.Y + k * 4, page.Width, page.Height), 7, Draw.Rgb(grey << 16 | grey << 8 | grey));
        }
        using (var cream = Draw.Linear(s, new(page.X, page.Y), new(page.Right, page.Bottom), Draw.Rgb(0xFDFBF4), Draw.Rgb(0xF1EADA)))
            s.FillRoundedRectangle(page, 7, 7, cream);
        for (var k = 0; k < 900; k++)
            Draw.Dot(s, page.X + Noise(k) * page.Width, page.Y + Noise(k + 977) * page.Height, 0.7, Draw.Rgb(0x8C7B5E, 0.22));
        // A coffee ring.
        s.DrawEllipse((float)(page.Right - 130), (float)(page.Bottom - 117), 60, 58, Draw.Rgb(0x8A5A2B, 0.14), 9);
        var rule = page.Height / 13;
        for (var k = 2; k < 13; k++) Draw.Line(s, page.X, page.Y + rule * k, page.Right, page.Y + rule * k, Draw.Rgb(0x6C9BC9, 0.42), 1);
        Draw.Line(s, page.X + 74, page.Y, page.X + 74, page.Bottom, Draw.Rgb(0xD0505A, 0.65), 1.4);
        // Spiral binding.
        using var round = new CanvasStrokeStyle { StartCap = CanvasCapStyle.Round, EndCap = CanvasCapStyle.Round };
        for (var y = page.Y + 28; y < page.Bottom - 20; y += 36)
        {
            s.FillEllipse((float)(page.X + 22.5), (float)(y + 0.5), 6.5f, 6.5f, Draw.Black(0.75));
            using var p = new CanvasPathBuilder(s);
            p.BeginFigure((float)(page.X + 23), (float)y);
            p.AddCubicBezier(new((float)(page.X + 4), (float)(y + 9)), new((float)(page.X - 22), (float)(y + 6)), new((float)(page.X - 17), (float)(y - 9)));
            p.EndFigure(CanvasFigureLoop.Open);
            using var wire = CanvasGeometry.CreatePath(p);
            s.DrawGeometry(wire, Draw.Black(0.35), 7, round);
            using var metal = Draw.Linear(s, new(page.X - 18, y - 10), new(page.X + 24, y + 6), Draw.Rgb(0xF2F2F2), Draw.Rgb(0x808080), Draw.Rgb(0xD1D1D1));
            s.DrawGeometry(wire, metal, 4.5f, round);
        }
        using var tape = Draw.Turn(s, page.X + page.Width / 2 + 40, page.Y + 4, -2.5);
        s.FillRectangle(-80, -18, 160, 36, Draw.Rgb(0xE9D9A6, 0.72));
        using var label = Draw.Font(15, 400, "Segoe Print");
        using var clip = Draw.Clip(s, new(-76, -18, 152, 36), 0);
        Draw.Centred(s, m.Title, 0, 0, Draw.Fade(Ink, 0.8), label);
    }

    static void Writing(CanvasDrawingSession s, Moment m)
    {
        var page = Page(m);
        var rule = page.Height / 13;
        if (m.Song.Line(m.Time) is not { } current) return;
        using var font = Draw.Font(Math.Min(m.Width / 38, 40), 700, "Segoe Print");
        var width = page.Width - 140;
        int first = 0, used = 0;
        for (var i = 0; i <= current; i++)
        {
            var n = Draw.Rows(s, m.Song.Lines[i].Text, font, width).Count;
            if (used + n > 11) { first = i; used = 0; }
            used += n;
        }
        var line = 2;
        for (var i = first; i <= current; i++)
        {
            var rows = Draw.Rows(s, m.Song.Lines[i].Text, font, width);
            var written = i == current ? Math.Min(1, (m.Time - m.Song.Lines[i].Time) / Math.Min(2.4, m.Song.Length(i))) : 1;
            for (var r = 0; r < rows.Count; r++, line++)
            {
                var box = Draw.Measure(s, rows[r], font);
                var wobble = (Noise(i * 13 + r) - 0.5) * 6;
                double x = page.X + 90 + box.Width / 2 + wobble, y = page.Y + rule * line - box.Height * 0.34;
                var part = Math.Clamp(written * rows.Count - r, 0, 1);
                if (part > 0)
                {
                    using var clip = Draw.Clip(s, new(x - box.Width / 2 - 4, y - box.Height, (box.Width + 8) * part, box.Height * 2), 0);
                    Draw.Centred(s, rows[r], x, y, Draw.Fade(Ink, i == current ? 0.96 : 0.62), font);
                }
                if (part > 0 && part < 1) Pencil(s, x - box.Width / 2 + box.Width * part, y + box.Height * 0.18 + Math.Sin(m.Time * 34) * 3.5);
            }
        }
    }

    static void Pencil(CanvasDrawingSession s, double x, double y)
    {
        Draw.Shadowed(s, Draw.Black(0.3), 14, 0, g =>
        {
            using var turn = Draw.Turn(g, x + 14, y + 8, 52);
            g.FillRectangle(-8, -190, 16, 176, Draw.Black(0.2));
        });
        using var t = Draw.Turn(s, x, y, 40);
        void Triangle(float half, float height, Color colour)
        {
            using var shape = CanvasGeometry.CreatePolygon(s, [new Vector2(0, 0), new Vector2(-half, -height), new Vector2(half, -height)]);
            s.FillGeometry(shape, colour);
        }
        Triangle(9, 30, Draw.Rgb(0xD9AE78));
        Triangle(3, 10, Draw.Rgb(0x333333));
        s.FillRectangle(-9, -168, 6, 138, Draw.Rgb(0xE0A21B));
        s.FillRectangle(-3, -168, 6, 138, Draw.Rgb(0xFFC93C));
        s.FillRectangle(3, -168, 6, 138, Draw.Rgb(0xF2B124));
        using (var steel = Draw.Linear(s, new(-9, 0), new(9, 0), Draw.Rgb(0x8C8C8C), Draw.Rgb(0xF2F2F2), Draw.Rgb(0x999999)))
            s.FillRectangle(-9, -184, 18, 16, steel);
        Draw.Round(s, new(-9, -205, 18, 22), 5, Draw.Rgb(0xE88A8F));
    }

    // Tide: one quiet verse over one thin line of water.
    public static void Tide(CanvasDrawingSession s, Moment m)
    {
        var y = m.Height * 0.74;
        Vector2? last = null;
        for (var x = m.Width * 0.25; x <= m.Width * 0.75; x += 8)
        {
            var p = new Vector2((float)x, (float)(y + Math.Sin(x / 38 - m.Time * 2) * (1.5 + m.Beat.Level * 5 + m.Beat.Kick * 4)));
            if (last is { } from) Draw.Line(s, from.X, from.Y, p.X, p.Y, Draw.White(0.55), 1.5);
            last = p;
        }
        if (m.Song.Line(m.Time) is { } now)
        {
            using var font = Draw.Font(Math.Min(m.Width / 28, 50), 300, "Georgia");
            var rows = Draw.Rows(s, m.Song.Lines[now].Text, font, m.Width * 0.6);
            var k = Ease((m.Time - m.Song.Lines[now].Time) / 0.7);
            Draw.Shadowed(s, Draw.Black(0.6 * k), 9, 0, g =>
            {
                for (var i = 0; i < rows.Count; i++)
                    Draw.Centred(g, rows[i], m.Width / 2, m.Height * 0.45 + i * 64 - (rows.Count - 1) * 32 + (1 - k) * 14, Draw.White(k), font);
            });
        }
        Wisp.Paint(s, m.Width * (0.25 + 0.5 * m.Progress), m.Height * 0.74 - 24, 54, m.Playing ? PetState.Idle : PetState.Sleeping, m.Time);
    }
}
