using Avalonia;
using Avalonia.Threading;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Application;
using Treesi.Desktop.Appearance;
using Treesi.Desktop.Graph;
using Treesi.Desktop.Workspaces;
using Treesi.Domain;

namespace Treesi.Desktop.Tests;

[TestFixture]
public sealed class GraphWorkspaceTests
{
    private static readonly string Root = Path.Combine(Path.GetPathRoot(Path.GetTempPath())!, "workspace", "treesi");
    private static string Id(int number) => number.ToString("x40");
    private static T Get<T>(Window window, string name) where T : Control => window.FindControl<T>(name)!;
    private static void Click(Window window, string name) => Get<Button>(window, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static MainWindow Create(IGraphService graphs, History? history = null, Revisions? revisions = null, string theme = "dark") => new(new Working(), null,
        new ThemeController(Avalonia.Application.Current!, new Preferences(theme)), revisions: revisions ?? new(), history: history ?? new(), graphs: graphs);

    [AvaloniaTest]
    public async Task DeferredReferencesDoNotBlockTheGraphOrReplaceItsSelection()
    {
        var delayed = new TaskCompletionSource<GraphScope?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var graphs = new Graphs { DelayedReferences = delayed };
        var window = Create(graphs);
        try
        {
            window.Show();
            await window.OpenRepositoryAsync(Root);
            graphs.Queries.Single().DeferReferences.Test().BeTrue();
            var commits = Get<ListBox>(window, "GraphCommits");
            commits.Items.Count.Test().Be(200);
            Get<Control>(window, "RepositoryLoading").IsVisible.Test().BeFalse();
            Get<ListBox>(window, "GraphReferences").Items.OfType<GraphReferenceChoice>().Count().Test().Be(3);
            commits.SelectedIndex = 2;
            var current = (GraphRow)commits.SelectedItem!;
            var seed = graphs.ReferenceSeed!;
            var refs = seed.References.Concat(Enumerable.Range(0, 63)
                .Select(index => new GraphReference($"refs/heads/review-{index:D3}", current.Commit.CommitId, "branch"))).ToArray();
            delayed.SetResult(seed with { References = refs });
            await window.PendingGraphReferences;
            Get<ListBox>(window, "GraphReferences").Items.OfType<GraphReferenceChoice>().Count().Test().Be(66);
            ((GraphRow)commits.SelectedItem!).Commit.CommitId.Test().Be(current.Commit.CommitId);
            ((GraphRow)commits.SelectedItem!).Badges.Count.Test().Be(63);
            graphs.Queries.Count.Test().Be(1);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task OpeningStartsAtTheCurrentBranchAndReadsDiffOnlyWhenChangesIsChosen()
    {
        var working = new Working(); var graphs = new Graphs { Decorated = true };
        var window = new MainWindow(working, null, new ThemeController(Avalonia.Application.Current!, new Preferences("dark")), graphs: graphs);
        try
        {
            window.Show(); await window.OpenRepositoryAsync(Root);
            Get<Control>(window, "GraphFrame").IsVisible.Test().BeTrue(); Get<Control>(window, "WorkspaceFrame").IsVisible.Test().BeFalse();
            graphs.Queries.Single().Reference.Test().Be("HEAD"); working.DiffReads.Test().Be(0);
            Get<TextBox>(window, "GraphStartInput").Text.Test().Be("refs/heads/main");
            ((GraphRow)Get<ListBox>(window, "GraphCommits").SelectedItem!).Commit.CommitId.Test().Be(Id(1000));
            Get<TextBlock>(window, "OperationStatus").Text.Test().Be("Local graph · read-only");
            Click(window, "ChangesViewButton"); await window.PendingInspection;
            working.DiffReads.Test().Be(1); Get<Control>(window, "WorkspaceFrame").IsVisible.Test().BeTrue();
            Click(window, "RefreshButton"); await window.PendingInspection;
            working.DiffReads.Test().Be(2); graphs.Queries.Count.Test().Be(1); Get<Control>(window, "GraphFrame").IsVisible.Test().BeFalse();
            await window.OpenRepositoryAsync(Root + "-other");
            Get<Control>(window, "GraphFrame").IsVisible.Test().BeTrue(); working.DiffReads.Test().Be(2);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    [TestCase("dark")]
    [TestCase("light")]
    public async Task GraphDominatesCompactWindowVirtualizesAndReturnsFromReview(string theme)
    {
        var graphs = new Graphs(); var revisions = new Revisions(); var window = Create(graphs, revisions: revisions, theme: theme);
        window.Width = 900; window.Height = 560;
        try
        {
            window.Show(); await window.OpenRepositoryAsync(Root); graphs.Queries.Count.Test().Be(1);
            graphs.Queries.Single().Reference.Test().Be("HEAD"); Get<Control>(window, "GraphFrame").IsVisible.Test().BeTrue();
            Click(window, "GraphViewButton"); await window.PendingInspection;
            var list = Get<ListBox>(window, "GraphCommits"); list.Items.Count.Test().Be(200);
            using (window.CaptureRenderedFrame()) { }
            (list.GetVisualDescendants().OfType<ListBoxItem>().Count() < 40).Test().BeTrue();
            var body = Get<Control>(window, "GraphFrame").Bounds;
            (list.Bounds.Height >= body.Height * .80).Test().BeTrue();
            (list.Bounds.Width * list.Bounds.Height >= body.Width * body.Height * .60).Test().BeTrue();
            foreach (var name in new[] { "GraphStartInput", "GraphRefreshButton", "GraphFindInput", "MoreGraphButton" })
            {
                var control = Get<Control>(window, name); var point = control.TranslatePoint(default, window)!.Value;
                (point.X >= 0 && point.X + control.Bounds.Width <= window.ClientSize.Width + 1).Test().BeTrue();
            }
            SaveFrame(window, $"graph-{theme}-compact.png");
            list.SelectedIndex = 80; list.ScrollIntoView(list.SelectedItem!);
            using (window.CaptureRenderedFrame()) { }
            var offset = list.FindDescendantOfType<ScrollViewer>()!.Offset.Y;
            var selected = (GraphRow)list.SelectedItem!;
            // The toolbar no longer carries Details or Review; Space on a commit shows its details.
            window.FindControl<Button>("GraphDetailsButton").Test().BeNull();
            window.FindControl<Button>("GraphReviewButton").Test().BeNull();
            PressOnSelectedCommit(window, Key.Space); Get<TextBlock>(window, "GraphCommitIdentity").Text.Test().Be(selected.Commit.CommitId);
            Click(window, "ReviewGraphCommitButton"); await window.PendingInspection;
            revisions.Diffs.Last().TargetCommitId.Test().Be(selected.Commit.CommitId);
            Get<Control>(window, "GraphFrame").IsVisible.Test().BeFalse();
            Click(window, "BackToGraphButton"); Get<Control>(window, "GraphFrame").IsVisible.Test().BeTrue();
            using (window.CaptureRenderedFrame()) { }
            (Math.Abs(list.FindDescendantOfType<ScrollViewer>()!.Offset.Y - offset) < 1).Test().BeTrue();
            ((GraphRow)list.SelectedItem!).Commit.CommitId.Test().Be(selected.Commit.CommitId); graphs.Queries.Count.Test().Be(1);
            Click(window, "MoreGraphButton"); await window.PendingInspection;
            graphs.Queries.Last().Scope.Test().NotBeNull(); list.Items.Count.Test().Be(400);
            ((GraphRow)list.SelectedItem!).Commit.CommitId.Test().Be(selected.Commit.CommitId);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task LateGraphOrCommitCannotReplaceAnotherRepositoryAndTabsRestoreWithoutRead()
    {
        var graphs = new Graphs(); var history = new History(); var revisions = new Revisions(); var window = Create(graphs, history, revisions);
        try
        {
            window.Show(); await window.OpenRepositoryAsync(Root); Click(window, "GraphViewButton"); await window.PendingInspection;
            Get<ListBox>(window, "GraphCommits").SelectedIndex = 8;
            Get<TextBox>(window, "GraphReferenceFilter").Text = "main";
            history.Delayed = new(); PressOnSelectedCommit(window, Key.Enter); var reviewing = window.PendingInspection;
            await window.OpenRepositoryAsync(Root + "-other"); history.Delayed.SetResult(History.Detail(Root, Id(992))); await reviewing;
            revisions.Diffs.Count.Test().Be(0);
            Get<TextBox>(window, "GraphReferenceFilter").Text.Test().Be("");
            Get<TabStrip>(window, "RepositoryTabs").SelectedItem = Get<TabStrip>(window, "RepositoryTabs").Items.Cast<RepositoryTab>().Single(tab => tab.Root == Root);
            Get<Control>(window, "GraphFrame").IsVisible.Test().BeTrue();
            Get<ListBox>(window, "GraphCommits").SelectedIndex.Test().Be(8);
            Get<TextBox>(window, "GraphReferenceFilter").Text.Test().Be("main"); graphs.Queries.Count.Test().Be(2);
            var delayed = graphs.Delayed = new(); Click(window, "GraphRefreshButton"); var loading = window.PendingInspection;
            graphs.Delayed = null;
            await window.OpenRepositoryAsync(Root + "-other"); delayed.SetResult(Graphs.Page(Root, new())); await loading;
            Get<Control>(window, "GraphFrame").IsVisible.Test().BeTrue(); Get<TextBlock>(window, "RepositoryName").Text.Test().Be("treesi-other");
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    [TestCase("dark")]
    [TestCase("light")]
    public async Task GraphColumnResizesDownToOneNodeAndPinsLanesThatDoNotFit(string theme)
    {
        var window = Create(new WideGraphs(), theme: theme);
        window.Width = 900; window.Height = 560;
        try
        {
            window.Show(); await window.OpenRepositoryAsync(Root);
            Click(window, "GraphViewButton"); await window.PendingInspection;
            Get<CheckBox>(window, "ReduceMotionToggle").IsChecked = true;
            using (window.CaptureRenderedFrame()) { }
            var list = Get<ListBox>(window, "GraphCommits");
            (list.GetVisualDescendants().OfType<ListBoxItem>().Count() < 40).Test().BeTrue();
            var lane = list.GetVisualDescendants().OfType<GraphLaneCanvas>().First();
            lane.Bounds.Width.Test().Be(GraphLayout.DefaultColumnWidth);
            var headings = Get<Grid>(window, "GraphColumnHeadings");
            var commitColumn = list.GetVisualDescendants().OfType<TextBlock>().First(text => text.Text == "Parallel history 0");
            var commitBefore = commitColumn.TranslatePoint(default, window)!.Value.X;

            var grip = Get<Border>(window, "GraphColumnGrip");
            var start = grip.TranslatePoint(new Point(grip.Bounds.Width / 2, grip.Bounds.Height / 2), window)!.Value;
            window.MouseMove(start); window.MouseDown(start, MouseButton.Left);
            window.MouseMove(start - new Vector(120, 0)); window.MouseUp(start - new Vector(120, 0), MouseButton.Left);
            using (window.CaptureRenderedFrame()) { }
            lane.Bounds.Width.Test().Be(GraphLayout.DefaultColumnWidth - 120);
            headings.ColumnDefinitions[1].ActualWidth.Test().Be(lane.Bounds.Width);
            (commitBefore - commitColumn.TranslatePoint(default, window)!.Value.X).Test().Be(120d);
            // The 24th lane is far beyond the column, so its node sits on the trailing edge.
            GraphLaneCanvas.LaneX(23, lane.Bounds.Width).Test().Be(lane.Bounds.Width - GraphLayout.LaneInset);

            grip.Focus().Test().BeTrue();
            Press(window, Key.Home); using (window.CaptureRenderedFrame()) { }
            lane.Bounds.Width.Test().Be(GraphLayout.MinimumColumnWidth);
            Press(window, Key.Left); using (window.CaptureRenderedFrame()) { }
            lane.Bounds.Width.Test().Be(GraphLayout.MinimumColumnWidth);
            Press(window, Key.Right); using (window.CaptureRenderedFrame()) { }
            lane.Bounds.Width.Test().Be(GraphLayout.MinimumColumnWidth + GraphLayout.LaneSpacing);
            Press(window, Key.End); using (window.CaptureRenderedFrame()) { }
            var fit = GraphLayout.LaneInset * 2 + GraphLayout.LaneSpacing * 23;
            lane.Bounds.Width.Test().Be(fit);
            SaveFrame(window, $"graph-{theme}-fitted-lanes.png");

            // The chosen width survives reading the graph again and switching tabs.
            Press(window, Key.Home); Press(window, Key.Right); Press(window, Key.Right);
            Click(window, "GraphRefreshButton"); await window.PendingInspection;
            using (window.CaptureRenderedFrame()) { }
            list.GetVisualDescendants().OfType<GraphLaneCanvas>().First().Bounds.Width.Test().Be(GraphLayout.MinimumColumnWidth + 2 * GraphLayout.LaneSpacing);
            SaveFrame(window, $"graph-{theme}-pinned-lanes.png");
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task ResizingTheGraphColumnAnimatesUnlessMotionIsReduced()
    {
        var window = Create(new WideGraphs());
        try
        {
            window.Show(); await window.OpenRepositoryAsync(Root);
            Get<CheckBox>(window, "ReduceMotionToggle").IsChecked = false;
            using (window.CaptureRenderedFrame()) { }
            var grip = Get<Border>(window, "GraphColumnGrip"); grip.Focus();
            var content = Get<Control>(window, "GraphContent");
            Press(window, Key.Home);
            var pending = window.PendingGraphColumn;
            pending.IsCompleted.Test().BeFalse();
            var widths = new List<double>();
            for (var frame = 0; frame < 400 && !pending.IsCompleted; frame++)
            {
                Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                widths.Add(GraphLaneCanvas.GetColumnWidth(content)); await Task.Delay(2);
            }
            pending.IsCompleted.Test().BeTrue();
            // Intermediate widths show the column easing in rather than jumping.
            widths.Any(width => width > GraphLayout.MinimumColumnWidth + 1 && width < GraphLayout.DefaultColumnWidth - 1).Test().BeTrue();
            GraphLaneCanvas.GetColumnWidth(content).Test().Be(GraphLayout.MinimumColumnWidth);
        }
        finally { window.Close(); }
    }

    /// <summary>Presses a key on the selected commit row, as a person browsing the graph would.</summary>
    private static void PressOnSelectedCommit(Window window, Key key)
    {
        var list = Get<ListBox>(window, "GraphCommits");
        using (window.CaptureRenderedFrame()) { }
        list.ContainerFromIndex(list.SelectedIndex)!.Focus();
        Press(window, key);
    }

    [AvaloniaTest]
    public async Task DoubleClickingACommitReviewsAllItsChanges()
    {
        var history = new History(); var revisions = new Revisions(); var window = Create(new Graphs(), history, revisions);
        try
        {
            window.Show(); await window.OpenRepositoryAsync(Root); Click(window, "GraphViewButton"); await window.PendingInspection;
            Get<CheckBox>(window, "ReduceMotionToggle").IsChecked = true;
            using (window.CaptureRenderedFrame()) { }
            var list = Get<ListBox>(window, "GraphCommits");
            var item = list.ContainerFromIndex(4)!;
            var point = item.TranslatePoint(new Point(item.Bounds.Width / 3, item.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left);
            window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left);
            await window.PendingInspection;
            var row = (GraphRow)list.SelectedItem!;
            list.SelectedIndex.Test().Be(4);
            revisions.Diffs.Last().TargetCommitId.Test().Be(row.Commit.CommitId);
            Get<Control>(window, "GraphFrame").IsVisible.Test().BeFalse();
        }
        finally { window.Close(); }
    }

    private static void Press(Window window, Key key)
    {
        window.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null);
        window.KeyRelease(key, RawInputModifiers.None, PhysicalKey.None, null);
    }
    [AvaloniaTest]
    public async Task ChangedPrefixIsRefusedAndReferenceScopeCanBeNarrowed()
    {
        var graphs = new Graphs(); var window = Create(graphs);
        try
        {
            window.Show(); await window.OpenRepositoryAsync(Root); Click(window, "GraphViewButton"); await window.PendingInspection;
            graphs.ChangePrefix = true; Click(window, "MoreGraphButton"); await window.PendingInspection;
            Get<ListBox>(window, "GraphCommits").Items.Count.Test().Be(200);
            Get<TextBlock>(window, "GraphNotice").Text!.Contains("Previous graph retained", StringComparison.Ordinal).Test().BeTrue();
            graphs.ChangePrefix = false;
            var list = Get<ListBox>(window, "GraphCommits"); list.SelectedIndex = 80; list.ScrollIntoView(list.SelectedItem!);
            using (window.CaptureRenderedFrame()) { }
            var scopes = Get<ListBox>(window, "GraphReferences");
            scopes.SelectedItem = scopes.Items.OfType<GraphReferenceChoice>().Single(item => item.Reference.Name == "refs/heads/main"); await window.PendingInspection;
            graphs.Queries.Last().Reference.Test().Be("refs/heads/main");
            using (window.CaptureRenderedFrame()) { }
            list.SelectedIndex.Test().Be(0);
            list.FindDescendantOfType<ScrollViewer>()!.Offset.Y.Test().Be(0d);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    [TestCase("dark")]
    [TestCase("light")]
    public async Task ReferenceBadgesKeepHeadCurrentBranchAndOverflowDetailsAccessible(string theme)
    {
        var graphs = new Graphs { Decorated = true }; var window = Create(graphs, theme: theme);
        try
        {
            window.Show(); await window.OpenRepositoryAsync(Root);
            Click(window, "GraphViewButton"); await window.PendingInspection;
            var row = (GraphRow)Get<ListBox>(window, "GraphCommits").Items[0]!;
            row.IsHead.Test().BeTrue(); row.Badges.Count.Test().Be(5);
            row.VisibleBadges.Select(item => item.Kind).SequenceEqual(["head", "branch"]).Test().BeTrue();
            row.VisibleBadges.Last().IsCurrent.Test().BeTrue();
            row.HasMoreBadges.Test().BeTrue(); row.MoreBadgesLabel.Test().Be("+3");
            row.AvatarInitials.Test().Be("TE"); row.DetailLine.Contains("Merge", StringComparison.Ordinal).Test().BeTrue();
            row.Tooltip.Contains(row.Commit.CommitId, StringComparison.Ordinal).Test().BeTrue();
            // Badges name their kind with an icon; only HEAD keeps a word.
            row.Badges.Single(badge => badge.Kind == "remote").Icon.Test().Be(ReviewGlyphs.Remote);
            row.Badges.Single(badge => badge.Kind == "tag").Icon.Test().Be(ReviewGlyphs.Tag);
            row.VisibleBadges.Last().Icon.Test().Be(ReviewGlyphs.Branch);
            using (window.CaptureRenderedFrame()) { }
            var badges = Get<ListBox>(window, "GraphCommits").ContainerFromIndex(0)!.GetVisualDescendants().OfType<Border>()
                .Where(border => border.Classes.Contains("graph-reference")).ToArray();
            badges.Length.Test().Be(2);
            var words = badges.SelectMany(badge => badge.GetVisualDescendants().OfType<TextBlock>()).Where(text => text.IsEffectivelyVisible).Select(text => text.Text).ToArray();
            words.Test().Contain("HEAD");
            words.Any(word => word is "BR" or "BR*" or "RM" or "TAG").Test().BeFalse();
            var icons = badges.SelectMany(badge => badge.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>()).Where(icon => icon.IsEffectivelyVisible).ToArray();
            icons.Length.Test().Be(1);
            icons.Single().Stroke.Test().Be(window.FindResource(window.ActualThemeVariant, "Accent.Primary"));
            PressOnSelectedCommit(window, Key.Space);
            var references = Get<ItemsControl>(window, "GraphCommitReferences").Items.Cast<GraphBadge>().Select(badge => badge.Description).ToArray();
            references.Test().Contain("Current branch: refs/heads/main");
            references.Test().Contain("Tag: refs/tags/v0.1");
            references.Test().Contain("Remote branch: refs/remotes/origin/main");
            foreach (var width in new[] { 900, 1180 })
            {
                window.Width = width; window.Height = width == 900 ? 560 : 740;
                SaveFrame(window, $"graph-{theme}-references-{width}.png");
                var inspector = Get<Control>(window, "GraphInspector");
                var position = inspector.TranslatePoint(default, window)!.Value;
                (position.X >= 0 && position.X + inspector.Bounds.Width <= window.ClientSize.Width).Test().BeTrue();
            }
            Click(window, "CloseGraphInspectorButton"); Get<Control>(window, "GraphInspector").IsVisible.Test().BeFalse();
            SaveFrame(window, $"graph-{theme}-enriched.png");
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    [TestCase("dark")]
    [TestCase("light")]
    public async Task ChoosingACommitShowsItsDetailsAndAChangedFileOpensItsHistoryInFiles(string theme)
    {
        var history = new History(); var revisions = new Revisions(); var files = new Files();
        var window = new MainWindow(new Working(), null, new ThemeController(Avalonia.Application.Current!, new Preferences(theme)),
            revisions: revisions, history: history, graphs: new Graphs { Decorated = true }, repositoryFiles: files)
        { Width = 1180, Height = 740 };
        try
        {
            window.Show(); await window.OpenRepositoryAsync(Root);
            Get<CheckBox>(window, "ReduceMotionToggle").IsChecked = true;
            using (window.CaptureRenderedFrame()) { }
            var inspector = Get<Control>(window, "GraphInspector");
            inspector.IsVisible.Test().BeFalse();
            var list = Get<ListBox>(window, "GraphCommits");
            var graphWidth = list.Bounds.Width;
            var item = list.ContainerFromIndex(2)!;
            var point = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left);
            list.SelectedIndex.Test().Be(2);
            inspector.IsVisible.Test().BeTrue();
            await window.PendingGraphDetails;
            var row = (GraphRow)list.SelectedItem!;
            Get<TextBlock>(window, "GraphCommitTitle").Text.Test().Be(row.Commit.Subject);
            Get<SelectableTextBlock>(window, "GraphCommitIdentity").Text.Test().Be(row.Commit.CommitId);
            // Only the subject shows until the person unfolds it.
            var message = Get<SelectableTextBlock>(window, "GraphCommitBody");
            message.Text.Test().Be("Explains why the change was made.");
            message.IsVisible.Test().BeFalse();
            Get<Control>(window, "GraphCommitTitleChevron").IsVisible.Test().BeTrue();
            using (window.CaptureRenderedFrame()) { }
            SaveFrame(window, $"graph-{theme}-commit-subject.png");
            var title = Get<Button>(window, "GraphCommitTitleToggle");
            var titlePoint = title.TranslatePoint(new Point(title.Bounds.Width / 2, title.Bounds.Height / 2), window)!.Value;
            window.MouseDown(titlePoint, MouseButton.Left); window.MouseUp(titlePoint, MouseButton.Left);
            message.IsVisible.Test().BeTrue();
            Get<Control>(window, "GraphCommitTitleChevron").Classes.Contains("collapsed").Test().BeFalse();
            Get<TextBlock>(window, "GraphCommitChangeCount").Text.Test().Be("3 files");
            revisions.Compared.Single().TargetCommitId.Test().Be(row.Commit.CommitId);
            var changed = Get<ListBox>(window, "GraphCommitFiles");
            changed.Items.Cast<ChangedFileItem>().First().Path.Test().Be("src/sample.txt");
            // Each changed file shows how many lines it added and removed; binary content says so instead.
            using (window.CaptureRenderedFrame()) { }
            string[] Counts(int index) => changed.ContainerFromIndex(index)!.GetVisualDescendants().OfType<TextBlock>()
                .Where(text => text.Classes.Contains("line-count") && text.IsEffectivelyVisible).Select(text => text.Text!).ToArray();
            Counts(0).SequenceEqual(["+12", "\u22123"]).Test().BeTrue();
            Counts(1).SequenceEqual(["+40"]).Test().BeTrue();
            Counts(2).SequenceEqual(["Binary"]).Test().BeTrue();
            var counts = changed.ContainerFromIndex(0)!.GetVisualDescendants().OfType<TextBlock>().Where(text => text.Classes.Contains("line-count")).ToArray();
            counts.Single(text => text.Classes.Contains("added")).Foreground.Test().Be(window.FindResource(window.ActualThemeVariant, "Diff.AddText"));
            counts.Single(text => text.Classes.Contains("removed")).Foreground.Test().Be(window.FindResource(window.ActualThemeVariant, "Diff.RemoveText"));
            var first = changed.Items.Cast<ChangedFileItem>().First();
            first.AccessibleName.Test().Be("src/sample.txt, 12 lines added, 3 removed");
            first.Hint.Contains("12 lines added, 3 removed", StringComparison.Ordinal).Test().BeTrue();
            changed.Items.Cast<ChangedFileItem>().Last().AccessibleName.Test().Be("assets/logo.png, binary content");
            // The panel floats over the graph's trailing columns; the graph keeps its full width.
            using (window.CaptureRenderedFrame()) { }
            list.Bounds.Width.Test().Be(graphWidth);
            var listOrigin = list.TranslatePoint(default, window)!.Value; var panelOrigin = inspector.TranslatePoint(default, window)!.Value;
            (panelOrigin.X > listOrigin.X + list.Bounds.Width / 2).Test().BeTrue();
            (panelOrigin.X + inspector.Bounds.Width <= listOrigin.X + list.Bounds.Width).Test().BeTrue();
            (inspector.ZIndex > list.ZIndex).Test().BeTrue();
            SaveFrame(window, $"graph-{theme}-commit-details.png");

            // Keyboard browsing updates the open panel without another click, and each commit opens folded.
            list.SelectedIndex = 3; await window.PendingGraphDetails;
            Get<SelectableTextBlock>(window, "GraphCommitIdentity").Text.Test().Be(((GraphRow)list.SelectedItem!).Commit.CommitId);
            message.IsVisible.Test().BeFalse();
            list.SelectedIndex = 2; await window.PendingGraphDetails;

            using (window.CaptureRenderedFrame()) { }
            changed.SelectedIndex = 0;
            changed.ContainerFromIndex(0)!.Focus();
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.None, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.None, null);
            await window.PendingInspection;
            var surface = (RepositoryFilesView)Get<ContentControl>(window, "RepositoryFilesHost").Content!;
            await surface.Pending;
            Get<Control>(window, "RepositoryFilesHost").IsVisible.Test().BeTrue();
            Get<Control>(window, "GraphFrame").IsVisible.Test().BeFalse();
            surface.FindControl<TabStrip>("RepositoryFileModes")!.SelectedIndex.Test().Be(1);
            files.Trees.Last().Revision.Test().Be(row.Commit.CommitId);
            history.Pages.Last().Start.Test().Be(row.Commit.CommitId);
            history.Pages.Last().Path.Test().Be("src/sample.txt");
            Get<SearchablePicker>(window, "FileHistoryCommitPicker").Text.Test().Be(row.Commit.CommitId);
            ((RepositoryFileNode)surface.FindControl<TreeView>("RepositoryFileTree")!.SelectedItem!).Path.Test().Be("src/sample.txt");
        }
        finally { window.Close(); }
    }

    [Test]
    public void ReferencesAreGroupedByKindAndRemoteAndGroupsCollapse()
    {
        GraphReference[] references =
        [
            new("HEAD", Id(1), "head"), new("refs/heads/zeta", Id(1), "branch"), new("refs/heads/main", Id(1), "branch", true),
            new("refs/remotes/upstream/main", Id(1), "remote"), new("refs/remotes/origin/main", Id(1), "remote"), new("refs/remotes/origin/feature/a", Id(1), "remote"),
            new("refs/tags/v2", Id(1), "tag"), new("refs/tags/v1", Id(1), "tag")
        ];
        var collapsed = new HashSet<string>();
        string Describe(object item) => item switch
        {
            GraphReferenceGroup group => $"[{group.Title} {group.Count}]",
            GraphReferenceChoice choice => choice.Name,
            _ => "?"
        };

        var items = GraphReferenceGroups.Create(references, "", collapsed, _ => { });
        string.Join(" ", items.Select(Describe)).Test().Be(
            "All local references HEAD [Local branches 2] main zeta [Remote · origin 2] feature/a main [Remote · upstream 1] main [Tags 2] v2 v1");

        collapsed.Add(GraphReferenceGroups.RemotePrefix + "origin");
        string.Join(" ", GraphReferenceGroups.Create(references, "", collapsed, _ => { }).Select(Describe)).Test().Be(
            "All local references HEAD [Local branches 2] main zeta [Remote · origin 2] [Remote · upstream 1] main [Tags 2] v2 v1");
        // A filter reveals matches inside collapsed groups and hides empty groups.
        string.Join(" ", GraphReferenceGroups.Create(references, "feature", collapsed, _ => { }).Select(Describe)).Test().Be("[Remote · origin 1] feature/a");
    }

    [AvaloniaTest]
    public async Task CollapsingAReferenceGroupKeepsTheChosenScope()
    {
        var graphs = new Graphs { Decorated = true }; var window = Create(graphs);
        try
        {
            window.Show(); await window.OpenRepositoryAsync(Root);
            using (window.CaptureRenderedFrame()) { }
            var references = Get<ListBox>(window, "GraphReferences");
            var heading = references.GetVisualDescendants().OfType<Button>().First(button => button.DataContext is GraphReferenceGroup { Key: GraphReferenceGroups.Tags });
            references.ContainerFromItem(heading.DataContext!)!.Classes.Contains("group-heading").Test().BeTrue();
            var center = heading.TranslatePoint(new Point(heading.Bounds.Width / 2, heading.Bounds.Height / 2), window)!.Value;
            window.MouseDown(center, MouseButton.Left); window.MouseUp(center, MouseButton.Left);
            references.Items.OfType<GraphReferenceChoice>().Any(item => item.Reference.Kind == "tag").Test().BeFalse();
            references.Items.OfType<GraphReferenceGroup>().Single(group => group.Key == GraphReferenceGroups.Tags).Collapsed.Test().BeTrue();
            ((GraphReferenceChoice)references.SelectedItem!).Reference.Name.Test().Be("refs/heads/main");
            graphs.Queries.Count.Test().Be(1);
            SaveFrame(window, "graph-dark-grouped-references.png");
        }
        finally { window.Close(); }
    }

    [Test]
    public void LayoutKeepsMergeEdgesAndMarksTruncatedParents()
    {
        var scope = new GraphScope(Root, [Id(4)], []);
        GraphCommit Commit(int id, params int[] parents) => new(Id(id), parents.Select(Id).ToArray(), "example", "Example", "2026-01-01");
        var rows = GraphLayout.Create(new(scope, [Commit(4, 3, 2), Commit(3, 1), Commit(2, 1), Commit(1)], 200, false, false));
        rows[0].Segments.Count.Test().Be(2); rows[0].LaneCount.Test().Be(2);
        rows[3].Segments.Any(segment => segment.Kind == GraphEdge.Joining).Test().BeTrue();
        rows.Last().Continues.Test().BeFalse();
        GraphLayout.Create(new(scope, [Commit(4, 3, 2)], 1, true, false)).Single().Continues.Test().BeTrue();
        GraphLayout.Create(new(scope, [Commit(100, Enumerable.Range(1, GraphLayout.MaximumLanes).ToArray())], 1, false, false)).Single().LaneCount.Test().Be(GraphLayout.MaximumLanes);
        Action tooWide = () => GraphLayout.Create(new(scope, [Commit(100, Enumerable.Range(1, GraphLayout.MaximumLanes + 1).ToArray())], 1, false, false));
        tooWide.Test().Throw<InspectionException>();
    }

    [Test]
    public void BranchLinesStayInTheirLaneAndEnterTheParentFromTheSide()
    {
        var scope = new GraphScope(Root, [Id(4)], []);
        GraphCommit Commit(int id, params int[] parents) => new(Id(id), parents.Select(Id).ToArray(), "example", "Example", "2026-01-01");
        var rows = GraphLayout.Create(new(scope, [Commit(4, 3, 2), Commit(3, 1), Commit(2, 1), Commit(1)], 200, false, false));

        rows[0].Segments.Test().ContainEquivalentOf(new GraphSegment(0, 1, GraphEdge.Branching));
        rows[2].Lane.Test().Be(1);
        rows[2].Segments.Test().ContainEquivalentOf(new GraphSegment(1, 1, GraphEdge.Outgoing));
        rows[3].Lane.Test().Be(0);
        rows[3].Segments.Test().ContainEquivalentOf(new GraphSegment(1, 0, GraphEdge.Joining));
        rows[3].Segments.Test().ContainEquivalentOf(new GraphSegment(0, 0, GraphEdge.Incoming));
    }

    [Test]
    public void ManyBranchesFromOneBaseStayWithinTheLaneLimit()
    {
        var scope = new GraphScope(Root, [Id(1)], []);
        // 400 branch tips that all fork from the same base commit, as in a repository with many pull-request branches.
        var tips = Enumerable.Range(2, 400).Select(id => new GraphCommit(Id(id), [Id(1)], "tip", "Example", "2026-01-01"));
        var rows = GraphLayout.Create(new(scope, [.. tips, new GraphCommit(Id(1), [], "base", "Example", "2026-01-01")], 500, false, false));

        (rows[0].LaneCount <= GraphLayout.KeptBranchLanes + 1).Test().BeTrue();
        rows[0].Segments.Test().ContainEquivalentOf(new GraphSegment(0, 0, GraphEdge.Outgoing));
        rows[^2].Segments.Any(segment => segment.Kind == GraphEdge.Branching).Test().BeTrue();
        rows[^1].Segments.Any(segment => segment.Kind == GraphEdge.Joining).Test().BeTrue();
    }

    [TestCase(GraphEdge.Joining)]
    [TestCase(GraphEdge.Branching)]
    public void SideEdgesMeetTheNodeAtMidHeight(GraphEdge kind)
    {
        const double height = 36;
        static double X(int lane) => GraphLayout.LaneInset + lane * GraphLayout.LaneSpacing;
        var segment = kind == GraphEdge.Joining ? new GraphSegment(1, 0, kind) : new GraphSegment(0, 1, kind);

        var points = GraphLaneCanvas.EdgePoints(segment, X, height);

        // The horizontal run sits on the node's centre line; the vertical run reaches the row edge in the other lane.
        points.Test().ContainEquivalentOf(new Point(X(0), height / 2));
        points.Test().ContainEquivalentOf(new Point(X(1), kind == GraphEdge.Joining ? 0 : height));
        points.Any(point => Math.Abs(point.X - X(0)) < .01 && Math.Abs(point.Y - height / 2) > .01).Test().BeFalse();
    }

    [Test]
    public void LanesBeyondTheColumnArePinnedToItsEdge()
    {
        GraphLaneCanvas.LaneX(0, 200).Test().Be(GraphLayout.LaneInset);
        GraphLaneCanvas.LaneX(30, 80).Test().Be(80 - GraphLayout.LaneInset);
        GraphLaneCanvas.LaneX(30, GraphLayout.MinimumColumnWidth).Test().Be(GraphLayout.LaneInset);
    }

    [TestCase("María José Pérez", "MP")]
    [TestCase("李 小龍", "李小")]
    [TestCase("👩‍💻 Gómez", "👩‍💻G")]
    [TestCase("", "?")]
    public void LocalAvatarInitialsRespectUnicodeTextElements(string name, string expected)
    {
        var row = new GraphRow(new(Id(1), [], "sample", name, "2026-01-01"), 0, 1, [], "", false, false);
        row.AvatarInitials.Test().Be(expected);
    }

    private static void SaveFrame(MainWindow window, string name)
    {
        Get<CheckBox>(window, "ReduceMotionToggle").IsChecked = true;
        using var frame = window.CaptureRenderedFrame(); frame.Test().NotBeNull();
        if (Environment.GetEnvironmentVariable("TREESI_RENDER_OUTPUT") is not { Length: > 0 } directory) return;
        Directory.CreateDirectory(directory); frame!.Save(Path.Combine(directory, name), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
    }
    private sealed class Preferences(string theme) : IThemePreferenceStore { public string? Load() => theme; public bool Save(string themeId) => true; }
    [AvaloniaTest, TestCase("dark"), TestCase("light")]
    public async Task ReferenceCaptionTracksTagsBranchesRemoteBranchesAndCommits(string theme)
    {
        var window = Create(new Graphs(), theme: theme);
        try
        {
            window.Show(); await window.OpenRepositoryAsync(Root);
            var references = Get<ListBox>(window, "GraphReferences");
            references.SelectedItem = references.Items.OfType<GraphReferenceChoice>().Single(item => item.Reference.Kind == "tag");
            await window.PendingInspection;
            Get<TextBlock>(window, "SelectedReferenceKind").Text.Test().Be("Tag");
            Get<TextBlock>(window, "SelectedBranchName").Text.Test().Be("v0.1");
            using (window.CaptureRenderedFrame()) { }
            var selectedRow = references.ContainerFromIndex(references.SelectedIndex)!;
            (selectedRow.Bounds.Width < references.Bounds.Width - 8).Test().BeTrue();
            foreach (var (reference, kind) in new[] { ("refs/heads/main", "Branch"), ("refs/remotes/origin/main", "Remote branch"), (Id(950), "Commit"), ("", "References") })
            {
                Get<TextBox>(window, "GraphStartInput").Text = reference;
                Click(window, "GraphGoButton"); await window.PendingInspection;
                Get<TextBlock>(window, "SelectedReferenceKind").Text.Test().Be(kind);
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task SidebarResizesWithPointerAndKeyboardAndStaysAlignedAcrossModesAndWindowSizes()
    {
        var window = Create(new Graphs()); window.Width = 1180; window.Height = 740;
        try
        {
            window.Show(); await window.OpenRepositoryAsync(Root);
            using (window.CaptureRenderedFrame()) { }
            var grip = Get<GridSplitter>(window, "GraphSeparator");
            var start = grip.TranslatePoint(new Point(grip.Bounds.Width / 2, 120), window)!.Value;
            var original = Get<Grid>(window, "GraphColumns").ColumnDefinitions[0].Width.Value;
            window.MouseMove(start); window.MouseDown(start, MouseButton.Left);
            window.MouseMove(start + new Vector(90, 0));
            Dispatcher.UIThread.RunJobs(); using (window.CaptureRenderedFrame()) { }
            window.MouseUp(start + new Vector(90, 0), MouseButton.Left);
            Dispatcher.UIThread.RunJobs(); using (window.CaptureRenderedFrame()) { }
            var resized = Get<Grid>(window, "GraphColumns").ColumnDefinitions[0].Width.Value;
            (resized > original + 60).Test().BeTrue();
            Get<Grid>(window, "WorkspaceHeader").ColumnDefinitions[0].Width.Value.Test().Be(resized);
            Click(window, "ChangesViewButton"); await window.PendingInspection;
            Get<Grid>(window, "WorkspaceColumns").ColumnDefinitions[0].Width.Value.Test().Be(resized);
            var filesGrip = Get<GridSplitter>(window, "FilesSeparator"); filesGrip.Focus();
            window.KeyPress(Key.End, RawInputModifiers.None, PhysicalKey.None, null); window.KeyRelease(Key.End, RawInputModifiers.None, PhysicalKey.None, null);
            Dispatcher.UIThread.RunJobs(); using (window.CaptureRenderedFrame()) { }
            Get<Grid>(window, "WorkspaceColumns").ColumnDefinitions[0].Width.Value.Test().Be(420d);
            window.Width = 900; using (window.CaptureRenderedFrame()) { }
            var compact = Get<Grid>(window, "WorkspaceColumns").ColumnDefinitions[0].Width.Value;
            (compact <= 342).Test().BeTrue();
            Click(window, "ToggleFilesButton"); using (window.CaptureRenderedFrame()) { }
            Get<Grid>(window, "WorkspaceColumns").ColumnDefinitions[0].ActualWidth.Test().Be(0d);
            Click(window, "ToggleFilesButton"); window.Width = 1180; using (window.CaptureRenderedFrame()) { }
            Get<Grid>(window, "WorkspaceColumns").ColumnDefinitions[0].Width.Value.Test().Be(420d);
            (Get<Control>(window, "DiffSurface").Bounds.Width > window.ClientSize.Width * .60).Test().BeTrue();
        }
        finally { window.Close(); }
    }

    private sealed class Working : IInspectionService
    {
        public int DiffReads;
        public Task<RepositorySnapshot> InspectAsync(string path, CancellationToken cancellationToken = default) => Task.FromResult(new RepositorySnapshot(path, null, [new("sample.txt", null, ".", "M")]));
        public Task<FileDiff> DiffAsync(string repository, string path, Comparison comparison, CancellationToken cancellationToken = default, DiffOptions? options = null) { DiffReads++; return Task.FromResult(new FileDiff(path, comparison, "working content", false, [])); }
    }
    [AvaloniaTest]
    public async Task InitialGraphTimeoutRetriesWithASmallerPageOfTheSameBranch()
    {
        var graphs = new Graphs { Decorated = true, TimeoutFirstPage = true };
        var window = Create(graphs, new History(), new Revisions());
        try
        {
            window.Show(); await window.OpenRepositoryAsync(Root);
            graphs.Queries.Count.Test().Be(2);
            graphs.Queries[0].Reference.Test().Be("HEAD");
            graphs.Queries[1].Reference.Test().Be("HEAD");
            (graphs.Queries[1].Limit < graphs.Queries[0].Limit).Test().BeTrue();
            Get<ListBox>(window, "GraphCommits").Items.Count.Test().Be(graphs.Queries[1].Limit);
            Get<TextBlock>(window, "SelectedBranchName").Text.Test().Be("main");
            Get<Button>(window, "MoreGraphButton").IsEnabled.Test().BeTrue();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task InitialFailureKeepsTheTabAndRefreshStaysOnHead()
    {
        var graphs = new Graphs { Decorated = true, InitialTimeouts = 2 };
        var window = Create(graphs);
        try
        {
            window.Show(); await window.OpenRepositoryAsync(Root);
            Get<TabStrip>(window, "RepositoryTabs").Items.Count.Test().Be(1);
            Get<ListBox>(window, "GraphCommits").Items.Count.Test().Be(0);
            Get<TextBox>(window, "GraphStartInput").Text.Test().Be("HEAD");
            Get<ListBox>(window, "GraphReferences").SelectedItem.Test().BeNull();
            Click(window, "GraphRefreshButton"); await window.PendingInspection;
            graphs.Queries.Last().Reference.Test().Be("HEAD");
            Get<ListBox>(window, "GraphCommits").Items.Count.Test().Be(200);
        }
        finally { window.Close(); }
    }

    private sealed class Graphs : IGraphService
    {
        public List<GraphQuery> Queries { get; } = [];
        public TaskCompletionSource<CommitGraphPage>? Delayed { get; set; }
        public TaskCompletionSource<GraphScope?>? DelayedReferences { get; init; }
        public GraphScope? ReferenceSeed { get; private set; }
        public bool ChangePrefix { get; set; }
        public bool Decorated { get; init; }
        public bool TimeoutFirstPage { get; init; }
        public int InitialTimeouts { get; init; }
        public static CommitGraphPage Page(string root, GraphQuery query) => new(query.Scope ?? new(root, [Id(1000)], [new("refs/heads/main", Id(1000), "branch"), new("refs/heads/feature", Id(998), "branch"), new("refs/tags/v0.1", Id(997), "tag")], query.Reference),
            Enumerable.Range(0, query.Limit).Select(index => new GraphCommit(Id(1000 - index), index switch { 0 => [Id(999), Id(998)], 1 or 2 => [Id(997)], _ => [Id(999 - index)] }, index switch { 0 => "merge: combine graph navigation", 1 => "feat: preserve review position", 2 => "feat: inspect feature changes", _ => $"feat: refine review {index}" }, "Treesi Example", "2026-01-10T12:00:00Z")).ToArray(), query.Limit, query.Limit < 1000, false);
        public Task<CommitGraphPage> ReadAsync(string repository, GraphQuery query, CancellationToken cancellationToken = default)
        {
            Queries.Add(query);
            if (Queries.Count <= Math.Max(InitialTimeouts, TimeoutFirstPage ? 1 : 0))
                throw new InspectionException("timeout", "Test graph deadline.");
            var page = Page(repository, query);
            if (query.DeferReferences && DelayedReferences is not null)
                page = page with { Scope = page.Scope with { References = [new("HEAD", Id(1000), "head"), new("refs/heads/main", Id(1000), "branch", true)] } };
            if (Decorated) page = page with { Scope = page.Scope with { References = [new("HEAD", Id(1000), "head"), new("refs/heads/main", Id(1000), "branch", true), new("refs/heads/feature", Id(1000), "branch"), new("refs/tags/v0.1", Id(1000), "tag"), new("refs/remotes/origin/main", Id(1000), "remote")] } };
            if (ChangePrefix) page = page with { Commits = page.Commits.Select((item, index) => index == 0 ? item with { CommitId = Id(2000) } : item).ToArray() };
            return Delayed?.Task ?? Task.FromResult(page);
        }
        public Task<GraphScope?> ReadReferencesAsync(GraphScope seed, CancellationToken cancellationToken = default)
        {
            ReferenceSeed = seed;
            return DelayedReferences?.Task.WaitAsync(cancellationToken) ?? Task.FromResult<GraphScope?>(null);
        }
    }
    private sealed class WideGraphs : IGraphService
    {
        public Task<CommitGraphPage> ReadAsync(string repository, GraphQuery query, CancellationToken cancellationToken = default) =>
            Task.FromResult(new CommitGraphPage(new(repository, Enumerable.Range(0, 24).Select(index => Id(10000 - index)).ToArray(), [], null),
                Enumerable.Range(0, 200).Select(index => new GraphCommit(Id(10000 - index), [Id(9976 - index)], $"Parallel history {index}", "Treesi Example", "2026-01-10T12:00:00Z")).ToArray(), 200, false, false));
    }

    private sealed class History : IHistoryService
    {
        public TaskCompletionSource<CommitDetail>? Delayed { get; set; }
        public List<HistoryQuery> Pages { get; } = [];
        public static CommitDetail Detail(string root, string id) => new(root, id, [Id(999)], "Treesi Example <example@example.invalid> 1768046400 +0000", "Treesi Example", "feat: review\n\nExplains why the change was made.\n");
        public Task<HistoryPage> PageAsync(string repository, HistoryQuery query, CancellationToken cancellationToken = default)
        {
            Pages.Add(query);
            return Task.FromResult(new HistoryPage(repository, query.Start, query.Path, query.Offset, query.Limit, [new(query.Start, "feat: review", "Treesi Example", "2026-01-10T12:00:00Z")], null));
        }
        public Task<CommitDetail> CommitAsync(string repository, string revision, CancellationToken cancellationToken = default) => Delayed?.Task ?? Task.FromResult(Detail(repository, revision));
    }
    private sealed class Revisions : IRevisionService
    {
        public List<RevisionEndpoints> Diffs { get; } = [];
        public List<RevisionEndpoints> Compared { get; } = [];
        public Task<RevisionReferences> ReferencesAsync(string repository, CancellationToken cancellationToken = default) => throw new InvalidOperationException();
        public Task<RevisionEndpoints> ResolveAsync(string repository, RevisionSelection selection, CancellationToken cancellationToken = default) => throw new InvalidOperationException("Graph review must reuse pinned commits.");
        public Task<RevisionComparison> CompareAsync(RevisionEndpoints endpoints, CancellationToken cancellationToken = default)
        {
            Compared.Add(endpoints);
            return Task.FromResult(new RevisionComparison(endpoints, [new("src/sample.txt", "M", 12, 3), new("docs/new.md", "A", 40, 0), new("assets/logo.png", "A")]));
        }
        public Task<FileDiff> DiffAsync(RevisionEndpoints endpoints, string path, DiffOptions? options = null, CancellationToken cancellationToken = default)
        {
            Diffs.Add(endpoints); return Task.FromResult(new FileDiff(path, Comparison.Revisions, "historical content", false, [], Revisions: endpoints));
        }
    }
    private sealed class Files : IRepositoryFilesReader
    {
        public List<RepositoryTree> Trees { get; } = [];
        public Task<RepositoryTree> ResolveTreeAsync(string repository, string revision, CancellationToken token = default)
        {
            var tree = new RepositoryTree(repository, revision, RevisionEndpoints.IsCommitId(revision) ? revision : Id(1000));
            Trees.Add(tree); return Task.FromResult(tree);
        }
        public Task<IReadOnlyList<RepositoryEntry>> ListDirectoryAsync(RepositoryTree tree, string? path, CancellationToken token = default) =>
            Task.FromResult<IReadOnlyList<RepositoryEntry>>(path is null
                ? [new("src", "src", RepositoryEntryKind.Directory), new("readme.md", "readme.md", RepositoryEntryKind.File)]
                : [new("src/sample.txt", "sample.txt", RepositoryEntryKind.File)]);
        public Task<RepositoryFileContent> ReadFileAsync(RepositoryTree tree, string path, CancellationToken token = default) => Task.FromResult(new RepositoryFileContent("content\n", 1));
        public Task<IReadOnlyList<BlameLine>> BlameAsync(RepositoryTree tree, string path, int first, int count, CancellationToken token = default) => Task.FromResult<IReadOnlyList<BlameLine>>([]);
    }
}
