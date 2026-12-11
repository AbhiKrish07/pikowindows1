using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;

namespace Piko.App;

enum PetState { Idle, Happy, Sleeping }

/// Wisp, from the Mac's artwork on its 110 x 110 grid.
static class Wisp
{
    static CanvasGeometry Drop(ICanvasResourceCreator device)
    {
        using var p = new CanvasPathBuilder(device);
        p.BeginFigure(62, 6);
        p.AddCubicBezier(new Vector2(58, 28), new Vector2(93, 43), new Vector2(93, 69));
        p.AddCubicBezier(new Vector2(93, 88), new Vector2(76, 99), new Vector2(55, 99));
        p.AddCubicBezier(new Vector2(34, 99), new Vector2(17, 88), new Vector2(17, 69));
        p.AddCubicBezier(new Vector2(17, 44), new Vector2(50, 36), new Vector2(62, 6));
        p.EndFigure(CanvasFigureLoop.Closed);
        return CanvasGeometry.CreatePath(p);
    }

    /// A smooth there-and-back between two values, `seconds` each way.
    static double Loop(double t, double from, double to, double seconds) => from + (to - from) * (1 - Math.Cos(Math.PI * t / seconds)) / 2;

    public static void Paint(CanvasDrawingSession s, double cx, double cy, double size, PetState state, double t, double degrees = 0, double lookX = 0, double lookY = 0, bool surprised = false)
    {
        var ink = Draw.Rgb(0x17122B);
        var scale = size / 110;
        using var all = Draw.Turn(s, cx, cy, degrees, scale);
        var lift = state switch { PetState.Idle => Loop(t, 0, -4, 1.6), PetState.Happy => Loop(t, 3, -10, 0.28), _ => 0 };
        var sx = state == PetState.Happy ? Loop(t, 1.12, 0.92, 0.28) : 1;
        var sy = state switch { PetState.Idle => Loop(t, 1, 0.96, 1.2), PetState.Sleeping => Loop(t, 0.92, 0.86, 2.5), _ => 1 };
        using var rig = Draw.Turn(s, -55, -55 + lift, 0);
        var before = s.Transform;
        // The body squashes about its foot.
        s.Transform = Matrix3x2.CreateScale((float)sx, (float)sy, new Vector2(55, 99)) * before;
        using (var drop = Drop(s))
        {
            using var round = new CanvasStrokeStyle { LineJoin = CanvasLineJoin.Round };
            s.DrawGeometry(drop, Draw.White(), 13, round);
            using var blue = Draw.Linear(s, new(22, 0), new(88, 110), Draw.Rgb(0x52E6FF), Draw.Rgb(0x2B6BF5));
            s.FillGeometry(drop, blue);
            s.DrawGeometry(drop, ink, 6.5f, round);
        }
        using (var p = new CanvasPathBuilder(s))
        {
            p.BeginFigure(27, 68);
            p.AddQuadraticBezier(new Vector2(29, 52), new Vector2(45, 40));
            p.AddQuadraticBezier(new Vector2(33, 56), new Vector2(36, 76));
            p.EndFigure(CanvasFigureLoop.Open);
            using var shine = CanvasGeometry.CreatePath(p);
            s.FillGeometry(shine, Draw.White(0.45));
        }
        Draw.Round(s, new(33, 57, 44, 23), 11.5, ink);
        var glow = Draw.Rgb(0xC7FAFF);
        var blinking = state == PetState.Idle && t % 3.6 > 3.6 * 0.955 && t % 3.6 < 3.6 * 0.985;
        if (!blinking)
            foreach (var x in new[] { 46.0, 64.0 })
                switch (state)
                {
                    case PetState.Idle when surprised: Draw.Dot(s, x, 68.5, 5.5, glow); break;
                    case PetState.Idle: Draw.Line(s, x + lookX * 3.5, 65.5 + lookY * 2.5, x + lookX * 3.5, 71.5 + lookY * 2.5, glow, 6, true); break;
                    case PetState.Happy:
                        Draw.Line(s, x - 4, 71, x, 65, glow, 3.5, true);
                        Draw.Line(s, x, 65, x + 4, 71, glow, 3.5, true);
                        break;
                    default: Draw.Line(s, x - 4, 70, x + 4, 70, glow, 2.5, true); break;
                }
        s.Transform = before;
        (double X, double Y, double R)[] drops = [(96, 30, 5), (14, 38, 3.5), (9, 74, 6), (101, 74, 6)];
        for (var i = 0; i < drops.Length; i++)
        {
            var (x, y, r) = drops[i];
            var up = state == PetState.Happy ? Loop(t, 6, -14, 0.2 + i * 0.03) : 0;
            Draw.Dot(s, x, y + up, r, Draw.Rgb(0x45A8FA));
            s.DrawCircle((float)x, (float)(y + up), (float)r, ink, 4);
        }
        if (state == PetState.Sleeping) Draw.At(s, "z z", 80, 4, ink, Draw.Font(14));
    }
}
