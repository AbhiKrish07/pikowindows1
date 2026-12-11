using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Piko.Assistant;
using Piko.Core;
using Windows.Security.Credentials;
using Windows.System;

namespace Piko.App;

/// Keys live in Windows Credential Manager under the Mac's names, never in a file.
static class Secrets
{
    public static string? Read(string name)
    {
        if (name.Length == 0) return null;
        try
        {
            var credential = new PasswordVault().Retrieve(name, "key");
            credential.RetrievePassword();
            return credential.Password;
        }
        catch (Exception) { return null; } // Windows throws when there is none.
    }

    public static void Save(string name, string value) => new PasswordVault().Add(new PasswordCredential(name, "key", value));
}

/// Ask Wisp: pick a service, paste your key, type.
sealed class WispWindow : Window, IConfirm
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(90) };

    readonly Store store;
    readonly ComboBox providers = new() { MinWidth = 160 };
    readonly PasswordBox key = new() { Width = 260 };
    readonly TextBlock chat = new() { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
    readonly TextBlock status = new() { Foreground = Doodle.Soft };
    readonly TextBox input = new() { PlaceholderText = "Ask Wisp. Enter sends, Esc stops." };
    readonly Grid root = new() { Padding = new Thickness(16), RowSpacing = 10, Background = Doodle.Background, RequestedTheme = ElementTheme.Light };
    readonly ScrollViewer scroll;
    Piko.Assistant.Agent? agent;
    CancellationTokenSource? running;

    readonly Tool[] extra;

    readonly Routines routines;

    public WispWindow(Store store, Routines routines, Tool[] extra)
    {
        this.routines = routines;
        this.extra = extra;
        this.store = store;
        Title = "Wisp";
        foreach (var p in Provider.All) providers.Items.Add(p.Name);
        providers.SelectedIndex = 0;
        var save = new Button { Content = "Save key" };
        var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        top.Children.Add(providers);
        top.Children.Add(key);
        top.Children.Add(save);
        scroll = new ScrollViewer { Content = chat };

        UIElement[] parts = [top, scroll, status, input];
        for (var i = 0; i < parts.Length; i++)
        {
            root.RowDefinitions.Add(new RowDefinition { Height = i == 1 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
            Grid.SetRow((FrameworkElement)parts[i], i);
            root.Children.Add(parts[i]);
        }
        Content = root;
        this.Size(740, 560);

        providers.SelectionChanged += (_, _) => { agent = null; Describe(); };
        save.Click += (_, _) =>
        {
            if (Chosen.Secret.Length == 0 || key.Password.Trim().Length == 0) return;
            Secrets.Save(Chosen.Secret, key.Password.Trim());
            key.Password = "";
            agent = null;
            Describe();
        };
        input.KeyDown += OnKey;
        Closed += (_, _) => running?.Cancel();
        Describe();
    }

    Provider Chosen => Provider.All[providers.SelectedIndex];

    void Describe() => status.Text = Chosen == Provider.Local ? "Uses Ollama on this PC."
        : Secrets.Read(Chosen.Secret) is null ? $"Paste your {Chosen.Name} key and press Save key."
        : $"{Chosen.Name} · {Chosen.DefaultModel}";

    Piko.Assistant.Agent Build()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var files = new FilesTool(
            [
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                Path.Combine(home, "Downloads"),
            ], this, Recycle);
        var knowledge = new Knowledge(
            [
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                Path.Combine(home, "Downloads"),
            ], this);
        Tool[] tools = [.. Memories.Tools(store), routines.Tool, knowledge.Tool, .. Tools.Pocket(store), Tools.OpenUrl(url => Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true })), files.Tool, .. extra];
        var made = new Piko.Assistant.Agent(new ModelClient(Http, Chosen, Secrets.Read(Chosen.Secret)), Chosen.DefaultModel, tools, this,
            Piko.Assistant.Agent.SystemPrompt(DateTime.Now, System.Globalization.CultureInfo.CurrentUICulture.EnglishName) + Memories.Known(store));
        made.Status += s => status.Text = s;
        return made;
    }

    public Task<ToolResult> Orchestrate(string goal, string folder, Action<string> progress, CancellationToken stop)
    {
        var records = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Piko Context", "Runs");
        var model = Ready ? new ModelClient(Http, Chosen, Secrets.Read(Chosen.Secret)) : null;
        return Coders.Orchestrate(goal, folder, model, Chosen.DefaultModel, this, records, progress, stop);
    }

    static void Recycle(string path)
    {
        using var shell = new RecycleOperation();
        shell.Delete(path);
    }

    public async Task<bool> Ask(string title, string detail)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = root.XamlRoot,
            Title = title,
            Content = new ScrollViewer { Content = new TextBlock { Text = detail, TextWrapping = TextWrapping.Wrap }, MaxHeight = 280 },
            PrimaryButtonText = "Allow",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close, // Return typed by habit says no.
        };
        this.Show();
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    async void OnKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape) { running?.Cancel(); return; }
        if (e.Key != VirtualKey.Enter || running is not null || input.Text.Trim().Length == 0) return;
        e.Handled = true;
        if (!Ready) { Describe(); return; }
        var said = input.Text.Trim();
        input.Text = "";
        await Send(said, $"You: {said}", own: true);
    }

    bool Ready => Chosen == Provider.Local || Secrets.Read(Chosen.Secret) is not null;
    public bool Free => running is null && Ready;

    public async Task RunRoutine(Routine routine) => await Send(routine.Prompt, $"Routine: {routine.Name}", own: false);

    async Task Send(string said, string shown, bool own)
    {
        agent ??= Build();
        var before = chat.Text + (chat.Text.Length > 0 ? "\n\n" : "") + $"{shown}\n\nWisp: ";
        chat.Text = before;
        running = new CancellationTokenSource();
        try
        {
            var answer = await agent.Ask(said, text => chat.Text = before + text, running.Token, own);
            chat.Text = before + answer;
        }
        finally
        {
            running.Dispose();
            running = null;
            Describe();
            scroll.ChangeView(null, scroll.ScrollableHeight, null);
        }
    }
}
