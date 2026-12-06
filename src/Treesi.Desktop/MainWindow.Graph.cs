using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Treesi.Application;
using Treesi.Desktop.Graph;
using Treesi.Domain;

namespace Treesi.Desktop;

internal sealed record GraphSession(CommitGraphPage? Page, IReadOnlyList<GraphRow> Rows, string? Selected, bool Visible, bool Inspector, string? Search, string? Draft, double Offset, string? Notice, GraphScope? References, string? ReferenceFilter, bool CatalogPending);

public sealed partial class MainWindow
{
    private readonly IGraphService? _graphs;
    private CommitGraphPage? _graphPage;
    private GraphScope? _graphReferenceScope;
    private IReadOnlyList<GraphRow> _graphRows = [];
    private CancellationTokenSource? _readingGraph, _reviewingGraph, _describingGraph;
    private bool _graphVisible, _graphInspector, _updatingGraph, _graphMessageExpanded;
    private bool _graphCatalogPending;
    private readonly HashSet<string> _collapsedReferenceGroups = new(StringComparer.Ordinal);
    /// <summary>Graph column width the person chose; null follows the graph up to the default width.</summary>
    private double? _graphColumnWidth;
    private DispatcherTimer? _animatingGraphColumn;
    private TaskCompletionSource? _graphColumnAnimated;
    private (string CommitId, string Root)? _describedGraphCommit;
    internal Task PendingGraphReferences { get; private set; } = Task.CompletedTask;

    /// <summary>The worktree read that marks branches checked out elsewhere, for inspection.</summary>
    internal Task PendingGraphWorktrees { get; private set; } = Task.CompletedTask;

    /// <summary>Runs once the references are applied to the rows and before they are shown, so a test can land the worktree list in between.</summary>
    internal Func<Task>? AfterGraphReferencesBuilt { get; set; }

    // Local branches other worktrees have checked out, by full reference name, for the repository root they were read from.
    private IReadOnlyDictionary<string, string> _graphWorktrees = new Dictionary<string, string>(StringComparer.Ordinal);
    private string? _graphWorktreesRoot;
    internal Task PendingGraphDetails { get; private set; } = Task.CompletedTask;
    internal Task PendingGraphColumn { get; private set; } = Task.CompletedTask;

    private void InitializeGraph()
    {
        InitializeGraphColumn();
        InitializeGraphCommitPanel();
        // The heading follows every width the rows use, including animated ones.
        Required<Control>("GraphContent").PropertyChanged += (_, args) =>
        {
            if (args.Property == GraphLaneCanvas.ColumnWidthProperty)
                Required<Grid>("GraphColumnHeadings").ColumnDefinitions[1].Width = new GridLength(GraphLaneCanvas.GetColumnWidth(Required<Control>("GraphContent")));
        };
        Required<Button>("GraphViewButton").Click += (_, _) =>
        {
            if (_snapshot is null || _graphs is null) return;
            var recent = _recentVisible; var reference = _recentSelected?.Target.Branch;
            ShowGraph();
            if (recent) PendingInspection = LoadGraphAsync(reference: reference ?? "HEAD", currentBranch: reference is null);
            else if (_graphPage is null && !Required<Control>("RepositoryLoading").IsVisible)
                PendingInspection = LoadGraphAsync(reference: "HEAD", currentBranch: true);
        };
        Required<Button>("ChangesViewButton").Click += (_, _) =>
        {
            if (_snapshot is null) return;
            var index = Required<SearchablePicker>("WorkingComparisonSelector").SelectedIndex;
            if (index is < 0 or > 2) { ShowRevisionError("Choose a working-tree comparison."); return; }
            CloseRevisionPicker(false, false); _updatingFiles = true; _comparison.SelectedIndex = index; _updatingFiles = false;
            PendingInspection = OpenWorkingRepositoryAsync(_snapshot.Root);
        };
        Required<Button>("BackToGraphButton").Click += (_, _) => ShowGraph();
        Required<Button>("GraphRefreshButton").Click += (_, _) => PendingInspection = RefreshGraphAsync();
        Required<Button>("GraphGoButton").Click += (_, _) => PendingInspection = LoadGraphAsync(reference: string.IsNullOrWhiteSpace(Required<TextBox>("GraphStartInput").Text) ? null : Required<TextBox>("GraphStartInput").Text);
        Required<Button>("MoreGraphButton").Click += (_, _) => PendingInspection = LoadGraphAsync(true);
        Required<Button>("CloseGraphInspectorButton").Click += (_, _) => CloseGraphInspector();
        Required<Button>("ReviewGraphCommitButton").Click += (_, _) => PendingInspection = ReviewGraphCommitAsync();
        var commits = Required<ListBox>("GraphCommits");
        commits.SelectionChanged += (_, _) => { if (!_updatingGraph) { _reviewingGraph?.Cancel(); if (_graphVisible) _comparingRevisions?.Cancel(); UpdateGraphInspector(); } };
        // Choosing a commit with the pointer opens its details; keyboard browsing keeps the panel as the person left it.
        commits.AddHandler(InputElement.TappedEvent, (_, args) =>
        {
            if (!OnGraphRow(args) || _graphInspector) return;
            _graphInspector = true; UpdateGraphInspector();
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        // A double-click reviews every change of the commit, like Review all changes.
        commits.AddHandler(InputElement.DoubleTappedEvent, (_, args) =>
        {
            if (!OnGraphRow(args)) return;
            args.Handled = true; PendingInspection = ReviewGraphCommitAsync();
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        commits.AddHandler(InputElement.KeyDownEvent, (_, args) =>
        {
            if (args.KeyModifiers != KeyModifiers.None || commits.SelectedItem is not GraphRow) return;
            if (args.Key == Key.Enter) { args.Handled = true; PendingInspection = ReviewGraphCommitAsync(); }
            else if (args.Key == Key.Space) { args.Handled = true; _graphInspector = !_graphInspector; UpdateGraphInspector(); }
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        bool OnGraphRow(RoutedEventArgs args) => commits.SelectedItem is GraphRow
            && (args.Source as Control)?.FindAncestorOfType<ListBoxItem>(true)?.DataContext is GraphRow;
        Required<TextBox>("GraphStartInput").KeyDown += (_, args) => { if (args.Key == Avalonia.Input.Key.Enter) { args.Handled = true; PendingInspection = LoadGraphAsync(reference: string.IsNullOrWhiteSpace(Required<TextBox>("GraphStartInput").Text) ? null : Required<TextBox>("GraphStartInput").Text); } };
        Required<ListBox>("GraphReferences").SelectionChanged += (_, args) =>
        {
            if (_updatingGraph) return;
            var list = Required<ListBox>("GraphReferences");
            if (list.SelectedItem is GraphReferenceGroup)
            {
                // Headings organise the list; they are not scopes.
                _updatingGraph = true;
                try { list.SelectedItem = args.RemovedItems.OfType<GraphReferenceChoice>().FirstOrDefault(); }
                finally { _updatingGraph = false; }
                return;
            }
            if (list.SelectedItem is not GraphReferenceChoice { Reference: var reference }) return;
            PendingInspection = LoadGraphAsync(reference: reference.Kind == "all" ? null : reference.Name);
        };
        var references = Required<ListBox>("GraphReferences");
        references.ContainerPrepared += (_, args) =>
        {
            var heading = args.Index < references.ItemCount && references.Items[args.Index] is GraphReferenceGroup;
            args.Container.Classes.Set("group-heading", heading);
        };
        Required<TextBox>("GraphReferenceFilter").PropertyChanged += (_, args) => { if (args.Property == TextBox.TextProperty && !_updatingGraph) UpdateGraphReferences(); };
        Required<TextBox>("GraphFindInput").KeyDown += (_, args) => { if (args.Key == Avalonia.Input.Key.Enter) { FindGraphCommit(); args.Handled = true; } };
    }

    private void SetGraphVisibility(bool visible)
    {
        _graphVisible = visible;
        Required<Control>("GraphFrame").IsVisible = visible;
        Required<Button>("GraphViewButton").IsEnabled = _snapshot is not null && _graphs is not null;
        Required<Button>("ChangesViewButton").IsEnabled = _snapshot is not null;
        Required<Button>("GraphViewButton").Classes.Set("active-mode", visible);
        UpdateComparisonSidebar();
        Required<Control>("BackToGraphButton").IsVisible = !visible && _graphPage is not null;
        if (visible) { Required<Control>("HomeSurface").IsVisible = false; Required<Control>("WorkspaceFrame").IsVisible = false; }
    }

    private void ShowGraph()
    {
        ExitRepositoryFiles();
        ExitRecentChanges();
        if (_snapshot is null || _graphs is null) return;
        var reveal = !_graphVisible;
        _reviewingGraph?.Cancel(); _comparingRevisions?.Cancel();
        CloseWorkspacePicker(false); CloseRevisionPicker(true, false); CloseComparisonOptions(false);
        Required<Control>("CommitDetailsPanel").IsVisible = false;
        SetGraphVisibility(true); ApplyPresentation(); UpdateGraphInspector();
        if (reveal) _motion.Reveal(Required<Control>("GraphFrame"));
        Required<Button>("FocusWorkspaceButton").IsVisible = true;
        Required<Button>("FocusWorkspaceButton").IsEnabled = true;
        ListRegion(Required<ListBox>("GraphCommits"), Required<TextBox>("GraphStartInput")).Focus();
    }

    private Task RefreshGraphAsync()
    {
        var reference = _graphPage is { } page ? page.Scope.Reference : Required<TextBox>("GraphStartInput").Text;
        if (string.IsNullOrWhiteSpace(reference)) reference = null;
        return LoadGraphAsync(reference: reference, currentBranch: _graphPage is null && reference == "HEAD");
    }

    private async Task LoadGraphAsync(bool more = false, string? reference = null, bool currentBranch = false)
    {
        if (_snapshot is null || _graphs is null) return;
        _readingGraph?.Cancel(); _readingGraph?.Dispose(); _reviewingGraph?.Cancel();
        if (_graphVisible) _comparingRevisions?.Cancel();
        var cancellation = _readingGraph = new CancellationTokenSource(); var token = cancellation.Token; var root = _snapshot.Root; var version = _sessionVersion;
        var previous = _graphPage; var selected = (Required<ListBox>("GraphCommits").SelectedItem as GraphRow)?.Commit.CommitId;
        var changedScope = !more && (previous is null || previous.Scope.Reference != reference);
        if (changedScope) selected = null;
        var offset = Required<ListBox>("GraphCommits").FindDescendantOfType<ScrollViewer>()?.Offset ?? default;
        var query = more && previous is not null
            ? new GraphQuery(previous.Scope.Reference, Math.Min(GraphQuery.MaximumCommits, previous.Limit + 200), _graphReferenceScope ?? previous.Scope)
            : new GraphQuery(reference, DeferReferences: reference == "HEAD");
        var loadCatalog = query.DeferReferences || more && _graphCatalogPending;
        Required<Button>("MoreGraphButton").IsEnabled = false;
        if (previous is null)
        {
            Required<TextBox>("GraphStartInput").Text = reference ?? "";
            UpdateGraphReferences();
        }
        Required<TextBlock>("GraphNotice").Text = "Reading local topology…";
        if (previous is null) BeginRepositoryLoader(cancellation, "Reading local topology…");
        try
        {
            var page = await ReadGraphPageAsync(root, query, retryInitialPage: currentBranch && !more, token);
            var loaded = page;
            var built = await Task.Run(() => GraphLayout.Create(loaded), token);
            if (_closed || version != _sessionVersion || cancellation.IsCancellationRequested || _readingGraph != cancellation || _snapshot?.Root != root) return;
            // Marked with the map as it is now, after the build: a worktree list that landed meanwhile must not be lost.
            var rows = GraphLayout.MarkWorktrees(built, GraphWorktreesFor(root));
            if (currentBranch && page.Scope.References.FirstOrDefault(item => item.IsCurrent && page.Scope.Tips.Contains(item.CommitId)) is { } branch)
                page = page with { Scope = page.Scope with { Reference = branch.Name } };
            if (more && previous is not null && (!page.Commits.Take(previous.Commits.Count).Select(item => (item.CommitId, string.Join(' ', item.Parents))).SequenceEqual(previous.Commits.Select(item => (item.CommitId, string.Join(' ', item.Parents))))))
                throw new InspectionException("graph_changed", "The available history changed. Refresh instead of extending this snapshot.");
            _graphReferenceScope = page.Scope;
            _graphPage = page; _graphRows = rows; _graphCatalogPending = loadCatalog;
            ResizeGraphLanes();
            _updatingGraph = true;
            try
            {
                var list = Required<ListBox>("GraphCommits"); list.ItemsSource = rows;
                list.SelectedItem = rows.FirstOrDefault(item => item.Commit.CommitId == selected) ?? rows.FirstOrDefault();
                Required<TextBox>("GraphStartInput").Text = page.Scope.Reference ?? "";
                UpdateGraphReferences();
            }
            finally { _updatingGraph = false; }
            Required<Control>("EmptyGraph").IsVisible = rows.Count == 0;
            Required<TextBlock>("EmptyGraph").Text = "No local commits in this scope. Choose another reference or refresh after creating a commit.";
            UpdateGraphNotice(page, page.Scope, loadCatalog ? " · loading references…" : "");
            UpdateComparisonSidebar();
            if (_graphVisible) _status.Text = "Local graph · read-only";
            UpdateGraphInspector();
            if (changedScope) Dispatcher.UIThread.Post(() =>
            {
                if (_closed || version != _sessionVersion || !ReferenceEquals(_graphPage, page)) return;
                var list = Required<ListBox>("GraphCommits");
                if (list.FindDescendantOfType<ScrollViewer>() is { } scroll) scroll.Offset = default;
                if (list.SelectedItem is { } first) list.ScrollIntoView(first);
            }, DispatcherPriority.Loaded);
            if (more) Dispatcher.UIThread.Post(() =>
            {
                if (!_closed && version == _sessionVersion && ReferenceEquals(_graphPage, page) && Required<ListBox>("GraphCommits").FindDescendantOfType<ScrollViewer>() is { } scroll)
                    scroll.Offset = offset;
            }, DispatcherPriority.Loaded);
            if (loadCatalog) PendingGraphReferences = LoadGraphReferencesAsync(page, rows, cancellation, token);
            if (!more) PendingGraphWorktrees = LoadGraphWorktreesAsync(root, version, token);
        }
        catch (OperationCanceledException) { if (_readingGraph == cancellation && !_closed) Required<TextBlock>("GraphNotice").Text = "Graph loading cancelled. Refresh to continue."; }
        catch (Exception error)
        {
            if (!_closed && !cancellation.IsCancellationRequested && _readingGraph == cancellation)
            {
                Required<TextBlock>("GraphNotice").Text = (error is InspectionException known ? known.Message : "The graph could not be read.") + (previous is not null ? " Previous graph retained." : "");
                if (_graphVisible) _status.Text = "Graph unavailable · choose another reference or refresh";
                if (previous is null)
                {
                    Required<Control>("EmptyGraph").IsVisible = true;
                    Required<TextBlock>("EmptyGraph").Text = Required<TextBlock>("GraphNotice").Text;
                }
            }
        }
        finally { EndRepositoryLoader(cancellation); if (_readingGraph == cancellation && !_closed) Required<Button>("MoreGraphButton").IsEnabled = _graphPage is { HasMore: true, Limit: < GraphQuery.MaximumCommits }; }
    }

    private async Task LoadGraphReferencesAsync(CommitGraphPage page, IReadOnlyList<GraphRow> rows, CancellationTokenSource request, CancellationToken token)
    {
        bool IsCurrent() => !_closed && !token.IsCancellationRequested && _readingGraph == request && ReferenceEquals(_graphPage, page);
        try
        {
            var catalog = await _graphs!.ReadReferencesAsync(page.Scope, token);
            if (!IsCurrent()) return;
            if (catalog is not null)
            {
                var applied = await Task.Run(() => GraphLayout.ApplyReferences(rows, catalog.References), token);
                if (AfterGraphReferencesBuilt is { } built) await built();
                if (!IsCurrent()) return;
                // The worktree list may have landed while the rows were built; marking now uses the map as it is.
                var updated = GraphLayout.MarkWorktrees(applied, GraphWorktreesFor(page.Scope.Root));
                var list = Required<ListBox>("GraphCommits");
                var selected = (list.SelectedItem as GraphRow)?.Commit.CommitId;
                var offset = list.FindDescendantOfType<ScrollViewer>()?.Offset;
                _graphReferenceScope = catalog;
                _graphRows = updated;
                _updatingGraph = true;
                try
                {
                    list.ItemsSource = updated;
                    list.SelectedItem = updated.FirstOrDefault(item => item.Commit.CommitId == selected);
                    UpdateGraphReferences();
                }
                finally { _updatingGraph = false; }
                if (offset is { } previous)
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (IsCurrent() && list.FindDescendantOfType<ScrollViewer>() is { } scroll) scroll.Offset = previous;
                    }, DispatcherPriority.Loaded);
                UpdateGraphInspector();
                UpdateComparisonSidebar();
            }
            _graphCatalogPending = false;
            UpdateGraphNotice(page, catalog ?? page.Scope);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception)
        {
            if (IsCurrent()) UpdateGraphNotice(page, page.Scope, " · references unavailable; refresh to retry");
        }
    }

    private IReadOnlyDictionary<string, string> GraphWorktreesFor(string root) =>
        _graphWorktreesRoot is not null && SessionRootComparer.Equals(SessionRoot(_graphWorktreesRoot), SessionRoot(root))
            ? _graphWorktrees : new Dictionary<string, string>(StringComparer.Ordinal);

    // Reads which branches other worktrees have checked out, after the graph is shown, and marks them. This lists Git's
    // worktree registrations only; the other folders are not opened or inspected. Without it the graph simply has no marks.
    private async Task LoadGraphWorktreesAsync(string root, long version, CancellationToken token)
    {
        if (_worktrees is null) return;
        try
        {
            var list = await _worktrees.ListAsync(root, token);
            if (_closed || token.IsCancellationRequested || version != _sessionVersion || _snapshot?.Root != root) return;
            var map = list.Items.Where(item => item is { Branch: not null, IsBare: false, IsPrunable: false }
                    && !SessionRootComparer.Equals(SessionRoot(item.Root), SessionRoot(root)))
                .GroupBy(item => item.Branch!, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First().Root, StringComparer.Ordinal);
            _graphWorktrees = map; _graphWorktreesRoot = root;
            // Rows shown may come from a read that started before this map existed, so they are marked whenever a mark
            // differs, rather than when the map itself changed.
            var marked = GraphLayout.MarkWorktrees(_graphRows, map);
            var rowsChanged = marked.Where((row, index) => !ReferenceEquals(row, _graphRows[index])).Any();
            var commits = Required<ListBox>("GraphCommits");
            var selected = (commits.SelectedItem as GraphRow)?.Commit.CommitId;
            var offset = commits.FindDescendantOfType<ScrollViewer>()?.Offset;
            var updating = _updatingGraph; _updatingGraph = true;
            try
            {
                if (rowsChanged)
                {
                    _graphRows = marked;
                    commits.ItemsSource = _graphRows;
                    commits.SelectedItem = _graphRows.FirstOrDefault(item => item.Commit.CommitId == selected);
                }
                UpdateGraphReferences();
            }
            finally { _updatingGraph = updating; }
            if (!rowsChanged) return;
            if (offset is { } previous)
                Dispatcher.UIThread.Post(() => { if (!_closed && commits.FindDescendantOfType<ScrollViewer>() is { } scroll) scroll.Offset = previous; }, DispatcherPriority.Loaded);
            UpdateGraphInspector();
        }
        catch (OperationCanceledException) { }
#pragma warning disable CA1031 // The marks are an aid: a failed read leaves the graph as it is, without them.
        catch (Exception) { }
#pragma warning restore CA1031
    }

    private async Task OpenWorktreeFolderAsync(string folder)
    {
        if (FindRepositoryTab(folder) is { } tab) { SelectRepositoryTab(tab); ActivateRepositoryTab(tab); return; }
        await OpenRepositoryAsync(folder);
    }

    private void UpdateGraphNotice(CommitGraphPage page, GraphScope scope, string suffix = "")
    {
        Required<TextBlock>("GraphNotice").Text = $"{page.Commits.Count} commits · pinned local tips"
            + (page.HasMore ? " · more available" : "") + (page.IsShallow ? " · shallow history" : "")
            + (scope.ReferencesLimited ? " · reference list limited" : "")
            + (_graphRows.LastOrDefault()?.Continues == true ? " · parents continue outside this window" : "") + suffix;
    }

    private async Task<CommitGraphPage> ReadGraphPageAsync(string root, GraphQuery query, bool retryInitialPage, CancellationToken token)
    {
        try { return await _graphs!.ReadAsync(root, query, token); }
        catch (InspectionException error) when (error.Code == "timeout" && retryInitialPage && !token.IsCancellationRequested)
        {
            return await _graphs!.ReadAsync(root, query with { Limit = 80 }, token);
        }
    }

    private double GraphFitWidth => Math.Max(GraphLayout.MinimumColumnWidth, _graphRows.FirstOrDefault()?.LaneWidth ?? GraphLayout.MinimumColumnWidth);

    private void ResizeGraphLanes() =>
        ApplyGraphColumnWidth(_graphColumnWidth ?? Math.Min(GraphLayout.DefaultColumnWidth, GraphFitWidth));

    private double ClampGraphColumn(double width) => Math.Clamp(width, GraphLayout.MinimumColumnWidth, Math.Max(GraphLayout.MinimumColumnWidth, GraphFitWidth));

    private double CurrentGraphColumnWidth => GraphLaneCanvas.GetColumnWidth(Required<Control>("GraphContent"));

    private void ApplyGraphColumnWidth(double width)
    {
        StopGraphColumnAnimation();
        GraphLaneCanvas.SetColumnWidth(Required<Control>("GraphContent"), ClampGraphColumn(width));
    }

    private void StopGraphColumnAnimation()
    {
        _animatingGraphColumn?.Stop(); _animatingGraphColumn = null;
        _graphColumnAnimated?.TrySetResult(); _graphColumnAnimated = null;
    }

    /// <summary>Resizes the Graph column the person controls; pinned nodes slide to their new positions.</summary>
    private void SetGraphColumnWidth(double width, bool animate)
    {
        width = ClampGraphColumn(width);
        _graphColumnWidth = width;
        var from = CurrentGraphColumnWidth;
        if (!animate || _motion.Reduced || Math.Abs(from - width) < .5)
        {
            ApplyGraphColumnWidth(width);
            PendingGraphColumn = Task.CompletedTask;
            return;
        }
        StopGraphColumnAnimation();
        var done = _graphColumnAnimated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        PendingGraphColumn = done.Task;
        var content = Required<Control>("GraphContent");
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        const double duration = 220;
        var timer = _animatingGraphColumn = new DispatcherTimer(TimeSpan.FromMilliseconds(1000 / 60d), DispatcherPriority.Render, (_, _) => { });
        timer.Tick += (_, _) =>
        {
            if (_animatingGraphColumn != timer) return;
            var progress = Math.Clamp(System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds / duration, 0, 1);
            var eased = 1 - Math.Pow(1 - progress, 3);
            GraphLaneCanvas.SetColumnWidth(content, from + (width - from) * eased);
            if (progress >= 1) StopGraphColumnAnimation();
        };
        timer.Start();
    }

    private void InitializeGraphColumn()
    {
        var grip = Required<Border>("GraphColumnGrip");
        double? dragStart = null; var dragWidth = 0d;
        grip.PointerPressed += (_, args) =>
        {
            if (!args.GetCurrentPoint(grip).Properties.IsLeftButtonPressed) return;
            if (args.ClickCount == 2) { SetGraphColumnWidth(GraphFitWidth, true); args.Handled = true; return; }
            dragStart = args.GetPosition(this).X; dragWidth = _graphColumnWidth ?? CurrentGraphColumnWidth;
            args.Pointer.Capture(grip); grip.Classes.Add("dragging"); args.Handled = true;
        };
        grip.PointerMoved += (_, args) =>
        {
            if (dragStart is not { } origin) return;
            SetGraphColumnWidth(dragWidth + args.GetPosition(this).X - origin, false);
            args.Handled = true;
        };
        grip.PointerReleased += (_, args) =>
        {
            if (dragStart is null) return;
            dragStart = null; args.Pointer.Capture(null); grip.Classes.Remove("dragging");
        };
        grip.PointerCaptureLost += (_, _) => { dragStart = null; grip.Classes.Remove("dragging"); };
        grip.KeyDown += (_, args) =>
        {
            double? width = args.Key switch
            {
                Key.Left => (_graphColumnWidth ?? CurrentGraphColumnWidth) - GraphLayout.LaneSpacing,
                Key.Right => (_graphColumnWidth ?? CurrentGraphColumnWidth) + GraphLayout.LaneSpacing,
                Key.Home => GraphLayout.MinimumColumnWidth,
                Key.End => GraphFitWidth,
                _ => null
            };
            if (width is null) return;
            SetGraphColumnWidth(width.Value, true); args.Handled = true;
        };
    }

    private void UpdateGraphReferences()
    {
        var updating = _updatingGraph; _updatingGraph = true;
        try
        {
            var text = Required<TextBox>("GraphReferenceFilter").Text ?? "";
            var items = GraphReferenceGroups.Create(_graphReferenceScope?.References ?? [], text, _collapsedReferenceGroups, ToggleReferenceGroup,
                _snapshot is { } snapshot ? GraphWorktreesFor(snapshot.Root) : null, folder => PendingInspection = OpenWorktreeFolderAsync(folder));
            var list = Required<ListBox>("GraphReferences"); list.ItemsSource = items;
            var reference = _graphPage is { } page ? page.Scope.Reference : Required<TextBox>("GraphStartInput").Text;
            list.SelectedItem = items.OfType<GraphReferenceChoice>().FirstOrDefault(item => string.IsNullOrWhiteSpace(reference) ? item.Reference.Kind == "all" : item.Reference.Name == reference);
        }
        finally { _updatingGraph = updating; }
    }

    private void ToggleReferenceGroup(string key)
    {
        if (!_collapsedReferenceGroups.Remove(key)) _collapsedReferenceGroups.Add(key);
        UpdateGraphReferences();
        // Keep keyboard focus on the heading that was toggled after the list is rebuilt.
        Dispatcher.UIThread.Post(() => Required<ListBox>("GraphReferences").GetVisualDescendants().OfType<Button>()
            .FirstOrDefault(button => button.DataContext is GraphReferenceGroup group && group.Key == key)?.Focus(), DispatcherPriority.Loaded);
    }

    private void CloseGraphInspector()
    {
        _graphInspector = false; UpdateGraphInspector();
        ListRegion(Required<ListBox>("GraphCommits"), Required<TextBox>("GraphStartInput")).Focus();
    }

    private void UpdateGraphInspector()
    {
        var row = Required<ListBox>("GraphCommits").SelectedItem as GraphRow;
        var panel = Required<Control>("GraphInspector");
        var show = _graphInspector && row is not null && _graphVisible;
        var reveal = show && !panel.IsVisible;
        panel.IsVisible = show;
        if (reveal) _motion.Reveal(panel);
        Required<Button>("ReviewGraphCommitButton").IsEnabled = _history is not null && _revisions is not null;
        if (row is null || !show) { if (!show) _describingGraph?.Cancel(); return; }
        Required<TextBlock>("GraphCommitTitle").Text = row.Commit.Subject;
        Required<SelectableTextBlock>("GraphCommitIdentity").Text = row.Commit.CommitId;
        Required<TextBlock>("GraphCommitAvatar").Text = row.AvatarInitials;
        Required<Border>("GraphCommitAvatarTile").BorderBrush = this.FindResource(ActualThemeVariant, "Graph.Lane" + row.Lane % 8) as IBrush;
        Required<TextBlock>("GraphCommitAuthor").Text = row.Author;
        Required<TextBlock>("GraphCommitDate").Text = CommitDates.Describe(row.Commit.AuthoredAt);
        Required<ItemsControl>("GraphCommitParents").ItemsSource = row.Commit.Parents.Count == 0
            ? new object[] { "Initial commit" } : row.Commit.Parents.Select(parent => (object)new GraphParentLink(parent, SelectGraphCommit)).ToArray();
        var references = row.Badges.Where(badge => !badge.IsHead).ToArray();
        Required<ItemsControl>("GraphCommitReferences").ItemsSource = references;
        Required<ItemsControl>("GraphCommitReferences").IsVisible = references.Length > 0;
        if (_describedGraphCommit != (row.Commit.CommitId, _snapshot?.Root ?? "")) PendingGraphDetails = DescribeGraphCommitAsync(row);
    }

    private void InitializeGraphCommitPanel()
    {
        var files = Required<ListBox>("GraphCommitFiles");
        files.AddHandler(InputElement.TappedEvent, (_, args) =>
        {
            if ((args.Source as Control)?.FindAncestorOfType<ListBoxItem>(true)?.DataContext is ChangedFileItem item) OpenGraphCommitFile(item);
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        files.AddHandler(InputElement.KeyDownEvent, (_, args) =>
        {
            if (args.Key != Key.Enter || files.SelectedItem is not ChangedFileItem item) return;
            args.Handled = true; OpenGraphCommitFile(item);
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        Required<Button>("GraphCommitTitleToggle").Click += (_, _) =>
        {
            if (string.IsNullOrEmpty(Required<SelectableTextBlock>("GraphCommitBody").Text)) return;
            _graphMessageExpanded = !_graphMessageExpanded; ShowGraphMessage();
        };
        Required<Button>("CopyGraphCommitButton").Click += async (_, _) =>
        {
            if (Required<SelectableTextBlock>("GraphCommitIdentity").Text is not { Length: > 0 } id || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
            try
            {
                await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(clipboard, id);
                _status.Text = "Commit ID copied";
            }
            catch (Exception) { _status.Text = "The commit ID could not be copied"; }
        };
    }

    /// <summary>Reads the message and changed files of the commit shown in the details panel.</summary>
    private async Task DescribeGraphCommitAsync(GraphRow row)
    {
        _describingGraph?.Cancel(); _describingGraph?.Dispose();
        var request = _describingGraph = new CancellationTokenSource(); var token = request.Token;
        var root = _snapshot?.Root; var id = row.Commit.CommitId;
        _describedGraphCommit = null;
        var body = Required<SelectableTextBlock>("GraphCommitBody"); body.Text = null;
        // Each commit opens with its subject alone.
        _graphMessageExpanded = false; ShowGraphMessage();
        var files = Required<ListBox>("GraphCommitFiles"); files.ItemsSource = null;
        var notice = Required<TextBlock>("GraphCommitFilesNotice"); var count = Required<TextBlock>("GraphCommitChangeCount");
        count.Text = "";
        if (root is null || _history is null || _revisions is null)
        {
            notice.Text = "Changed files are unavailable for this repository."; notice.IsVisible = true; return;
        }
        notice.Text = "Reading changes…"; notice.IsVisible = true;
        bool Current() => !_closed && _describingGraph == request && !token.IsCancellationRequested && _snapshot?.Root == root
            && (Required<ListBox>("GraphCommits").SelectedItem as GraphRow)?.Commit.CommitId == id;
        try
        {
            // Let quick keyboard browsing settle before reading Git.
            await Task.Delay(90, token);
            var detail = await _history.CommitAsync(root, id, token);
            if (!Current()) return;
            var message = detail.Message.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
            var lineBreak = message.IndexOf('\n');
            var rest = lineBreak < 0 ? "" : message[(lineBreak + 1)..].Trim();
            body.Text = rest.Length == 0 ? null : HistoryCommitItem.Preview(rest, 4000); ShowGraphMessage();
            ToolTip.SetTip(Required<TextBlock>("GraphCommitAuthor"), detail.Author);
            var comparison = await _revisions.CompareAsync(detail.Comparison(), token);
            if (!Current()) return;
            var items = comparison.Files.Select(file => new ChangedFileItem(new(file.Path, null, ".", file.Status), IsRevision: true)
            { Additions = file.Additions, Deletions = file.Deletions, IsBinary = file.IsBinary }).ToArray();
            files.ItemsSource = items;
            count.Text = items.Length == 1 ? "1 file" : $"{items.Length:N0} files";
            ToolTip.SetTip(count, detail.Parents.Count > 1 ? "Compared with the first parent" : null);
            notice.Text = items.Length == 0 ? "This commit does not change any files." : "";
            notice.IsVisible = items.Length == 0;
            _describedGraphCommit = (id, root);
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (Current()) { notice.Text = error is InspectionException known ? known.Message : "The changes in this commit could not be read."; notice.IsVisible = true; }
        }
    }

    /// <summary>Shows the subject alone, or the whole message once the person unfolds the subject.</summary>
    private void ShowGraphMessage()
    {
        var body = Required<SelectableTextBlock>("GraphCommitBody");
        var toggle = Required<Button>("GraphCommitTitleToggle");
        var chevron = Required<Control>("GraphCommitTitleChevron");
        var more = !string.IsNullOrEmpty(body.Text);
        var expanded = more && _graphMessageExpanded;
        var reveal = expanded && !body.IsVisible;
        body.IsVisible = expanded;
        if (reveal) _motion.Reveal(body);
        toggle.Classes.Set("expandable", more);
        chevron.IsVisible = more; chevron.Classes.Set("collapsed", !expanded);
        var subject = Required<TextBlock>("GraphCommitTitle").Text;
        AutomationProperties.SetName(toggle, more ? $"{subject}. {(expanded ? "Message shown" : "Message hidden")}" : subject);
        ToolTip.SetTip(toggle, more ? expanded ? "Hide the rest of the message" : "Show the rest of the message" : null);
    }

    /// <summary>Opens a file changed by the selected commit in Files, on its history at that commit.</summary>
    private void OpenGraphCommitFile(ChangedFileItem item)
    {
        if (Required<ListBox>("GraphCommits").SelectedItem is not GraphRow row) return;
        PendingInspection = ShowRepositoryFilesAsync(row.Commit.CommitId, item.Path);
    }

    private void SelectGraphCommit(string commitId)
    {
        var list = Required<ListBox>("GraphCommits");
        if (_graphRows.FirstOrDefault(row => row.Commit.CommitId == commitId) is not { } target)
        {
            Required<TextBlock>("GraphNotice").Text = "That parent is outside the loaded window. Load more to reach it.";
            return;
        }
        list.SelectedItem = target; list.ScrollIntoView(target);
    }

    private async Task ReviewGraphCommitAsync()
    {
        if (_snapshot is null || _history is null || _revisions is null || Required<ListBox>("GraphCommits").SelectedItem is not GraphRow row) return;
        _reviewingGraph?.Cancel(); _reviewingGraph?.Dispose();
        var cancellation = _reviewingGraph = new CancellationTokenSource(); var token = cancellation.Token; var root = _snapshot.Root;
        try
        {
            var detail = await _history.CommitAsync(root, row.Commit.CommitId, token);
            if (_closed || cancellation.IsCancellationRequested || _reviewingGraph != cancellation || _snapshot?.Root != root) return;
            var endpoints = detail.Comparison();
            await CompareRevisionsAsync(new(endpoints.BaseName, endpoints.TargetName), endpoints, detail);
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!_closed && !cancellation.IsCancellationRequested && _reviewingGraph == cancellation)
                Required<TextBlock>("GraphNotice").Text = error is InspectionException known ? known.Message : "This commit could not be reviewed.";
        }
    }

    private void FindGraphCommit(bool backwards = false)
    {
        var text = Required<TextBox>("GraphFindInput").Text;
        if (string.IsNullOrEmpty(text)) { Required<TextBox>("GraphFindInput").Focus(); return; }
        var list = Required<ListBox>("GraphCommits"); var start = list.SelectedIndex; var step = backwards ? -1 : 1;
        for (var i = 1; i <= _graphRows.Count; i++)
        {
            var index = (Math.Max(0, start) + step * i + _graphRows.Count) % _graphRows.Count; var row = _graphRows[index];
            if (!(row.Subject + " " + row.Author + " " + row.Commit.CommitId + " " + row.References).Contains(text, StringComparison.OrdinalIgnoreCase)) continue;
            list.SelectedItem = row; list.ScrollIntoView(row); return;
        }
        Required<TextBlock>("GraphNotice").Text = "No matching commit in the loaded window. Load more or choose another reference.";
    }

    private GraphSession CaptureGraph() => new(_graphPage, _graphRows, (Required<ListBox>("GraphCommits").SelectedItem as GraphRow)?.Commit.CommitId,
        _graphVisible, _graphInspector, Required<TextBox>("GraphFindInput").Text, Required<TextBox>("GraphStartInput").Text,
        Required<ListBox>("GraphCommits").FindDescendantOfType<ScrollViewer>()?.Offset.Y ?? 0, Required<TextBlock>("GraphNotice").Text, _graphReferenceScope, Required<TextBox>("GraphReferenceFilter").Text, _graphCatalogPending);

    private void RestoreGraph(GraphSession? saved)
    {
        _updatingGraph = true;
        try
        {
            _graphPage = saved?.Page; _graphReferenceScope = saved?.References; _graphRows = saved?.Rows ?? []; _graphInspector = saved?.Inspector ?? false;
            _graphCatalogPending = saved?.CatalogPending == true;
            ResizeGraphLanes(); _describedGraphCommit = null;
            var list = Required<ListBox>("GraphCommits"); list.ItemsSource = _graphRows;
            list.SelectedItem = _graphRows.FirstOrDefault(row => row.Commit.CommitId == saved?.Selected) ?? _graphRows.FirstOrDefault();
            Required<TextBox>("GraphFindInput").Text = saved?.Search ?? ""; Required<TextBox>("GraphStartInput").Text = saved?.Draft ?? "";
            Required<TextBox>("GraphReferenceFilter").Text = saved?.ReferenceFilter ?? "";
            Required<TextBlock>("GraphNotice").Text = saved is null ? "Choose Graph to read local history." : "Saved graph snapshot · Refresh to read current tips";
            Required<Control>("EmptyGraph").IsVisible = _graphRows.Count == 0;
            Required<TextBlock>("EmptyGraph").Text = saved?.Page is null ? "No graph loaded. Choose Go or Refresh to read local commits." : "No local commits in this scope. Choose another reference or refresh after creating a commit.";
            Required<Button>("MoreGraphButton").IsEnabled = _graphPage is { HasMore: true, Limit: < GraphQuery.MaximumCommits };
            UpdateGraphReferences(); UpdateGraphInspector(); SetGraphVisibility(saved?.Visible == true);
            if (saved?.Visible == true)
            {
                ShowGraph();
                if (_graphCatalogPending && _graphPage is { } page)
                {
                    _readingGraph?.Cancel(); _readingGraph?.Dispose();
                    var request = _readingGraph = new CancellationTokenSource(); var token = request.Token;
                    UpdateGraphNotice(page, page.Scope, " · loading references…");
                    PendingGraphReferences = LoadGraphReferencesAsync(page, _graphRows, request, token);
                }
            }
            if (saved is not null)
            {
                var version = _sessionVersion;
                Dispatcher.UIThread.Post(() =>
                {
                    if (!_closed && version == _sessionVersion && list.FindDescendantOfType<ScrollViewer>() is { } scroll)
                        scroll.Offset = scroll.Offset.WithY(saved.Offset);
                }, DispatcherPriority.Loaded);
            }
        }
        finally { _updatingGraph = false; }
    }
}
