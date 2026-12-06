using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Application;
using Treesi.Desktop.Appearance;
using Treesi.Desktop.Workspaces;
using Treesi.Domain;

namespace Treesi.Desktop.Tests;

[TestFixture]
public sealed class LoadingPresentationTests
{
    [AvaloniaTest]
    public async Task ReadyStartupHoldsForOneAndAHalfSecondsAndClosingCancelsThatHold()
    {
        var window = new MainWindow(new Inspector(), null, new ThemeController(Avalonia.Application.Current!, new Themes("dark")), showStartupSplash: true);
        try
        {
            var elapsed = System.Diagnostics.Stopwatch.StartNew(); window.Show(); Frame(window);
            await Task.Delay(1000);
            Get<Control>(window, "StartupSplash").IsVisible.Test().BeTrue();
            Get<JellyfishMark>(window, "StartupJellyfish").RenderTransform.Test().BeNull();
            window.PendingStartup.IsCompleted.Test().BeFalse();
            await window.PendingStartup.WaitAsync(TimeSpan.FromSeconds(5));
            (elapsed.Elapsed.TotalMilliseconds >= 2000).Test().BeTrue();
        }
        finally { window.Close(); }
        var closing = new MainWindow(new Inspector(), null, new ThemeController(Avalonia.Application.Current!, new Themes("dark")), showStartupSplash: true);
        closing.Show(); Frame(closing); await Task.Delay(80); closing.Close();
        await closing.PendingStartup.WaitAsync(TimeSpan.FromSeconds(5));
        Get<JellyfishMark>(closing, "StartupJellyfish").IsSwimming.Test().BeFalse();
    }

    [AvaloniaTest]
    public async Task SlowStartupWaitsForReadinessWithoutAddingAnotherMinimumHold()
    {
        var inspector = new Inspector { Delayed = new() };
        var window = new MainWindow(inspector, Root, new ThemeController(Avalonia.Application.Current!, new Themes("dark")), showStartupSplash: true);
        try
        {
            window.Show(); Frame(window); await Task.Delay(1650);
            Get<Control>(window, "StartupSplash").IsVisible.Test().BeTrue(); window.PendingStartup.IsCompleted.Test().BeFalse();
            inspector.Delayed.SetResult(new(Root, null, [])); await Task.Delay(180);
            (Get<JellyfishMark>(window, "StartupJellyfish").RenderTransform is TranslateTransform { Y: < 0 }).Test().BeTrue();
            await window.PendingStartup.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task StartupSplashIsOneNamedAutomationElementOnlyWhileItIsShown()
    {
        var inspector = new Inspector { Delayed = new() };
        var window = new MainWindow(inspector, Root, new ThemeController(Avalonia.Application.Current!, new Themes("dark")), showStartupSplash: true);
        try
        {
            window.Show(); Frame(window);
            var splash = Get<Control>(window, "StartupSplash");
            var peer = ControlAutomationPeer.CreatePeerForElement(splash);
            peer.GetAutomationId().Test().Be("StartupSplash");
            peer.GetName().Test().Be("Starting Treesi");
            peer.IsControlElement().Test().BeTrue();
            peer.IsContentElement().Test().BeTrue();
            AutomationProperties.GetAccessibilityView(splash).Test().Be(AccessibilityView.Content);
            // Native UI tests search the control view, so the splash must be reachable there while it covers the window.
            ControlView(window).Count(item => item.GetAutomationId() == "StartupSplash").Test().Be(1);
            // Screen readers announce the splash once, by its name; the mark and the wordmark inside it stay out of that view.
            ControlView(window).Count(item => item is ControlAutomationPeer { Owner: var owner } && (owner == splash || splash.IsVisualAncestorOf(owner))).Test().Be(1);
            inspector.Delayed.SetResult(new(Root, null, [])); await window.PendingStartup.WaitAsync(TimeSpan.FromSeconds(5));
            splash.IsVisible.Test().BeFalse();
            ControlView(window).Any(item => item.GetAutomationId() == "StartupSplash").Test().BeFalse();
        }
        finally { window.Close(); }
    }

    private static List<AutomationPeer> ControlView(Window window)
    {
        var found = new List<AutomationPeer>();
        void Walk(AutomationPeer peer)
        {
            foreach (var child in peer.GetChildren())
            {
                if (child.IsControlElement()) found.Add(child);
                Walk(child);
            }
        }
        Walk(ControlAutomationPeer.CreatePeerForElement(window));
        return found;
    }

    private static readonly string Root = Path.Combine(Path.GetPathRoot(Path.GetTempPath())!, "loading-fixture");
    private static T Get<T>(Window window, string name) where T : Control => window.FindControl<T>(name)!;
    private static void Click(Window window, string name) => Get<Button>(window, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void Frame(Window window, string? name = null)
    {
        using var frame = window.CaptureRenderedFrame();
        if (name is null || Environment.GetEnvironmentVariable("TREESI_RENDER_OUTPUT") is not { Length: > 0 } output) return;
        Directory.CreateDirectory(output); frame!.Save(Path.Combine(output, name), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
    }

    [AvaloniaTest, TestCase("dark"), TestCase("light")]
    public async Task SplashWaitsForReadinessSwimsAwayAndStopsItsTimers(string theme)
    {
        var inspector = new Inspector { Delayed = new() };
        var window = new MainWindow(inspector, Root, new ThemeController(Avalonia.Application.Current!, new Themes(theme)), showStartupSplash: true);
        try
        {
            window.Show(); Frame(window, "splash-" + theme + ".png");
            Get<Control>(window, "StartupSplash").IsVisible.Test().BeTrue();
            var mark = Get<JellyfishMark>(window, "StartupJellyfish"); mark.IsSwimming.Test().BeTrue();
            Get<JellyfishMark>(window, "RepositoryJellyfish").IsSwimming.Test().BeFalse();
            var phase = mark.Phase; await Task.Delay(90); Frame(window);
            (mark.Phase != phase).Test().BeTrue(); Get<Control>(window, "StartupSplash").IsVisible.Test().BeTrue();
            inspector.Delayed.SetResult(new(Root, null, [])); await window.PendingStartup.WaitAsync(TimeSpan.FromSeconds(5));
            Get<Control>(window, "StartupSplash").IsVisible.Test().BeFalse(); mark.IsSwimming.Test().BeFalse();
            (mark.RenderTransform is TranslateTransform { Y: < -100 }).Test().BeTrue();
            Get<Control>(window, "RepositoryLoading").IsVisible.Test().BeFalse();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task ReducedMotionKeepsTheJellyfishSwimmingAndClosingStartupReleasesAnimation()
    {
        var window = new MainWindow(new Inspector(), null, new ThemeController(Avalonia.Application.Current!, new Themes("dark")), new Motion(), showStartupSplash: true);
        window.Show(); Frame(window);
        Get<CheckBox>(window, "ReduceMotionToggle").IsChecked.Test().Be(true);
        var mark = Get<JellyfishMark>(window, "StartupJellyfish"); mark.IsSwimming.Test().BeTrue();
        var phase = mark.Phase; await Task.Delay(90); (mark.Phase != phase).Test().BeTrue();
        await window.PendingStartup.WaitAsync(TimeSpan.FromSeconds(5));
        (((TranslateTransform)mark.RenderTransform!).Y < -100).Test().BeTrue();
        window.Close();
        var inspector = new Inspector { Delayed = new() };
        var closing = new MainWindow(inspector, Root, new ThemeController(Avalonia.Application.Current!, new Themes("dark")), showStartupSplash: true);
        closing.Show(); Frame(closing); var startup = closing.PendingStartup; closing.Close();
        inspector.Delayed.SetResult(new(Root, null, [])); await startup.WaitAsync(TimeSpan.FromSeconds(5));
        Get<JellyfishMark>(closing, "StartupJellyfish").IsSwimming.Test().BeFalse();
    }

    [AvaloniaTest]
    public async Task RepositoryLoaderCoversInspectionAndGraphAndStopsOnCompletionOrCancellation()
    {
        var inspector = new Inspector { Delayed = new() }; var graphs = new Graphs();
        var window = new MainWindow(inspector, null, new ThemeController(Avalonia.Application.Current!, new Themes("dark")), new Motion(), graphs: graphs);
        try
        {
            window.Show(); var opening = window.OpenRepositoryAsync(Root); Frame(window, "repository-loader-dark.png");
            Get<Control>(window, "RepositoryLoading").IsVisible.Test().BeTrue();
            Get<JellyfishMark>(window, "RepositoryJellyfish").IsSwimming.Test().BeTrue();
            Get<CheckBox>(window, "ReduceMotionToggle").IsChecked = false;
            Get<CheckBox>(window, "ReduceMotionToggle").IsChecked = true;
            Get<JellyfishMark>(window, "RepositoryJellyfish").IsSwimming.Test().BeTrue();
            inspector.Delayed.SetResult(new(Root, null, [])); await Task.Delay(30); Frame(window);
            Get<Control>(window, "RepositoryLoading").IsVisible.Test().BeTrue();
            Get<TextBlock>(window, "RepositoryLoadingCaption").Text.Test().Be("Reading local topology…");
            graphs.Delayed.SetResult(new(new(Root, [], [], "HEAD"), [], 200, false, false)); await opening;
            Get<Control>(window, "RepositoryLoading").IsVisible.Test().BeFalse(); Get<JellyfishMark>(window, "RepositoryJellyfish").IsSwimming.Test().BeFalse();
            inspector.Delayed = new(); var cancelled = window.OpenRepositoryAsync(Root + "-other"); Frame(window);
            Click(window, "CancelButton"); Get<Control>(window, "RepositoryLoading").IsVisible.Test().BeFalse();
            inspector.Delayed.SetResult(new(Root + "-other", null, [])); await cancelled;
            Get<JellyfishMark>(window, "RepositoryJellyfish").IsSwimming.Test().BeFalse();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task TemporaryTabsNeverWriteRecentsAndHaveOnlyTheGhostIndicator()
    {
        var history = new Recents(); var picker = new Picker(); var id = Guid.NewGuid(); var catalog = new Catalog(id);
        var window = new MainWindow(new Inspector(), null, new ThemeController(Avalonia.Application.Current!, new Themes("dark")), workspaceHistory: history, workspaceCatalog: catalog, folderPicker: picker);
        try
        {
            window.Show(); Get<MenuItem>(window, "OpenTemporaryRepositoryMenuItem").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); await window.PendingInspection;
            history.Saves.Test().Be(0); history.Entries.Count.Test().Be(0);
            Click(window, "NewRepositoryTabButton"); history.Saves.Test().Be(0); Get<ListBox>(window, "RecentRepositories").Items.Count.Test().Be(0); ModalTestActions.Dismiss(window);
            Frame(window, "temporary-ghost-only-dark.png");
            var tabs = Get<TabStrip>(window, "RepositoryTabs"); var item = tabs.ContainerFromIndex(0)!;
            item.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "TEMP").Test().BeFalse();
            item.GetVisualDescendants().OfType<Border>().Any(border => border.Classes.Contains("temporary-tab")).Test().BeFalse();
            Click(window, "RefreshButton"); await window.PendingInspection; history.Saves.Test().Be(0);
            Click(window, "NewRepositoryTabButton"); await window.OpenRepositoryAsync(Root);
            history.Entries.Single().Root.Test().Be(Root); var normalEntry = history.Entries.Single();
            tabs.SelectedItem = tabs.Items.Cast<RepositoryTab>().Single(tab => tab.IsTemporary);
            var saved = history.Saves;
            Click(window, "NewRepositoryTabButton"); ModalTestActions.Dismiss(window);
            history.Saves.Test().Be(saved); history.Entries.Single().Test().Be(normalEntry);
            tabs.SelectedItem = tabs.Items.Cast<RepositoryTab>().Single(tab => tab.IsTemporary);
            window.Close(); history.Saves.Test().Be(saved); history.Entries.Single().Test().Be(normalEntry);
        }
        finally { window.Close(); }
    }

    private sealed class Themes(string theme) : IThemePreferenceStore { public string? Load() => theme; public bool Save(string value) => true; }
    [AvaloniaTest]
    public async Task OpeningAnUnassociatedTemporaryRemovesItsLegacyRecentWithoutReinsertingIt()
    {
        var history = new Recents { Entries = [new(Root)] };
        var window = new MainWindow(new Inspector(), null, new ThemeController(Avalonia.Application.Current!, new Themes("dark")), workspaceHistory: history, folderPicker: new Picker());
        try
        {
            window.Show(); Get<MenuItem>(window, "OpenTemporaryRepositoryMenuItem").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); await window.PendingInspection;
            history.Entries.Count.Test().Be(0); history.Saves.Test().Be(1);
            Click(window, "NewRepositoryTabButton"); history.Entries.Count.Test().Be(0); history.Saves.Test().Be(1);
            window.Close(); history.Saves.Test().Be(1);
        }
        finally { window.Close(); }
    }
    [AvaloniaTest]
    public async Task AStaleOpeningCannotHideTheLoaderOfANewerOpening()
    {
        var first = new TaskCompletionSource<RepositorySnapshot>(); var second = new TaskCompletionSource<RepositorySnapshot>();
        var inspector = new Inspector { Delayed = first };
        var window = new MainWindow(inspector, null, new ThemeController(Avalonia.Application.Current!, new Themes("dark")));
        try
        {
            window.Show(); var old = window.OpenRepositoryAsync(Root); inspector.Delayed = second;
            var current = window.OpenRepositoryAsync(Root + "-other");
            first.SetResult(new(Root, null, [])); await old;
            Get<Control>(window, "RepositoryLoading").IsVisible.Test().BeTrue();
            second.SetResult(new(Root + "-other", null, [])); await current;
            Get<Control>(window, "RepositoryLoading").IsVisible.Test().BeFalse();
        }
        finally { window.Close(); }
    }
    private sealed class Motion : IMotionPreferenceStore { public bool Load() => true; public bool Save(bool reduced) => true; }
    private sealed class Inspector : IInspectionService
    {
        public TaskCompletionSource<RepositorySnapshot>? Delayed;
        public Task<RepositorySnapshot> InspectAsync(string path, CancellationToken cancellationToken = default) => Delayed?.Task ?? Task.FromResult(new RepositorySnapshot(path, null, []));
        public Task<FileDiff> DiffAsync(string repository, string path, Comparison comparison, CancellationToken cancellationToken = default, DiffOptions? options = null) => throw new InvalidOperationException();
    }
    private sealed class Graphs : IGraphService
    {
        public TaskCompletionSource<CommitGraphPage> Delayed = new();
        public Task<CommitGraphPage> ReadAsync(string repository, GraphQuery query, CancellationToken cancellationToken = default) => Delayed.Task;
    }
    private sealed class Recents : IWorkspaceHistoryStore
    {
        public IReadOnlyList<WorkspaceEntry> Entries = [];
        public int Saves;
        public IReadOnlyList<WorkspaceEntry> Load() => Entries;
        public bool Save(IReadOnlyList<WorkspaceEntry> entries) { Saves++; Entries = entries; return true; }
    }
    private sealed class Picker : IRepositoryFolderPicker
    {
        public Task<string?> PickAsync(string title) => Task.FromResult<string?>(Root);
        public Task<string?> PickFileAsync(string title) => Task.FromResult<string?>(null);
    }
    private sealed class Catalog(Guid id) : IWorkspaceCatalogStore
    {
        public WorkspaceCatalogLoad Load() => new(new([new(id, "Studio", [])], id));
        public bool Save(WorkspaceCatalogDocument document) => true;
    }
}
