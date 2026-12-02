using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.NUnit;
using Avalonia.Interactivity;
using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Application;
using Treesi.Desktop.Appearance;
using Treesi.Desktop.Launch;
using Treesi.Desktop.Workspaces;
using Treesi.Domain;

namespace Treesi.Desktop.Tests;

[TestFixture]
public sealed class ExternalLaunchWorkspaceTests
{
    private const string UnacceptableNotice = "Treesi could not open that location. Use a full local folder path.";
    private static readonly string Root = Path.Combine(Path.GetPathRoot(Path.GetTempPath())!, "external-launch", "Root");
    private static readonly string A = Path.Combine(Path.GetPathRoot(Path.GetTempPath())!, "external-launch", "A");
    private static readonly string B = Path.Combine(Path.GetPathRoot(Path.GetTempPath())!, "external-launch", "B");

    private static T Get<T>(Window window, string name) where T : Control => window.FindControl<T>(name)!;
    private static void Click(Window window, string name) => Get<Button>(window, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static TabStrip Tabs(Window window) => Get<TabStrip>(window, "RepositoryTabs");
    private static MainWindow Create(Inspector inspector, IWorkspaceCatalogStore catalog, string? initialPath = null, bool splash = false) =>
        new(inspector, initialPath, new ThemeController(Avalonia.Application.Current!, new Themes()), workspaceCatalog: catalog, showStartupSplash: splash) { Width = 900, Height = 560 };

    private static IEnumerable<string> UnacceptablePaths()
    {
        yield return Root + "\0suffix";
        if (OperatingSystem.IsWindows()) { yield return @"\\server\share"; yield return @"\\?\C:\repo"; }
    }

    [AvaloniaTest]
    public async Task ColdStartRefusesTheSamePathsAsAForwardedRequest()
    {
        foreach (var path in UnacceptablePaths())
        {
            var inspector = new Inspector(); var window = Create(inspector, new SavedWorkspaceCatalog(), initialPath: path);
            try
            {
                window.Show();
                await window.PendingStartup;
                Get<TextBlock>(window, "OperationStatus").Text.Test().Be(UnacceptableNotice);
                inspector.Calls.Test().Be(0);
                Tabs(window).Items.Count.Test().Be(0);
            }
            finally { window.Close(); }
        }
    }

    [AvaloniaTest]
    public async Task ColdStartRefusalKeepsTheStartupSplashFlow()
    {
        var inspector = new Inspector(); var window = Create(inspector, new SavedWorkspaceCatalog(), initialPath: UnacceptablePaths().Last(), splash: true);
        try
        {
            window.Show();
            Get<Control>(window, "StartupSplash").IsVisible.Test().BeTrue();
            await window.PendingStartup;
            Get<Control>(window, "StartupSplash").IsVisible.Test().BeFalse();
            Get<TextBlock>(window, "OperationStatus").Text.Test().Be(UnacceptableNotice);
            inspector.Calls.Test().Be(0);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task ColdStartStillOpensAnAcceptablePath()
    {
        var inspector = new Inspector(); var window = Create(inspector, new SavedWorkspaceCatalog(), initialPath: Root);
        try
        {
            window.Show();
            await window.PendingStartup;
            ((RepositoryTab)Tabs(window).Items.Single()!).Root.Test().Be(Root);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task RequestsQueuedDuringTheStartupSplashOpenAfterItInOrder()
    {
        var inspector = new Inspector(); var window = Create(inspector, new SavedWorkspaceCatalog(), splash: true);
        try
        {
            window.Show();
            Get<Control>(window, "StartupSplash").IsVisible.Test().BeTrue();
            var first = window.OpenExternalAsync(new LaunchRequest(A));
            var second = window.OpenExternalAsync(new LaunchRequest(B));
            await first;
            window.PendingStartup.IsCompleted.Test().BeTrue();
            Get<Control>(window, "StartupSplash").IsVisible.Test().BeFalse();
            await second;
            string.Join("|", Tabs(window).Items.Cast<RepositoryTab>().Select(tab => tab.Root)).Test().Be(A + "|" + B);
            ((RepositoryTab)Tabs(window).SelectedItem!).Root.Test().Be(B);
            inspector.Calls.Test().Be(2);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task AttachedChannelOpensForwardedFoldersAndClosesWithTheWindow()
    {
        var directory = Directory.CreateTempSubdirectory("treesi-window-channel-");
        var identity = new InstanceIdentity("w" + Guid.NewGuid().ToString("N")[..15], directory.FullName);
        var server = InstanceServer.Start(identity);
        var inspector = new Inspector(); var window = Create(inspector, new SavedWorkspaceCatalog());
        try
        {
            window.AttachInstanceServer(server);
            window.Show();
            (await InstanceClient.TryForwardAsync(identity, new LaunchRequest(A), SingleInstance.ForwardBudget)).Test().BeTrue();
            await WaitUntil(() => Tabs(window).Items.Count == 1);
            ((RepositoryTab)Tabs(window).Items.Single()!).Root.Test().Be(A);

            window.Close();
            // A launch after the window closed must open its own window instead of being acknowledged and dropped.
            (await InstanceClient.TryForwardAsync(identity, new LaunchRequest(B), SingleInstance.ForwardBudget)).Test().BeFalse();
        }
        finally
        {
            if (window.IsVisible) window.Close();
            server.Dispose();
            try { directory.Delete(recursive: true); }
            catch (IOException) { }
        }
    }

    [AvaloniaTest]
    public async Task LooseFolderOpensAsATemporaryTabEvenFromTheChooser()
    {
        var inspector = new Inspector(); var catalog = new SavedWorkspaceCatalog(); var window = Create(inspector, catalog);
        try
        {
            window.Show(); Click(window, "NewRepositoryTabButton");
            Get<Control>(window, "HomeSurface").IsVisible.Test().BeTrue();
            await window.OpenExternalAsync(new LaunchRequest(Root));
            var tab = (RepositoryTab)Tabs(window).Items.Single()!;
            tab.IsTemporary.Test().BeTrue();
            catalog.Load().Document.Workspaces.Single().RepositoryRoots.Count.Test().Be(0);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task WorkspaceFolderOpensAsItsWorkspaceTab()
    {
        var inspector = new Inspector(); var window = Create(inspector, new SavedWorkspaceCatalog(Root));
        try
        {
            window.Show();
            await window.OpenExternalAsync(new LaunchRequest(Root));
            ((RepositoryTab)Tabs(window).Items.Single()!).IsTemporary.Test().BeFalse();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task ExistingTabIsActivatedWithoutReReading()
    {
        var inspector = new Inspector(); var window = Create(inspector, new SavedWorkspaceCatalog());
        try
        {
            window.Show();
            await window.OpenExternalAsync(new LaunchRequest(A));
            await window.OpenExternalAsync(new LaunchRequest(B));
            await window.OpenExternalAsync(new LaunchRequest(A));
            Tabs(window).Items.Count.Test().Be(2);
            ((RepositoryTab)Tabs(window).SelectedItem!).Root.Test().Be(A);
            inspector.Calls.Test().Be(2);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task EmptyRequestOnlyBringsTheWindowForward()
    {
        var inspector = new Inspector(); var window = Create(inspector, new SavedWorkspaceCatalog());
        try
        {
            window.Show(); window.WindowState = WindowState.Minimized;
            await window.OpenExternalAsync(new LaunchRequest(null));
            window.WindowState.Test().Be(WindowState.Normal);
            inspector.Calls.Test().Be(0);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task UnacceptablePathsShowANoticeWithoutInspecting()
    {
        var inspector = new Inspector(); var window = Create(inspector, new SavedWorkspaceCatalog());
        var paths = new List<string> { "relative", Root + "\0suffix" };
        if (OperatingSystem.IsWindows()) paths.Add(@"\\server\share");
        try
        {
            window.Show();
            foreach (var path in paths)
            {
                Get<TextBlock>(window, "OperationStatus").Text = "";
                await window.OpenExternalAsync(new LaunchRequest(path));
                Get<TextBlock>(window, "OperationStatus").Text.Test().Be(UnacceptableNotice);
            }
            inspector.Calls.Test().Be(0);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task MissingFolderShowsTheSameOpenFailure()
    {
        var inspector = new Inspector { Failure = new InspectionException("not_found", "The selected path does not exist.") };
        var window = Create(inspector, new SavedWorkspaceCatalog());
        try
        {
            window.Show();
            await window.OpenExternalAsync(new LaunchRequest(Root));
            Get<Control>(window, "OpenRecoveryNotice").IsVisible.Test().BeTrue();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task OpenPanelsAndRunningWritesAreNotInterrupted()
    {
        var inspector = new Inspector(); var window = Create(inspector, new SavedWorkspaceCatalog());
        try
        {
            window.Show();
            await window.OpenExternalAsync(new LaunchRequest(A));
            Click(window, "DiffOptionsButton");
            Get<Control>(window, "DiffOptionsPanel").IsVisible.Test().BeTrue();
            await window.OpenExternalAsync(new LaunchRequest(B));
            Get<Control>(window, "DiffOptionsPanel").IsVisible.Test().BeTrue();
            Get<TextBlock>(window, "OperationStatus").Text.Test().Be("Close the open panel, then open B again.");
            Tabs(window).Items.Count.Test().Be(1);
            inspector.Calls.Test().Be(1);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task RequestBeforeTheWindowOpensIsHandledAfterStartup()
    {
        var inspector = new Inspector(); var window = Create(inspector, new SavedWorkspaceCatalog());
        try
        {
            var pending = window.OpenExternalAsync(new LaunchRequest(Root));
            pending.IsCompleted.Test().BeFalse();
            inspector.Calls.Test().Be(0);
            window.Show();
            await pending;
            ((RepositoryTab)Tabs(window).Items.Single()!).Root.Test().Be(Root);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task ConsecutiveRequestsQueuedDuringStartupAllOpenInOrder()
    {
        var inspector = new Inspector(); var gate = inspector.Gate(A); var window = Create(inspector, new SavedWorkspaceCatalog());
        try
        {
            var first = window.OpenExternalAsync(new LaunchRequest(A));
            var second = window.OpenExternalAsync(new LaunchRequest(B));
            window.Show();
            await WaitUntil(() => inspector.Calls >= 1);
            // B arrives while A's inspection is still running; it must wait instead of superseding A.
            await Task.Delay(50);
            inspector.Calls.Test().Be(1);
            gate.SetResult();
            await Task.WhenAll(first, second);
            string.Join("|", Tabs(window).Items.Cast<RepositoryTab>().Select(tab => tab.Root)).Test().Be(A + "|" + B);
            Tabs(window).Items.Count.Test().Be(2);
            ((RepositoryTab)Tabs(window).SelectedItem!).Root.Test().Be(B);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task ExternalRequestDoesNotCancelAUserStartedOpen()
    {
        var inspector = new Inspector(); var gate = inspector.Gate(A); var window = Create(inspector, new SavedWorkspaceCatalog());
        try
        {
            window.Show();
            var user = window.OpenRepositoryAsync(A);
            var external = window.OpenExternalAsync(new LaunchRequest(B));
            await Task.Delay(50);
            inspector.Calls.Test().Be(1);
            gate.SetResult();
            await Task.WhenAll(user, external);
            string.Join("|", Tabs(window).Items.Cast<RepositoryTab>().Select(tab => tab.Root)).Test().Be(A + "|" + B);
            Tabs(window).Items.Count.Test().Be(2);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task AFailedQueuedOpenDoesNotStopTheNextOne()
    {
        var inspector = new Inspector(); var window = Create(inspector, new SavedWorkspaceCatalog());
        inspector.Failures[A] = new InspectionException("not_found", "The selected path does not exist.");
        try
        {
            var first = window.OpenExternalAsync(new LaunchRequest(A));
            var second = window.OpenExternalAsync(new LaunchRequest(B));
            window.Show();
            await Task.WhenAll(first, second);
            inspector.Calls.Test().Be(2);
            ((RepositoryTab)Tabs(window).Items.Single()!).Root.Test().Be(B);
        }
        finally { window.Close(); }
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 200 && !condition(); attempt++) await Task.Delay(10);
        condition().Test().BeTrue();
    }

    private sealed class Themes : IThemePreferenceStore { public string? Load() => "dark"; public bool Save(string themeId) => true; }

    private sealed class Inspector : IInspectionService
    {
        public int Calls;
        public Exception? Failure;
        public Dictionary<string, Exception> Failures { get; } = [];
        public Dictionary<string, TaskCompletionSource> Gates { get; } = [];
        public TaskCompletionSource Gate(string path) => Gates[path] = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<RepositorySnapshot> InspectAsync(string path, CancellationToken cancellationToken = default)
        {
            Calls++;
            if ((Failure ?? Failures.GetValueOrDefault(path)) is { } error) return Task.FromException<RepositorySnapshot>(error);
            var snapshot = new RepositorySnapshot(path, null, [new("sample.txt", null, ".", "M")]);
            return Gates.TryGetValue(path, out var gate) ? Gated(gate, snapshot, cancellationToken) : Task.FromResult(snapshot);
        }
        // Like a real Git inspection, a held inspection observes cancellation.
        private static async Task<RepositorySnapshot> Gated(TaskCompletionSource gate, RepositorySnapshot snapshot, CancellationToken cancellationToken)
        { await gate.Task.WaitAsync(cancellationToken); return snapshot; }
        public Task<FileDiff> DiffAsync(string repository, string path, Comparison comparison, CancellationToken cancellationToken = default, DiffOptions? options = null) =>
            Task.FromResult(new FileDiff(path, comparison, "diff --git a/sample.txt b/sample.txt\n--- a/sample.txt\n+++ b/sample.txt\n@@ -1 +1 @@\n-old\n+new\n", false,
                [new("@@ -1 +1 @@", [new(DiffLineKind.Removed, 1, null, "old"), new(DiffLineKind.Added, null, 1, "new")])]));
    }
}
