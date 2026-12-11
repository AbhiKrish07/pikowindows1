using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Piko.Core;

namespace Piko.App;

/// A whiteboard in a page: drag a card by its top strip, type in it, and join two with their ○ buttons.
static class BoardView
{
    public static FrameworkElement Make(string path)
    {
        var holder = new StackPanel { Spacing = 6 };
        string json;
        try { json = File.ReadAllText(path); }
        catch (IOException) { json = ""; }
        if (Board.Read(json) is not { } board)
        {
            holder.Children.Add(Doodle.Text("This board file can't be read, so it is left untouched.", 12, soft: true));
            return holder;
        }
        var canvas = new Canvas { Width = 1400, Height = 900, Background = Doodle.Wash(0.05) };
        var joining = "";
        void Save()
        {
            try { File.WriteAllText(path, board.Json); }
            catch (IOException e) { System.Diagnostics.Debug.WriteLine(e); }
        }
        void Draw()
        {
            canvas.Children.Clear();
            var cards = board.Cards.ToList();
            // Boards from elsewhere may use negative places; shift everything into view.
            double left = Math.Min(0, cards.Select(c => c.X).DefaultIfEmpty().Min()), top = Math.Min(0, cards.Select(c => c.Y).DefaultIfEmpty().Min());
            foreach (var (from, to) in board.Lines)
            {
                var a = cards.FirstOrDefault(c => c.Id == from);
                var b = cards.FirstOrDefault(c => c.Id == to);
                if (a.Id is null || b.Id is null) continue;
                canvas.Children.Add(new Microsoft.UI.Xaml.Shapes.Line
                {
                    X1 = a.X - left + a.Width / 2, Y1 = a.Y - top + a.Height / 2, X2 = b.X - left + b.Width / 2, Y2 = b.Y - top + b.Height / 2,
                    Stroke = Doodle.Soft, StrokeThickness = 2,
                });
            }
            foreach (var card in cards)
            {
                var id = card.Id;
                var inside = new Grid();
                inside.RowDefinitions.Add(new RowDefinition { Height = new GridLength(20) });
                inside.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                var strip = new Grid { Background = Doodle.Wash(0.12) };
                var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
                Button Small(string label, string tip, Action run)
                {
                    var button = Doodle.Plain(new Button { Content = label, FontSize = 10, MinWidth = 20, MinHeight = 18, Padding = new Thickness(4, 0, 4, 0) });
                    ToolTipService.SetToolTip(button, tip);
                    button.Click += (_, _) => run();
                    buttons.Children.Add(button);
                    return button;
                }
                Small(joining == id ? "●" : "○", "Join to another card", () =>
                {
                    if (joining.Length == 0) joining = id;
                    else { board.Join(joining, id); joining = ""; Save(); }
                    Draw();
                });
                Small("✕", "Remove card", () => { board.Remove(id); Save(); Draw(); });
                strip.Children.Add(buttons);
                inside.Children.Add(strip);
                var words = new TextBox { Text = card.Text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, FontSize = 12, BorderThickness = new Thickness(0) };
                words.TextChanged += (_, _) => { board.Write(id, words.Text); Save(); };
                Grid.SetRow(words, 1);
                inside.Children.Add(words);
                var box = new Border { Child = inside, Width = card.Width, Height = card.Height, Background = Doodle.Panel, BorderBrush = Doodle.Soft, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8) };
                Canvas.SetLeft(box, card.X - left);
                Canvas.SetTop(box, card.Y - top);
                Windows.Foundation.Point? from = null;
                strip.PointerPressed += (_, e) => { from = e.GetCurrentPoint(box).Position; strip.CapturePointer(e.Pointer); };
                strip.PointerMoved += (_, e) =>
                {
                    if (from is not { } grab) return;
                    var at = e.GetCurrentPoint(canvas).Position;
                    Canvas.SetLeft(box, Math.Max(0, at.X - grab.X));
                    Canvas.SetTop(box, Math.Max(0, at.Y - grab.Y));
                };
                strip.PointerReleased += (_, e) =>
                {
                    if (from is null) return;
                    from = null;
                    strip.ReleasePointerCapture(e.Pointer);
                    board.Move(id, Canvas.GetLeft(box) + left, Canvas.GetTop(box) + top);
                    Save();
                    Draw();
                };
                canvas.Children.Add(box);
            }
        }
        var count = 0;
        holder.Children.Add(Doodle.Pill("+ Card", () => { board.Add(20 + count % 5 * 40, 20 + count % 7 * 40); count++; Save(); Draw(); }));
        holder.Children.Add(new ScrollViewer
        {
            Content = canvas, Height = 360, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Auto, VerticalScrollMode = ScrollMode.Auto,
        });
        Draw();
        return holder;
    }
}
