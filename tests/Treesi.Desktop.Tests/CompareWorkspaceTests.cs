using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Application;
using Treesi.Desktop.Appearance;
using Treesi.Domain;

namespace Treesi.Desktop.Tests;

[TestFixture]
public sealed class CompareWorkspaceTests
{
    private static readonly string Root = Path.Combine(Path.GetPathRoot(Path.GetTempPath())!, "compare-workspace");
    private static readonly string A = new('a', 40), B = new('b', 40);
    private static T Get<T>(Window window, string name) where T : Control => window.FindControl<T>(name)!;
    private static void Click(Window window, string name) => Get<Button>(window, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void Frame(Window window, string? file = null)
    {
        using var frame = window.CaptureRenderedFrame();
        if (file is not null && Environment.GetEnvironmentVariable("TREESI_RENDER_OUTPUT") is { Length: > 0 } directory)
        { Directory.CreateDirectory(directory); frame!.Save(Path.Combine(directory, file), new Avalonia.Media.Imaging.PngBitmapEncoderOptions()); }
    }
    private static MainWindow Create(Revisions revisions, Commits commits, History history, string theme = "dark") =>
        new(new Working(), null, new ThemeController(Avalonia.Application.Current!, new Themes(theme)), revisions: revisions, history: history, graphs: new Graphs(), comparisonHistory: commits) { Width = 900, Height = 560 };

    [AvaloniaTest, TestCase("dark"), TestCase("light")]
    public async Task HeaderAndCompareUseTheLeftEndpointStackAndExpandableFiles(string theme)
    {
        var revisions = new Revisions(); var commits = new Commits(); var history = new History(); var window = Create(revisions, commits, history, theme);
        try
        {
            window.Show(); await window.OpenRepositoryAsync(Root); Get<CheckBox>(window, "ReduceMotionToggle").IsChecked = true;
            Frame(window, "compare-header-" + theme + ".png");
            Get<TextBlock>(window, "RepositoryName").FontSize.Test().Be(17d);
            Get<TextBlock>(window, "SelectedBranchName").Text.Test().Be("main");
            var branchHeader = Get<Control>(window, "SelectedBranchHeader");
            branchHeader.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == "Branch").FontSize.Test().BeLessThan(14d);
            var actions = Get<Control>(window, "WorkspaceHeader").GetVisualDescendants().OfType<Button>()
                .Where(button => button.IsEffectivelyVisible).Select(button => button.Name).ToArray();
            actions.SequenceEqual(["WorktreesButton", "RecentChangesButton", "GraphViewButton", "CompareRevisionsButton", "BrowseFilesViewButton"]).Test().BeTrue();
            Get<Button>(window, "RecentLocationButton").IsVisible.Test().BeFalse();
            Click(window, "CompareRevisionsButton"); await window.PendingInspection; Frame(window, "compare-dialog-" + theme + ".png");
            foreach (var name in new[] { "ComparisonTypeSelector", "BaseRevisionInput", "TargetRevisionInput", "RevisionModeSelector" }) { Get<SearchablePicker>(window, name).IsEffectivelyVisible.Test().BeTrue(); Get<SearchablePicker>(window, name).IsDropDownOpen.Test().BeFalse(); }
            Get<SearchablePicker>(window, "ComparisonTypeSelector").SelectedIndex = 0; await window.PendingInspection;
            Get<SearchablePicker>(window, "BaseRevisionInput").SelectedIndex = 0; Get<SearchablePicker>(window, "TargetRevisionInput").SelectedIndex = 1;
            Click(window, "ApplyRevisionButton"); await window.PendingInspection;
            Get<Control>(window, "SelectedBranchName").IsVisible.Test().BeFalse();
            branchHeader.IsVisible.Test().BeFalse();
            Get<TextBlock>(window, "ComparisonBaseName").Text.Test().Be("main"); Get<TextBlock>(window, "ComparisonTargetName").Text.Test().Be("feature");
            var tree = Get<FileTreeView>(window, "ChangedFiles"); tree.FileItems.Count.Test().Be(3);
            var folder = tree.Items.Cast<ChangedFileItem>().Single(item => item.IsDirectory);
            Frame(window);
            tree.GetVisualDescendants().OfType<TreeViewItem>().Any().Test().BeTrue();
            folder.Children.Count.Test().Be(2); folder.IsExpanded = false; Frame(window);
            tree.SelectedFile!.Path.Test().Be("src/core/change.cs");
            folder.IsExpanded = true; Avalonia.Threading.Dispatcher.UIThread.RunJobs(); Frame(window, "compare-workspace-" + theme + ".png");
            tree.GetVisualDescendants().OfType<TreeViewItem>().Single(item => ReferenceEquals(item.DataContext, folder)).IsExpanded.Test().BeTrue();
            var left = Get<Control>(window, "ComparisonEndpoints").TranslatePoint(default, window)!.Value;
            var code = Get<Control>(window, "DiffSurface").TranslatePoint(default, window)!.Value;
            (left.X < code.X).Test().BeTrue();
            (Get<Control>(window, "DiffSurface").Bounds.Height >= Get<Control>(window, "WorkspaceColumns").Bounds.Height * .80).Test().BeTrue();
            Get<TabStrip>(window, "ComparisonNavigationTabs").SelectedIndex = 0; Frame(window, "compare-commits-" + theme + ".png");
            Get<ListBox>(window, "ComparisonCommits").Items.Count.Test().Be(1); tree.IsVisible.Test().BeFalse();
            var resolves = revisions.Resolves; Click(window, "SwapComparisonButton"); await window.PendingInspection;
            revisions.Resolves.Test().Be(resolves); Get<TextBlock>(window, "ComparisonBaseName").Text.Test().Be("feature");
            Get<TextBlock>(window, "ComparisonTargetName").Text.Test().Be("main"); commits.Queries.Last().Endpoints.TargetCommitId.Test().Be(A);
            revisions.Diffs.Last().TargetCommitId.Test().Be(A);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task CommitChoicesCanComeFromDifferentBranchesAndTagsAreFiltered()
    {
        var revisions = new Revisions(); var history = new History(); var window = Create(revisions, new Commits(), history);
        try
        {
            window.Show(); await window.OpenRepositoryAsync(Root); Click(window, "CompareRevisionsButton"); await window.PendingInspection;
            Get<SearchablePicker>(window, "ComparisonTypeSelector").SelectedIndex = 2; await window.PendingInspection;
            Get<SearchablePicker>(window, "BaseRevisionInput").ItemsSource!.Cast<RevisionOption>().All(item => item.Value.StartsWith("refs/tags/", StringComparison.Ordinal)).Test().BeTrue();
            Get<SearchablePicker>(window, "ComparisonTypeSelector").SelectedIndex = 3; await window.PendingInspection;
            Get<Control>(window, "ComparisonBranchPickers").IsVisible.Test().BeTrue();
            history.Starts.Contains("refs/heads/main").Test().BeTrue(); history.Starts.Contains("refs/heads/feature").Test().BeTrue();
            var from = Get<SearchablePicker>(window, "BaseRevisionInput"); var to = Get<SearchablePicker>(window, "TargetRevisionInput");
            from.ItemsSource!.Cast<RevisionOption>().All(item => RevisionEndpoints.IsCommitId(item.Value)).Test().BeTrue();
            from.IsDropDownOpen = true; Frame(window);
            var suggestions = from.GetVisualDescendants().OfType<Popup>().Single().Child!;
            suggestions.GetVisualDescendants().OfType<TextBox>().Single().Text = "Feature author";
            Avalonia.Threading.Dispatcher.UIThread.RunJobs(); Frame(window);
            suggestions.GetVisualDescendants().OfType<ListBox>().Single().Items.Count.Test().Be(1);
            from.IsDropDownOpen = false;
            Get<SearchablePicker>(window, "ComparisonBaseBranch").SelectedIndex = 0; await window.PendingInspection;
            Get<SearchablePicker>(window, "ComparisonTargetBranch").SelectedIndex = 1; await window.PendingInspection;
            from.ItemsSource!.Cast<RevisionOption>().Single().Value.Test().Be(A);
            to.ItemsSource!.Cast<RevisionOption>().Single().Value.Test().Be(B);
            Click(window, "ApplyRevisionButton"); await window.PendingInspection;
            (revisions.Last!.Base == A && revisions.Last.Target == B).Test().BeTrue();
            Get<TextBlock>(window, "ComparisonBaseId").Text.Test().Be(A[..12]);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task SearchableTypeCanBeChosenWithTheKeyboardAndWorkingChangesStayInCompare()
    {
        var window = Create(new Revisions(), new Commits(), new History());
        try
        {
            window.Show(); await window.OpenRepositoryAsync(Root);
            Click(window, "CompareRevisionsButton"); await window.PendingInspection; Frame(window);
            var picker = Get<SearchablePicker>(window, "ComparisonTypeSelector");
            picker.Focus(); picker.IsDropDownOpen = true; Frame(window);
            picker.GetVisualDescendants().OfType<Popup>().Single().Child!.GetVisualDescendants().OfType<TextBox>().Single().Text = "Working tree";
            await Task.Delay(150); Avalonia.Threading.Dispatcher.UIThread.RunJobs(); Frame(window);
            window.KeyPress(Avalonia.Input.Key.Down, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.None, null);
            window.KeyRelease(Avalonia.Input.Key.Down, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.None, null);
            window.KeyPress(Avalonia.Input.Key.Enter, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.None, null);
            window.KeyRelease(Avalonia.Input.Key.Enter, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.None, null);
            await window.PendingInspection; Frame(window);
            picker.SelectedIndex.Test().Be(5);
            Get<Button>(window, "ChangesViewButton").IsEffectivelyVisible.Test().BeTrue();
            Click(window, "ChangesViewButton"); await window.PendingInspection;
            Get<Control>(window, "RevisionPanel").IsVisible.Test().BeFalse();
            Get<TextBlock>(window, "ComparisonBaseName").Text.Test().Be("Index");
            Get<TextBlock>(window, "ComparisonTargetName").Text.Test().Be("Working tree");
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task OpeningTheTypePickerShowsEveryChoiceAndTypingFiltersThePopup()
    {
        var window = Create(new Revisions(), new Commits(), new History());
        try
        {
            window.Show(); await window.OpenRepositoryAsync(Root);
            Click(window, "CompareRevisionsButton"); await window.PendingInspection; Frame(window);
            var picker = Get<SearchablePicker>(window, "ComparisonTypeSelector");
            picker.Focus(); picker.IsDropDownOpen = true;
            await Task.Delay(150); Avalonia.Threading.Dispatcher.UIThread.RunJobs(); Frame(window);
            var popup = picker.GetVisualDescendants().OfType<Popup>().Single();
            var choices = popup.Child!.GetVisualDescendants().OfType<ListBox>().Single();
            choices.Items.Count.Test().Be(6);
            picker.Text.Test().Be("Any revision");
            popup.Child!.GetVisualDescendants().OfType<TextBox>().Single().Text = "comm";
            await Task.Delay(150); Avalonia.Threading.Dispatcher.UIThread.RunJobs(); Frame(window);
            choices.Items.Count.Test().Be(2);
            picker.SelectedIndex = 2; picker.IsDropDownOpen = false;
            Get<TextBlock>(window, "ComparisonDraftNotice").Focus();
            picker.Focus(); picker.IsDropDownOpen = true;
            await Task.Delay(150); Avalonia.Threading.Dispatcher.UIThread.RunJobs(); Frame(window);
            choices.Items.Count.Test().Be(6);
            picker.Text.Test().Be("Tags");
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task OpeningCompareKeepsFocusOnTheSurfaceUntilKeyboardNavigationIsRequested()
    {
        var window = Create(new Revisions(), new Commits(), new History());
        try
        {
            window.Show(); await window.OpenRepositoryAsync(Root);
            Click(window, "CompareRevisionsButton"); await window.PendingInspection;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs(); Frame(window);
            Get<Border>(window, "RevisionPanel").IsFocused.Test().BeTrue();
            Get<SearchablePicker>(window, "BaseRevisionInput").IsKeyboardFocusWithin.Test().BeFalse();
            foreach (var name in new[] { "ComparisonTypeSelector", "BaseRevisionInput", "TargetRevisionInput", "RevisionModeSelector" }) Get<SearchablePicker>(window, name).IsDropDownOpen.Test().BeFalse();
            window.KeyPress(Avalonia.Input.Key.Tab, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.None, null);
            window.KeyRelease(Avalonia.Input.Key.Tab, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.None, null);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs(); Frame(window);
            Get<SearchablePicker>(window, "ComparisonTypeSelector").IsKeyboardFocusWithin.Test().BeTrue();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task SwitchingTabsRestoresComparisonCommitsAndFolderStateWithoutRereadingTheRange()
    {
        var revisions = new Revisions(); var commits = new Commits(); var window = Create(revisions, commits, new History());
        try
        {
            window.Show(); await window.OpenRepositoryAsync(Root); Click(window, "CompareRevisionsButton"); await window.PendingInspection;
            Get<SearchablePicker>(window, "BaseRevisionInput").Text = "main"; Get<SearchablePicker>(window, "TargetRevisionInput").Text = "feature";
            Click(window, "ApplyRevisionButton"); await window.PendingInspection;
            Get<TabStrip>(window, "ComparisonNavigationTabs").SelectedIndex = 0;
            await window.OpenRepositoryAsync(Root + "-other"); var reads = commits.Queries.Count;
            var tabs = Get<TabStrip>(window, "RepositoryTabs"); tabs.SelectedItem = tabs.Items.Cast<Treesi.Desktop.Workspaces.RepositoryTab>().Single(tab => tab.Root == Root);
            commits.Queries.Count.Test().Be(reads); Get<TabStrip>(window, "ComparisonNavigationTabs").SelectedIndex.Test().Be(0);
            Get<ListBox>(window, "ComparisonCommits").Items.Count.Test().Be(1); Get<TextBlock>(window, "ComparisonTargetName").Text.Test().Be("feature");
        }
        finally { window.Close(); }
    }

    private sealed class Themes(string theme) : IThemePreferenceStore { public string? Load() => theme; public bool Save(string value) => true; }
    private sealed class Working : IInspectionService
    {
        public Task<RepositorySnapshot> InspectAsync(string path, CancellationToken cancellationToken = default) => Task.FromResult(new RepositorySnapshot(path, "src/core/change.cs", [new("src/core/change.cs", null, ".", "M")]));
        public Task<FileDiff> DiffAsync(string repository, string path, Comparison comparison, CancellationToken cancellationToken = default, DiffOptions? options = null) => Task.FromResult(new FileDiff(path, comparison, "-old\n+new", false, []));
    }
    private sealed class Graphs : IGraphService
    {
        public Task<CommitGraphPage> ReadAsync(string repository, GraphQuery query, CancellationToken cancellationToken = default) => Task.FromResult(new CommitGraphPage(new(repository, [A], [new("refs/heads/main", A, "branch", true)], "refs/heads/main"), [new(A, [], "Initial", "Author", "2026-01-01")], 200, false, false));
    }
    private sealed class History : IHistoryService
    {
        public List<string> Starts = [];
        public Task<HistoryPage> PageAsync(string repository, HistoryQuery query, CancellationToken cancellationToken = default)
        {
            Starts.Add(query.Start); var feature = query.Start.Contains("feature", StringComparison.Ordinal); var id = feature ? B : A;
            return Task.FromResult(new HistoryPage(repository, id, query.Path, query.Offset, query.Limit, [new(id, feature ? "Feature commit" : "Main commit", feature ? "Feature author" : "Main author", "2026-01-01")], null));
        }
        public Task<CommitDetail> CommitAsync(string repository, string revision, CancellationToken cancellationToken = default) => Task.FromResult(new CommitDetail(repository, revision, [A], "Author", "Author", "Message"));
    }
    private sealed class Revisions : IRevisionService
    {
        public int Resolves; public RevisionSelection? Last; public List<RevisionEndpoints> Diffs = [];
        public Task<RevisionReferences> ReferencesAsync(string repository, CancellationToken cancellationToken = default) => Task.FromResult(new RevisionReferences([new("refs/heads/main", A, "branch"), new("refs/heads/feature", B, "branch"), new("refs/tags/v1", A, "tag"), new("refs/tags/v2", B, "tag")], false));
        public Task<RevisionEndpoints> ResolveAsync(string repository, RevisionSelection selection, CancellationToken cancellationToken = default)
        { Resolves++; Last = selection; return Task.FromResult(new RevisionEndpoints(repository, selection.Base, selection.Base == B ? B : A, selection.Target, selection.Target == A ? A : B, selection.Base == B ? B : A, selection.Mode)); }
        public Task<RevisionComparison> CompareAsync(RevisionEndpoints endpoints, CancellationToken cancellationToken = default) => Task.FromResult(new RevisionComparison(endpoints, [new("src/core/change.cs", "M"), new("src/ui/button.axaml", "M"), new("README.md", "M")]));
        public Task<FileDiff> DiffAsync(RevisionEndpoints endpoints, string path, DiffOptions? options = null, CancellationToken cancellationToken = default) { Diffs.Add(endpoints); return Task.FromResult(new FileDiff(path, Comparison.Revisions, "-old\n+new", false, [], Revisions: endpoints)); }
    }
    private sealed class Commits : IComparisonHistoryService
    {
        public List<ComparisonHistoryQuery> Queries = [];
        public Task<ComparisonHistoryPage> ReadAsync(ComparisonHistoryQuery query, CancellationToken cancellationToken = default)
        { Queries.Add(query); return Task.FromResult(new ComparisonHistoryPage(query.Endpoints, query.Offset, query.Limit, [new(query.Endpoints.TargetCommitId, "Target change", "Author", "2026-01-01")], null)); }
    }
}
