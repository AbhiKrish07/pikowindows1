using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using Piko.Core;
using Windows.Foundation;
using Windows.UI;
using static Piko.Core.Motion;

namespace Piko.App;

/// Pop-ups, Wall, Cinema, Widgets and Cover. The Mac builds these from views; here each is drawn,
/// with the same springs worked out from the time since the verse began.
static partial class Styles
{
    /// A box with word-wrapped rows; returns the height the rows take.
    static double Wrapped(CanvasDrawingSession s, List<string> rows, double x, double y, double size, Color colour, int weight)
    {
        using var font = Draw.Font(size, weight);
        for (var i = 0; i < rows.Count; i++) Draw.At(s, rows[i], x, y + i * size * 1.25, colour, font);
        return rows.Count * size * 1.25;
    }

    static List<string> Wrap(CanvasDrawingSession s, string text, double size, int weight, double width)
    {
        using var font = Draw.Font(size, weight);
        return Draw.Rows(s, text, font, width);
    }

    static void Small(CanvasDrawingSession s, string text, double x, double y, double size, Color colour, int weight = 400, double max = 4000)
    {
        using var font = Draw.Font(size, weight);
        using var clip = Draw.Clip(s, new(x - 2, y - 4, max + 4, size * 1.8), 0);
        Draw.At(s, text, x, y, colour, font);
    }

    static void Glass(CanvasDrawingSession s, Rect r)
    {
        Draw.Shadowed(s, Draw.Black(0.35), 10, 8, g => Draw.Round(g, r, 28, Draw.Rgb(0x141414, 0.9)));
        s.DrawRoundedRectangle(r, 28, 28, Draw.White(0.16), 1.5f);
    }

    // Pop-ups: every verse arrives as a different little piece of interface.
    public static void Cards(CanvasDrawingSession s, Moment m)
    {
        if (m.Song.Line(m.Time) is not { } now) return;
        var k = Settle(m.Time - m.Song.Lines[now].Time, 0.48, 0.68);
        var width = Math.Min(620, m.Width * 0.5);
        var height = CardHeight(s, m, now, width);
        var before = now > 0 ? CardHeight(s, m, now - 1, width) * 0.72 : 0;
        var top = (m.Height - height - before - (now > 0 ? 14 : 0)) / 2;
        // The one before slides up and shrinks; the one before that leaves upwards.
        if (now > 1) Placed(s, m, now - 2, width, top - 100 * k, 0.72, 0.5 * (1 - k), 1);
        if (now > 0)
        {
            var from = (m.Height - before / 0.72) / 2;
            Placed(s, m, now - 1, width, from + (top - from) * k, 1 - 0.28 * k, 1 - 0.5 * k, 1);
        }
        var y = top + before + (now > 0 ? 14 : 0) + 120 * (1 - k);
        var part = Math.Clamp((m.Time - m.Song.Lines[now].Time) / m.Song.Length(now), 0, 1);
        Placed(s, m, now, width, y, 0.5 + 0.5 * k, Math.Min(1, k), part);
    }

    static void Placed(CanvasDrawingSession s, Moment m, int i, double width, double top, double scale, double opacity, double part)
    {
        if (opacity <= 0.01) return;
        var height = CardHeight(s, m, i, width);
        using var layer = s.CreateLayer((float)Math.Clamp(opacity, 0, 1));
        using var turn = Draw.Turn(s, m.Width / 2, top + height * scale / 2, 0, scale);
        Card(s, m, i, new Rect(-width / 2, -height / 2, width, height), part);
    }

    static double CardHeight(CanvasDrawingSession s, Moment m, int i, double width)
    {
        var text = m.Song.Lines[i].Text;
        double Rows(double size, double room) => Wrap(s, text, size, 700, room).Count * size * 1.25;
        return (i % 5) switch
        {
            0 => Rows(34, width - 52) + 36 + 24,
            1 => Rows(34, width - 130) + 22 + 44,
            2 => 130 + Rows(28, width - 36) + 22 + 36,
            3 => Wrap(s, text, 31, 600, width - 130).Count * 31 * 1.25 + 44,
            _ => Math.Max(54, Rows(29, width - 112)) + 22 + 44,
        };
    }

    static void Card(CanvasDrawingSession s, Moment m, int i, Rect r, double part)
    {
        var text = m.Song.Lines[i].Text;
        var glow = m.Art.Glow;
        switch (i % 5)
        {
            case 0: // a message
            {
                var rows = Wrap(s, text, 34, 700, r.Width - 52);
                using var font = Draw.Font(34, 700);
                var wide = rows.Max(t => Draw.Measure(s, t, font).Width) + 52;
                var bubble = new Rect(r.Right - wide, r.Y, wide, rows.Count * 42.5 + 36);
                using (var fill = Draw.Linear(s, new(0, bubble.Y), new(0, bubble.Bottom), glow, m.Art.Second))
                {
                    s.FillRoundedRectangle(bubble, 30, 30, fill);
                    // The tail corner is almost square.
                    s.FillRoundedRectangle(new Rect(bubble.Right - 34, bubble.Bottom - 34, 34, 34), 8, 8, fill);
                }
                Wrapped(s, rows, bubble.X + 26, bubble.Y + 18, 34, Draw.White(), 700);
                var status = part < 1 ? "Delivered" : "Read";
                using var small = Draw.Font(13, 600);
                Draw.At(s, status, r.Right - Draw.Measure(s, status, small).Width, bubble.Bottom + 6, Draw.White(0.7), small);
                break;
            }
            case 1: // a request waiting for a tick
            {
                Glass(s, r);
                Small(s, $"Send to {(m.Artist.Length > 0 ? m.Artist : "Someone")}", r.X + 22, r.Y + 20, 14, Draw.White(0.65), 500, r.Width - 130);
                Wrapped(s, Wrap(s, text, 34, 700, r.Width - 130), r.X + 22, r.Y + 42, 34, Draw.White(), 700);
                double cx = r.Right - 52, cy = r.Y + r.Height / 2 - 8;
                var done = part > 0.65;
                if (done) Draw.Dot(s, cx, cy, 20, glow);
                else s.DrawCircle((float)cx, (float)cy, 19, glow, 2.5f);
                using var mark = Draw.Font(22, 700, "Segoe UI Symbol");
                Draw.Centred(s, done ? "✓" : "→", cx, cy - 1, done ? Draw.Black(0.8) : glow, mark);
                using var small = Draw.Font(11);
                Draw.Centred(s, done ? "Done" : "Hold", cx, cy + 32, Draw.White(0.7), small);
                break;
            }
            case 2: // a place card
            {
                using var clip = Draw.Clip(s, r, 28);
                s.FillRectangle(r, Draw.Rgb(0x171717, 0.94));
                var map = new Rect(r.X, r.Y, r.Width, 130);
                using (var land = Draw.Linear(s, new(map.X, map.Y), new(map.Right, map.Bottom), m.Art.Second, Draw.Rgb(0x1E3A34)))
                    s.FillRectangle(map, land);
                for (var k = 0; k < 7; k++)
                    Draw.Line(s, map.X, map.Y + Noise(k) * 130, map.Right, map.Y + Noise(k + 7) * 130, Draw.White(0.25), k < 2 ? 7 : 2);
                var pin = map.X + map.Width * (0.15 + 0.7 * part);
                Draw.Dot(s, pin, map.Y + 65, 11, Draw.White());
                Draw.Dot(s, pin, map.Y + 65, 6, glow);
                var used = Wrapped(s, Wrap(s, text, 28, 700, r.Width - 36), r.X + 18, r.Y + 148, 28, Draw.White(), 700);
                Small(s, "➤ " + m.Title, r.X + 18, r.Y + 152 + used, 13, Draw.White(0.6), 400, r.Width - 36);
                break;
            }
            case 3: // a search being typed
            {
                Glass(s, r);
                s.DrawCircle((float)(r.X + 32), (float)(r.Y + r.Height / 2 - 2), 8, Draw.White(0.6), 3);
                Draw.Line(s, r.X + 38, r.Y + r.Height / 2 + 4, r.X + 45, r.Y + r.Height / 2 + 11, Draw.White(0.6), 3, true);
                var typed = text[..Math.Min(text.Length, (int)(text.Length * Math.Min(1, part * 2.2)))] + (part < 0.45 ? "|" : "");
                Wrapped(s, Wrap(s, typed, 31, 600, r.Width - 130), r.X + 58, r.Y + 22, 31, Draw.White(), 600);
                using var mic = Draw.Font(20, 400, "Segoe Fluent Icons");
                Draw.Centred(s, "", r.Right - 34, r.Y + r.Height / 2, glow, mic);
                break;
            }
            default: // a player pill
            {
                Glass(s, r);
                Draw.Cover(s, m.Art, new(r.X + 22, r.Y + 22, 54, 54), 54 * 0.18);
                Wrapped(s, Wrap(s, text, 29, 700, r.Width - 112), r.X + 90, r.Y + 28, 29, Draw.White(), 700);
                var bar = new Rect(r.X + 22, r.Bottom - 30, r.Width - 44, 8);
                Draw.Round(s, bar, 4, Draw.White(0.18));
                if (part > 0) Draw.Round(s, new(bar.X, bar.Y, bar.Width * part, 8), 4, glow);
                break;
            }
        }
    }

    // Wall: the words fill the whole screen in giant type, with a tilted lyric card in front.
    public static void Wall(CanvasDrawingSession s, Moment m)
    {
        var now = m.Song.Line(m.Time) ?? 0;
        using (var sky = Draw.Linear(s, new(0, 0), new(m.Width, m.Height), m.Art.Card, Draw.Rgb(0x0E0C0C)))
            s.FillRectangle(new Rect(0, 0, m.Width, m.Height), sky);
        var height = m.Height / 5.4;
        using (var giant = Draw.Font(height * 0.9, 900, "Bahnschrift"))
        {
            giant.FontStretch = Windows.UI.Text.FontStretch.Condensed;
            for (var i = 0; i < 7 && m.Song.Lines.Count > 0; i++)
            {
                var text = m.Song.Lines[Math.Clamp(now + i - 3, 0, m.Song.Lines.Count - 1)].Text.ToUpperInvariant() + "   ";
                var wide = Math.Clamp(Draw.Measure(s, text, giant).Width, 80, 6000);
                var duration = wide / (26 + i * 7 % 5 * 5);
                var along = (m.Time / duration + i * 3 % 7 / 7.0) % 1;
                var offset = i % 2 == 0 ? -wide + wide * along : -wide * along;
                for (var x = offset; x < m.Width; x += wide)
                    Draw.At(s, text, x, i * height - height * 0.45, Draw.White(i == 3 ? 0.32 : 0.14), giant);
            }
        }

        double w = Math.Min(780, m.Width * 0.6), h = Math.Min(520, m.Height * 0.6);
        using var turn = Draw.Turn(s, m.Width / 2, m.Height / 2, -2.5);
        var card = new Rect(-w / 2, -h / 2, w, h);
        Draw.Round(s, new(card.X - 10, card.Y + 8, w + 20, h + 20), 34, Draw.Black(0.28));
        using (Draw.Clip(s, card, 30))
        {
            s.FillRectangle(card, m.Art.Card);
            if (m.Art.Soft is { } soft) Draw.Fill(s, soft, card, 0.85);
            using var tint = Draw.Linear(s, new(0, card.Y), new(0, card.Bottom), Draw.Fade(m.Art.Card, 0.35), Draw.Black(0.5));
            s.FillRectangle(card, tint);
        }
        s.DrawRoundedRectangle(card, 30, 30, Draw.Fade(m.Art.Glow, 0.55), 1.5f);
        Draw.Cover(s, m.Art, new(card.X + 34, card.Y + 34, 68, 68), 68 * 0.18);
        Small(s, m.Title, card.X + 116, card.Y + 42, 20, Draw.White(), 700, w - 220);
        Small(s, m.Artist, card.X + 116, card.Y + 72, 15, Draw.White(0.7), 400, w - 220);
        for (var b = 0; b < 5; b++)
        {
            var tall = new[] { 10.0, 20, 28, 16, 8 }[b];
            Draw.Line(s, card.Right - 70 + b * 8, card.Y + 68 - tall / 2, card.Right - 70 + b * 8, card.Y + 68 + tall / 2, Draw.White(), 3.5, true);
        }
        if (m.Song.Lines.Count == 0) return;

        // The sung line sits second from the top; the list glides up as the song moves on.
        var area = new Rect(card.X + 34, card.Y + 124, w - 68, h - 158);
        var size = Math.Min(46, m.Width / 32);
        var k = Settle(m.Time - m.Song.Lines[now].Time, 0.55, 0.86);
        var lit = m.Song.Groups[now].Count(word => word.Time <= m.Time);
        var first = Math.Max(0, now - 1);
        // How far the list still has to travel: the height of the line that has just left the top.
        var travel = now > 1 ? Wrap(s, m.Song.Lines[now - 2].Text, size, 800, area.Width).Count * size * 1.25 * 0.76 + 20 : 0;
        using var visible = Draw.Clip(s, area, 0);
        using var fade = Draw.Linear(s, new(0, area.Y), new(0, area.Bottom), Draw.White(), Draw.White(), Draw.White(), Draw.White(0));
        using var mask = s.CreateLayer(fade, area);
        var y = area.Y + travel * (1 - k);
        for (var i = first; i < Math.Min(m.Song.Lines.Count, now + 5); i++)
        {
            var current = i == now;
            var scale = current ? 0.76 + 0.24 * k : i == now - 1 ? 1 - 0.24 * k : 0.76;
            var rows = Wrap(s, m.Song.Lines[i].Text, size, 800, area.Width);
            var opacity = current ? 1 : i < now ? 0.24 : Math.Max(0.16, 0.4 - (i - now - 1) * 0.08);
            using (Draw.Turn(s, area.X, y, 0, scale))
            {
                using var font = Draw.Font(size, 800);
                var word = 0;
                for (var r = 0; r < rows.Count; r++)
                {
                    if (!current) { Draw.At(s, rows[r], 0, r * size * 1.25, Draw.White(opacity), font); continue; }
                    var x = 0.0;
                    foreach (var one in rows[r].Split(' '))
                    {
                        Draw.At(s, one, x, r * size * 1.25, Draw.White(word++ < lit ? 1 : 0.38), font);
                        x += Draw.Measure(s, one + " ", font).Width;
                    }
                }
            }
            y += rows.Count * size * 1.25 * scale + 20;
        }
    }

    // Cinema: each verse is a new shot of the picture, slowly zooming, with title-sequence lettering.
    public static void Cinema(CanvasDrawingSession s, Moment m)
    {
        var now = m.Song.Line(m.Time) ?? 0;
        var any = m.Song.Lines.Count > 0;
        var into = any ? Math.Max(0, m.Time - m.Song.Lines[now].Time) : 0;
        var k = any ? Math.Min(1, into / Math.Max(1, m.Song.Length(now) + 1)) : 0;
        var grades = new[] { (0xFF8A3D, 0x3A0F2E), (0x5AA9FF, 0x07142E), (0xFFD36E, 0x4A2407), (0xC58BFF, 0x14082E) };
        var (light, dark) = grades[now % grades.Length];
        var all = new Rect(0, 0, m.Width, m.Height);
        using var shot = new CanvasCommandList(s);
        using (var g = shot.CreateDrawingSession())
        {
            g.FillRectangle(all, Draw.Black());
            if (m.Art.Cover is { } picture)
            {
                // A new framing for every verse, then a slow push in.
                var scale = 1.12 + Noise(now) * 0.3 + k * 0.12 + m.Beat.Kick * 0.02;
                var dx = (Noise(now + 3) - 0.5) * m.Width * 0.16 + (now % 2 == 0 ? 1 : -1) * k * 30;
                var dy = (Noise(now + 7) - 0.5) * m.Height * 0.14;
                Draw.Fill(g, picture, new((m.Width - m.Width * scale) / 2 + dx, (m.Height - m.Height * scale) / 2 + dy, m.Width * scale, m.Height * scale));
            }
        }
        using var tone = new CanvasCommandList(s);
        using (var g = tone.CreateDrawingSession())
        {
            using var wash = Draw.Linear(g, new(0, 0), new(0, m.Height), Draw.Rgb(light, 0.35), Draw.Rgb(dark, 0.75));
            g.FillRectangle(all, wash);
        }
        using (var graded = new BlendEffect { Background = shot, Foreground = tone, Mode = BlendEffectMode.Multiply })
            s.DrawImage(graded);
        using (var lamp = Draw.Radial(s, m.Width * (0.2 + 0.6 * Noise(now + 11)), m.Height * 0.25, m.Width * 0.4, Draw.Rgb(light, 0.45 + m.Beat.Level * 0.25), Draw.Rgb(light, 0)))
            s.FillRectangle(all, lamp);
        if (any) Lettering(s, m, now);
        s.FillRectangle(new Rect(0, 0, m.Width, m.Height * 0.042), Draw.Black());
        s.FillRectangle(new Rect(0, m.Height * 0.958, m.Width, m.Height * 0.042), Draw.Black());
    }

    /// The longest word becomes the headline; the rest sit small above and below it.
    static void Lettering(CanvasDrawingSession s, Moment m, int now)
    {
        var words = m.Song.Groups[now];
        if (words.Count == 0) return;
        var star = 0;
        for (var i = 1; i < words.Count; i++) if (words[i].Text.Length > words[star].Text.Length) star = i;
        using var above = Draw.Font(m.Width / 38, 600, "Georgia", true);
        using var below = Draw.Font(m.Width / 34, 800);
        using var headline = Draw.Font(Math.Min(m.Width / 8, 190), 900, "Bahnschrift");
        headline.FontStretch = Windows.UI.Text.FontStretch.Condensed;
        var big = words[star].Text.ToUpperInvariant();
        var size = Draw.Measure(s, big, headline);
        var squeeze = Math.Min(1, m.Width * 0.8 / Math.Max(1, size.Width));
        var middle = m.Height / 2 + (Noise(now + 21) - 0.35) * m.Height * 0.22;

        void Part(CanvasDrawingSession g, int from, int to, Microsoft.Graphics.Canvas.Text.CanvasTextFormat font, double y)
        {
            var widths = Enumerable.Range(from, to - from).Select(i => Draw.Measure(g, words[i].Text + " ", font).Width).ToList();
            var x = (m.Width - widths.Sum()) / 2;
            for (var i = from; i < to; i++)
            {
                if (m.Time >= words[i].Time) Draw.At(g, words[i].Text, x, y, Draw.White(), font);
                x += widths[i - from];
            }
        }

        Draw.Shadowed(s, Draw.Black(0.6), 14, 4, g =>
        {
            Part(g, 0, star, above, middle - size.Height * squeeze / 2 - m.Width / 38 * 1.3);
            Part(g, star + 1, words.Count, below, middle + size.Height * squeeze / 2);
            if (m.Time < words[star].Time) return;
            var pop = Settle(m.Time - words[star].Time, 0.35, 0.7);
            using var turn = Draw.Turn(g, m.Width / 2, middle, 0, squeeze * (1.35 - 0.35 * pop));
            using var gold = Draw.Linear(g, new(0, -size.Height / 2), new(0, size.Height / 2), Draw.White(), Draw.Rgb(0xFFD98A));
            g.DrawText(big, (float)(-size.Width / 2), (float)(-size.Height / 2), gold, headline);
        });
    }

    // Widgets: the cover is the wallpaper; each verse drops in as a new widget and pushes the older ones up.
    public static void Widgets(CanvasDrawingSession s, Moment m)
    {
        var all = new Rect(0, 0, m.Width, m.Height);
        if (m.Art.Cover is { } picture) Draw.Fill(s, picture, all);
        s.FillRectangle(all, Draw.Black(0.22));
        var now = m.Song.Line(m.Time) ?? -1;
        var width = Math.Min(520, m.Width * 0.4);
        var left = (m.Width - (104 + 16 + width)) / 2;
        Draw.Shadowed(s, Draw.Black(0.4), 14, 8, g => Draw.Round(g, new(left, m.Height / 2 - 52, 104, 104), 104 * 0.18, Draw.Black(0.5)));
        Draw.Cover(s, m.Art, new(left, m.Height / 2 - 52, 104, 104), 104 * 0.18);
        var x = left + 120;
        var bottom = m.Height / 2 + 165;
        if (now >= 0)
        {
            var k = Settle(m.Time - m.Song.Lines[now].Time, 0.35, 0.7);
            var rows = Wrap(s, m.Song.Lines[now].Text, 25, 700, width - 82);
            var tall = Math.Max(38, rows.Count * 31.25 + 18) + 32;
            var wide = Math.Min(width, rows.Max(t => { using var f = Draw.Font(25, 700); return Draw.Measure(s, t, f).Width; }) + 82);
            var y = bottom - tall;
            using (s.CreateLayer((float)Math.Min(1, k)))
            using (Draw.Turn(s, x + 60 * (1 - k), bottom + 70 * (1 - k), 0, 0.6 + 0.4 * k))
            {
                var box = new Rect(0, -tall, wide, tall);
                Draw.Shadowed(s, Draw.Black(0.35), 12, 8, g => Draw.Round(g, box, 22, Draw.Rgb(0x121212, 0.9)));
                Draw.Round(s, new(16, -tall / 2 - 19, 38, 38), 11, m.Art.Glow);
                using var icon = Draw.Font(18, 700, "Segoe Fluent Icons");
                Draw.Centred(s, new[] { "", "", "", "", "" }[now % 5], 35, -tall / 2, Draw.White(), icon);
                Small(s, m.Artist, 66, -tall + 14, 11, Draw.White(0.6), 600, wide - 80);
                Wrapped(s, rows, 66, -tall + 30, 25, Draw.White(), 700);
            }
            // Older ones are capsules, rising as the new one arrives.
            for (var age = 1; age <= 2 && now - age >= 0; age++)
            {
                var i = now - age;
                y -= (10 + 38) * (age == 1 ? k : 1);
                using var font = Draw.Font(15, 600);
                var pill = new Rect(x, y, Math.Min(width, Draw.Measure(s, m.Song.Lines[i].Text, font).Width + 30), 38);
                var opacity = age == 1 ? 0.95 : 0.65;
                Draw.Round(s, pill, 19, i % 2 == 0 ? Draw.Fade(m.Art.Second, 0.92 * opacity) : Draw.Rgb(0x121212, 0.78 * opacity));
                Small(s, m.Song.Lines[i].Text, pill.X + 15, pill.Y + 8, 15, Draw.White(opacity), 600, pill.Width - 30);
            }
        }
        var next = Enumerable.Range(Math.Max(0, now + 1), Math.Max(0, Math.Min(m.Song.Lines.Count, now + 4) - Math.Max(0, now + 1))).ToList();
        using var coming = Draw.Font(13, 500);
        for (var n = 0; n < next.Count; n++)
        {
            var i = next[n];
            var y = m.Height - 150 - (next.Count - n) * 20;
            Draw.Shadowed(s, Draw.Black(), 6, 0, g => Draw.Centred(g, m.Song.Lines[i].Text, m.Width / 2, y, Draw.White(0.75 - (i - now - 1) * 0.22), coming));
        }
    }

    // Cover: a dark room tinted by the song, its cover framed in glass, then the title and the timeline.
    public static void Sleeve(CanvasDrawingSession s, Moment m)
    {
        var all = new Rect(0, 0, m.Width, m.Height);
        s.FillRectangle(all, Draw.Rgb(0x0E0E0F));
        using (var wash = Draw.Linear(s, new(0, 0), new(m.Width, m.Height), Draw.Fade(m.Art.Second, 0.22), Draw.Fade(m.Art.Second, 0), Draw.Fade(m.Art.Glow, 0.14)))
            s.FillRectangle(all, wash);
        var side = Math.Min(m.Height * 0.44, m.Width * 0.34);
        var framed = side * 1.07;
        var total = framed + 26 + 38 + 5 + 23 + 18 + 28;
        var top = (m.Height - total) / 2;
        double cx = m.Width / 2, cy = top + framed / 2;
        // The cover's own colour spills softly into the room behind it.
        using (var spill = Draw.Radial(s, cx, cy, side * 1.05, Draw.Fade(m.Art.Glow, 0.28), Draw.Fade(m.Art.Glow, 0)))
            s.FillCircle((float)cx, (float)cy, (float)(side * 1.05), spill);
        var frame = new Rect(cx - framed / 2, top, framed, framed);
        Draw.Shadowed(s, Draw.Black(0.55), 30, 18, g => Draw.Round(g, frame, side * 0.11, Draw.Rgb(0x18181A)));
        Draw.Round(s, frame, side * 0.11, Draw.White(0.05));
        using (var edge = Draw.Linear(s, new(0, frame.Y), new(0, frame.Bottom), Draw.White(0.35), Draw.White(0.07)))
            s.DrawRoundedRectangle(frame, (float)(side * 0.11), (float)(side * 0.11), edge, 1.2f);
        Draw.Cover(s, m.Art, new(cx - side / 2, cy - side / 2, side, side), side * 0.075);

        var y = frame.Bottom + 26;
        using (var title = Draw.Font(28, 700))
        using (var artist = Draw.Font(17))
        {
            Draw.Centred(s, m.Title.Length > 0 ? m.Title : "Nothing playing", cx, y + 19, Draw.White(), title);
            Draw.Centred(s, m.Artist, cx, y + 55, Draw.White(0.5), artist);
        }
        var wide = Math.Max(side, 300);
        var bar = new Rect(cx - wide / 2, y + 84, wide, 4);
        Draw.Round(s, bar, 2, Draw.White(0.22));
        Draw.Round(s, new(bar.X, bar.Y, Math.Max(4, wide * m.Progress), 4), 2, Draw.White());
        using var small = Draw.Font(10);
        Draw.At(s, Song.Clock(m.Time), bar.X, bar.Y + 10, Draw.White(0.5), small);
        var rest = "-" + Song.Clock(Math.Max(0, m.Duration - m.Time));
        Draw.At(s, rest, bar.Right - Draw.Measure(s, rest, small).Width, bar.Y + 10, Draw.White(0.5), small);
    }
}
