namespace Piko.Core;

public enum PocketView { Home, Today, Notes, Links, Files, Memories, Reminders, Folder, Trash }

/// What each of the pocket's views lists, newest first.
public static class PocketViews
{
    public static List<Item> Items(Store store, PocketView view, string folder, string query, DateTimeOffset now)
    {
        if (view == PocketView.Trash)
            return store.Trash.Where(i => query.Words().All(w => i.Text.Contains(w, StringComparison.CurrentCultureIgnoreCase))).ToList();
        var found = store.Search(query).Where(i => !i.IsBlank || view == PocketView.Notes);
        found = view switch
        {
            PocketView.Today => found.Where(i => i.Kind == Kind.Reminder && !i.Done && i.Due is { } due && due.ToLocalTime().Date <= now.ToLocalTime().Date).OrderBy(i => i.Due),
            PocketView.Notes => found.Where(i => i.Kind == Kind.Note),
            PocketView.Links => found.Where(i => i.Kind == Kind.Link),
            PocketView.Files => found.Where(i => i.Kind == Kind.File),
            PocketView.Memories => found.Where(i => i.Kind == Kind.Memory),
            PocketView.Reminders => found.Where(i => i.Kind == Kind.Reminder).OrderBy(i => i.Done).ThenBy(i => i.Due ?? DateTimeOffset.MaxValue),
            PocketView.Folder => found.Where(i => i.Folder == folder),
            _ => found,
        };
        return view is PocketView.Today or PocketView.Reminders ? found.ToList() : found.OrderByDescending(i => i.Pinned == true).ToList();
    }
}
