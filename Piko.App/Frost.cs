using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Piko.App;

/// Frosted glass behind a window: Windows' own acrylic, with the theme's paper washed over it.
static class Frost
{
    public static void Over(Window window, Panel? root = null)
    {
        window.SystemBackdrop = new DesktopAcrylicBackdrop();
        if (root?.Background is SolidColorBrush paper)
        {
            var c = paper.Color;
            root.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(205, c.R, c.G, c.B));
        }
    }
}
