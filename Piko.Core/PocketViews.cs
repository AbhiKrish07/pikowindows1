namespace Piko.Core;

public enum PocketView { All, Tasks, Today, Kind, Folder, Tag, Trash, Routines, Did }

/// What each of the workspace's screens lists. Port of Studio.swift's `found` and `groups`.
public static class PocketViews
{
    public static List<Item> Items(Store store, PocketView view, string argument, DateTimeOffset now) => view switch
    {
        PocketView.All => store.Items.Where(i => i.Kind == Piko.Core.Kind.Note).ToList(),
        PocketView.Kind => store.Items.Where(i => i.Kind.ToString() == argument).ToList(),
        PocketView.Folder => store.Items.Where(i => i.Folder == argument).ToList(),
        PocketView.Tag => store.Items.Where(i => i.Kind == Piko.Core.Kind.Note && Wiki.Tags(i.Text).Contains(argument)).ToList(),
        PocketView.Today => store.Items.Where(i => !i.Done && i.Due is { } due && (due.ToLocalTime().Date == now.ToLocalTime().Date || due < now)).ToList(),
        PocketView.Trash => store.Trash.ToList(),
        _ => [],
    };

    static readonly string[] Spans = ["Today", "Yesterday", "Last 7 days", "Earlier"];

    /// Grouped by when things were made, newest first.
    public static List<(string Name, List<Item> Items)> Groups(IEnumerable<Item> items, DateTimeOffset now)
    {
        var today = now.ToLocalTime().Date;
        string Name(DateTimeOffset made) =>
            made.ToLocalTime().Date == today ? Spans[0] : made.ToLocalTime().Date == today.AddDays(-1) ? Spans[1] : made > now.AddDays(-7) ? Spans[2] : Spans[3];
        var sorted = items.OrderByDescending(i => i.Created).ToList();
        return Spans.Select(span => (span, sorted.Where(i => Name(i.Created) == span).ToList())).Where(g => g.Item2.Count > 0).ToList();
    }

    /// The ten most used tags.
    public static List<string> Tags(Store store) => store.Items.Where(i => i.Kind == Piko.Core.Kind.Note).SelectMany(i => Wiki.Tags(i.Text))
        .GroupBy(t => t).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).Take(10).Select(g => g.Key).ToList();
}
