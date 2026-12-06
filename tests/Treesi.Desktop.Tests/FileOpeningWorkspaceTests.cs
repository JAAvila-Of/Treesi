using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Interactivity;
using AvaloniaEdit;
using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Application;
using Treesi.Desktop.Appearance;
using Treesi.Desktop.Launch;
using Treesi.Desktop.Workspaces;
using Treesi.Domain;

namespace Treesi.Desktop.Tests;

// Opening one specific file by any route shows that file's comparison, as dropping it does. Opening a folder still starts
// in the graph.
[TestFixture]
public sealed class FileOpeningWorkspaceTests
{
    private static T Get<T>(MainWindow window, string name) where T : Control => window.FindControl<T>(name)!;
    private static void Click(MainWindow window, string name) => Get<Button>(window, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 200 && !condition(); attempt++) await Task.Delay(10);
        condition().Test().BeTrue();
    }

    private static bool ShowsGraph(MainWindow window) => Get<Control>(window, "GraphFrame").IsVisible && !Get<Control>(window, "WorkspaceFrame").IsVisible;

    private static bool ShowsComparisonOf(MainWindow window, string file) =>
        !Get<Control>(window, "GraphFrame").IsVisible && Get<Control>(window, "WorkspaceFrame").IsVisible
        && Get<TextBlock>(window, "FileTitle").Text == Path.GetFileName(file)
        && Get<TextEditor>(window, "DiffEditor").Text.Contains("+new", StringComparison.Ordinal);

    [AvaloniaTest]
    public async Task OpenFileShowsTheFilesComparisonWhileOpenFolderShowsTheGraph()
    {
        using var fixture = new Fixture(); var picker = new Picker(); var window = fixture.Window(picker: picker);
        try
        {
            window.Show();
            picker.Folder = fixture.Root;
            Click(window, "OpenFolderButton");
            await WaitUntil(() => ShowsGraph(window) && fixture.Inspector.Paths.Count == 1);
            await window.PendingInspection;

            picker.File = fixture.File;
            Click(window, "OpenFileButton");
            await WaitUntil(() => ShowsComparisonOf(window, fixture.File));
            fixture.Inspector.Paths.Last().Test().Be(fixture.File);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task LaunchingWithAFileShowsItsComparison()
    {
        using var fixture = new Fixture(); var window = fixture.Window(initialPath: fixture.File);
        try
        {
            window.Show();
            await window.PendingStartup; await window.PendingInspection;
            ShowsComparisonOf(window, fixture.File).Test().BeTrue();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task LaunchingWithAFolderShowsTheGraph()
    {
        using var fixture = new Fixture(); var window = fixture.Window(initialPath: fixture.Root);
        try
        {
            window.Show();
            await window.PendingStartup; await window.PendingInspection;
            ShowsGraph(window).Test().BeTrue();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task AForwardedFileShowsItsComparisonWhileAForwardedFolderShowsTheGraph()
    {
        using var fixture = new Fixture(); var window = fixture.Window();
        try
        {
            window.Show();
            await window.OpenExternalAsync(new LaunchRequest(fixture.Root)); await window.PendingInspection;
            ShowsGraph(window).Test().BeTrue();

            await window.OpenExternalAsync(new LaunchRequest(fixture.File)); await window.PendingInspection;
            ShowsComparisonOf(window, fixture.File).Test().BeTrue();
        }
        finally { window.Close(); }
    }

    private sealed class Themes : IThemePreferenceStore { public string? Load() => "dark"; public bool Save(string themeId) => true; }

    private sealed class Picker : IRepositoryFolderPicker
    {
        public string? Folder; public string? File;
        public Task<string?> PickAsync(string title) => Task.FromResult(Folder);
        public Task<string?> PickFileAsync(string title) => Task.FromResult(File);
    }

    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "treesi-open-file-" + Guid.NewGuid().ToString("N"));
        public string File => Path.Combine(Root, "review.cs");
        public Inspector Inspector { get; }
        public Fixture() { Directory.CreateDirectory(Root); System.IO.File.WriteAllText(File, "changed"); System.IO.File.WriteAllText(Path.Combine(Root, "other.cs"), "changed"); Inspector = new(Root); }
        public MainWindow Window(string? initialPath = null, IRepositoryFolderPicker? picker = null) =>
            new(Inspector, initialPath, new ThemeController(Avalonia.Application.Current!, new Themes()), graphs: new Graphs(), folderPicker: picker) { Width = 900, Height = 560 };
        public void Dispose() => Directory.Delete(Root, recursive: true);
    }

    private sealed class Graphs : IGraphService
    {
        public Task<CommitGraphPage> ReadAsync(string repository, GraphQuery query, CancellationToken cancellationToken = default) =>
            Task.FromResult(new CommitGraphPage(new(repository, [new string('1', 40)], [new("refs/heads/main", new string('1', 40), "branch")], query.Reference),
                [new GraphCommit(new string('1', 40), [], "feat: example", "Treesi Example", "2026-01-10T12:00:00Z")], query.Limit, false, false));
    }

    private sealed class Inspector(string root) : IInspectionService
    {
        public List<string> Paths { get; } = [];
        public Task<RepositorySnapshot> InspectAsync(string path, CancellationToken cancellationToken = default)
        {
            Paths.Add(path);
            // The other file is listed first, so only the opened file's own selection can put it in the comparison.
            return Task.FromResult(new RepositorySnapshot(root, path == root ? null : Path.GetFileName(path), [new("other.cs", null, ".", "M"), new("review.cs", null, ".", "M")]));
        }
        public Task<FileDiff> DiffAsync(string repository, string path, Comparison comparison, CancellationToken cancellationToken = default, DiffOptions? options = null) =>
            Task.FromResult(new FileDiff(path, comparison, "diff --git a/example b/example\n--- a/example\n+++ b/example\n@@ -1 +1 @@\n-old\n+new\n", false,
                [new("@@ -1 +1 @@", [new(DiffLineKind.Removed, 1, null, "old"), new(DiffLineKind.Added, null, 1, "new")])]));
    }
}
