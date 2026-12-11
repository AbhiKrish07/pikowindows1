using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;

namespace Piko.App;

/// Bars that move with your voice while Wisp listens.
sealed class Waveform : StackPanel
{
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    readonly Rectangle[] bars = new Rectangle[18];

    public Waveform()
    {
        Orientation = Orientation.Horizontal;
        Spacing = 3;
        Height = 24;
        Visibility = Visibility.Collapsed;
        for (var i = 0; i < bars.Length; i++)
            Children.Add(bars[i] = new Rectangle { Width = 3, Height = 3, RadiusX = 1.5, RadiusY = 1.5, Fill = Doodle.Ink, VerticalAlignment = VerticalAlignment.Center });
        // Newest on the right, older ones moving left.
        timer.Tick += (_, _) =>
        {
            for (var i = 0; i < bars.Length - 1; i++) bars[i].Height = bars[i + 1].Height;
            bars[^1].Height = 3 + 21 * Math.Min(1, Math.Sqrt(Mixer.Heard()) * 1.4);
        };
    }

    public bool Hearing
    {
        set
        {
            Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            if (value) timer.Start();
            else timer.Stop();
        }
    }
}
