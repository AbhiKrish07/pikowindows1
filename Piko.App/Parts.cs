using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Piko.Core;
using Windows.Foundation;
using Windows.UI;

namespace Piko.App;

/// Pieces shared by the island and the ambient screen.
static class Parts
{
    public static SolidColorBrush White(double opacity = 1) => new(Color.FromArgb((byte)(255 * opacity), 255, 255, 255));
    public static SolidColorBrush Black(double opacity = 1) => new(Color.FromArgb((byte)(255 * opacity), 0, 0, 0));

    public static Color From(Hsb c, double opacity = 1)
    {
        double F(int n)
        {
            var k = (n + c.H * 6) % 6;
            return c.B - c.B * c.S * Math.Max(0, Math.Min(Math.Min(k, 4 - k), 1));
        }
        return Color.FromArgb((byte)(255 * opacity), (byte)(F(5) * 255), (byte)(F(3) * 255), (byte)(F(1) * 255));
    }

    public static TextBlock Label(double size, bool bold = false, double opacity = 1) => new()
    {
        FontSize = size,
        FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
        Foreground = White(opacity),
        TextTrimming = TextTrimming.CharacterEllipsis,
        MaxLines = 1,
    };

    /// The cover, or the Mac's three-colour gradient when there is none. Corner radius is .18 of the side.
    public static Border Cover() => new() { Background = Fallback() };

    static LinearGradientBrush Fallback()
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        brush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 0x52, 0xE5, 0xFF), Offset = 0 });
        brush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 0x2B, 0x6C, 0xF6), Offset = 0.5 });
        brush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 0x6B, 0x2F, 0xD6), Offset = 1 });
        return brush;
    }

    public static void Fill(Border cover, NowPlaying media, double side)
    {
        cover.Width = cover.Height = side;
        cover.CornerRadius = new CornerRadius(side * 0.18);
        cover.Background = media.Cover is { } art ? new ImageBrush { ImageSource = art, Stretch = Stretch.UniformToFill } : Fallback();
    }

    public static Button Round(string glyph, string name, double size, Func<Task> action)
    {
        var button = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = size, Foreground = White() },
            Width = size + 20,
            Height = size + 20,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius((size + 20) / 2),
            Background = White(0.08),
            BorderThickness = new Thickness(0),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, name);
        button.Click += async (_, _) => await action();
        return button;
    }

    // The filled media glyphs, like the Mac's.
    public const string Previous = "\uF8AC", Next = "\uF8AD", Play = "\uF5B0", Pause = "\uF8AE", Close = "\uE711";
}

/// Four bars, 3 by 14 with a gap of 2, each at its own pace.
sealed class Equalizer : StackPanel
{
    readonly Storyboard story = new();
    bool going;

    public Equalizer()
    {
        Orientation = Orientation.Horizontal;
        Spacing = 2;
        Width = 19;
        Height = 14;
        foreach (var seconds in new[] { 0.42, 0.31, 0.50, 0.37 })
        {
            var scale = new ScaleTransform { CenterY = 14, ScaleY = 0.3 };
            Children.Add(new Rectangle { Width = 3, Height = 14, RadiusX = 1.5, RadiusY = 1.5, Fill = Parts.White(), RenderTransform = scale });
            var move = new DoubleAnimation { From = 0.25, To = 1, Duration = new Duration(TimeSpan.FromSeconds(seconds)), AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever };
            Storyboard.SetTarget(move, scale);
            Storyboard.SetTargetProperty(move, "ScaleY");
            story.Children.Add(move);
        }
    }

    public void Set(bool playing)
    {
        if (playing == going) return;
        going = playing;
        if (playing) story.Begin();
        else story.Stop();
    }
}

/// The song position: a 4 point line that thickens to 6 under the pointer; click or drag to seek.
sealed class Scrubber : StackPanel
{
    readonly Border track = new() { Height = 4, CornerRadius = new CornerRadius(2), Background = Parts.White(0.22) };
    readonly Border done = new() { Height = 4, CornerRadius = new CornerRadius(2), Background = Parts.White(), HorizontalAlignment = HorizontalAlignment.Left };
    readonly Grid row = new() { Height = 14, Background = Parts.White(0) };
    readonly TextBlock before = Parts.Label(10, opacity: 0.55);
    readonly TextBlock after = Parts.Label(10, opacity: 0.55);
    double share;

    public Scrubber(NowPlaying media)
    {
        row.Children.Add(track);
        row.Children.Add(done);
        var times = new Grid();
        after.HorizontalAlignment = HorizontalAlignment.Right;
        times.Children.Add(before);
        times.Children.Add(after);
        Children.Add(row);
        Children.Add(times);
        row.PointerEntered += (_, _) => track.Height = done.Height = 6;
        row.PointerExited += (_, _) => track.Height = done.Height = 4;
        row.PointerPressed += async (_, e) =>
        {
            if (media.Duration > 0 && row.ActualWidth > 0)
                await media.Seek(Math.Clamp(e.GetCurrentPoint(row).Position.X / row.ActualWidth, 0, 1));
        };
        row.SizeChanged += (_, _) => done.Width = row.ActualWidth * share;
    }

    public void Set(double elapsed, double total)
    {
        share = total > 0 ? Math.Min(1, elapsed / total) : 0;
        done.Width = row.ActualWidth * share;
        before.Text = Song.Clock(elapsed);
        after.Text = Song.Clock(total);
    }
}
