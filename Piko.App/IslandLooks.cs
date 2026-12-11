using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Piko.Core;

namespace Piko.App;

/// The island's font, glass, sizes, calendar and your own widget.
sealed partial class IslandWindow
{
    static FontFamily face = new("Segoe UI Variable Display");
    public static void UseFont(int index) => face = new FontFamily(index switch { 1 => "Segoe UI", 2 => "Georgia", 3 => "Consolas", _ => "Segoe UI Variable Display" });

    /// Widths as a share of the usual: resting, under the pointer, and while saying something.
    double restWidth = 1, hoverWidth = 1, noticeWidth = 1;
    public void Widths(double rest, double hover, double notice)
    {
        (restWidth, hoverWidth, noticeWidth) = (rest, hover, notice);
        Place();
    }

    int skin;
    public int Skin { set { if (skin == value) return; skin = value; skinFor = "?"; } }
    string skinFor = "?";

    /// Smoked glass (plain), the album art, or the wallpaper, dimmed behind everything.
    async void Glass()
    {
        var wanted = skin == 1 ? $"{media.Title}\n{media.CoverBytes?.Length}" : skin == 2 ? "wallpaper" : "";
        if (wanted == skinFor || Content is not Grid panel) return;
        skinFor = wanted;
        try
        {
            var picture = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage { DecodePixelWidth = 640 };
            if (skin == 1 && media.CoverBytes is { } bytes)
            {
                using var stream = new MemoryStream(bytes);
                await picture.SetSourceAsync(stream.AsRandomAccessStream());
            }
            else if (skin == 2 && Wallpaper() is { Length: > 0 } file) picture.UriSource = new Uri(file);
            else { panel.Background = Parts.Black(); return; }
            panel.Background = new ImageBrush { ImageSource = picture, Stretch = Stretch.UniformToFill, Opacity = 0.35 };
        }
        catch (Exception e) { System.Diagnostics.Debug.WriteLine(e); panel.Background = Parts.Black(); }
    }

    static string Wallpaper()
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
        return key?.GetValue("WallPaper") as string is { } path && File.Exists(path) ? path : "";
    }

    /// A calendar feed address from your calendar's sharing page; "" for none.
    public Func<string> Feed { get; set; } = () => "";
    List<CalendarEvent> events = [];
    DateTime eventsAt;
    string eventsFor = "";

    List<CalendarEvent> Events()
    {
        var address = Feed().Trim().Replace("webcal://", "https://");
        if (address != eventsFor || DateTime.UtcNow - eventsAt > TimeSpan.FromMinutes(15)) LoadEvents(address);
        return events.Where(e => e.AllDay ? e.Start.Date >= DateTime.Today : e.Start > DateTimeOffset.Now.AddMinutes(-30)).ToList();
    }

    async void LoadEvents(string address)
    {
        (eventsFor, eventsAt) = (address, DateTime.UtcNow);
        if (!address.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) { events = []; return; }
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 8_000_000 };
            events = Piko.Core.Calendar.Upcoming(await http.GetStringAsync(address), DateTimeOffset.Now);
            if (mode == IslandMode.Open && tab == IslandTab.Home && !Typing) Refresh();
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or UriFormatException) { System.Diagnostics.Debug.WriteLine(e.Message); }
    }

    /// Title, text, link and an optional date to count down to.
    public Func<(string Title, string Text, string Link, string Date)> Own { get; set; } = () => ("", "", "", "");

    UIElement OwnWidget()
    {
        var (title, text, link, date) = Own();
        var list = Titled(title.Length > 0 ? title : "My widget");
        if (DateTime.TryParse(date, out var day))
        {
            var left = (day.Date - DateTime.Today).Days;
            list.Children.Add(Words(Math.Abs(left).ToString(), 36, true));
            list.Children.Add(Words(left >= 0 ? "days to go" : "days ago", 11, false, 0.6));
        }
        var body = Words(text.Length > 0 || date.Length > 0 ? text : "Set this up in Settings.", 12, false, 0.85);
        body.TextWrapping = TextWrapping.Wrap;
        body.MaxLines = 5;
        list.Children.Add(body);
        if (link.Length > 0) list.Tapped += (_, e) => { e.Handled = true; Launch(link); };
        return list;
    }
}
