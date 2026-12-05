using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Treesi.Application;
using Treesi.Domain;

namespace Treesi.Desktop;

public sealed partial class MainWindow
{
    private IRecentChangesReader? _recentReader;
    private IRepositoryActivitySource? _activitySource;
    private RecentChangesMonitor? _recentMonitor;
    private CancellationTokenSource? _recentCancellation;
    private readonly DispatcherTimer _recentClock = new() { Interval = TimeSpan.FromSeconds(15) };
    private readonly List<RecentChangeItem> _recentItems = [];
    private RecentChangeItem? _recentSelected;
    private bool _recentVisible, _updatingRecent, _recentDiffPending, _readingRecentCommit, _recentSelectionQueued;
    private bool _refreshingWriteSnapshot, _refreshDeferredAfterWrite;
    private long _recentVersion;
    private Task _recentReady = Task.CompletedTask;
    private string? _recentRepositoryRoot;
    public Task PendingRecentChanges { get; private set; } = Task.CompletedTask;

    private void InitializeRecentChanges(IRecentChangesReader? reader, IRepositoryActivitySource? source)
    {
        _recentReader = reader; _activitySource = source;
        foreach (var editor in new[] { _diff, _before, _after, _mergeEditor.Result }) editor.TextArea.SelectionChanged += (_, _) =>
        {
            if (!_recentVisible || !_recentDiffPending || _recentSelectionQueued || HasRecentTextSelection()) return;
            _recentSelectionQueued = true;
            Dispatcher.UIThread.Post(() =>
            {
                _recentSelectionQueued = false;
                if (_recentVisible && _recentDiffPending && !HasRecentTextSelection() && ActiveReviewPanel is null)
                    PendingRecentChanges = RefreshRecentSelectionAsync();
            });
        };
        Required<Button>("RecentChangesButton").Click += (_, _) => PendingInspection = EnterRecentChangesAsync();
        Required<Button>("RecentRefreshButton").Click += (_, _) => PendingInspection = EnterRecentChangesAsync(keepSelection: true);
        Required<Button>("ApplyRecentUpdatesButton").Click += (_, _) => PendingRecentChanges = RefreshRecentSelectionAsync(force: true);
        var fileOrder = Required<TabStrip>("RecentNavigationTabs");
        Required<Image>("AlphabeticalOrderGlyph").Source = CreateActionGlyph(Appearance.ReviewGlyphs.List,
            ((TabStripItem)fileOrder.Items[0]!).GetObservable(TabStripItem.ForegroundProperty));
        Required<Image>("TreeOrderGlyph").Source = CreateActionGlyph(Appearance.ReviewGlyphs.Tree,
            ((TabStripItem)fileOrder.Items[1]!).GetObservable(TabStripItem.ForegroundProperty));
        fileOrder.SelectionChanged += (_, _) =>
        {
            if (_recentVisible) FilterFiles(loadDiff: false, incremental: true);
        };
        Required<TabStrip>("RecentDiffModes").SelectionChanged += (_, _) =>
        {
            if (_recentVisible && !_updatingRecent) _comparison.SelectedIndex = Required<TabStrip>("RecentDiffModes").SelectedIndex;
        };
        var popup = Required<Popup>("RecentLocationPopup");
        var trigger = Required<Button>("RecentLocationButton");
        var locations = Required<ListBox>("RecentBranches");
        var locationFilter = Required<TextBox>("RecentLocationFilter");
        var locationSurface = Required<Border>("RecentLocationSurface");
        locationSurface.RenderTransformOrigin = new RelativePoint(0, 0, RelativeUnit.Relative);
        popup.Opened += (_, _) => _motion.Reveal(locationSurface);
        popup.Closed += (_, _) => _motion.Stop(locationSurface);
        var notice = Required<TextBlock>("RecentNotice");
        notice.IsVisible = false;
        notice.PropertyChanged += (_, args) =>
        {
            if (args.Property == TextBlock.TextProperty) notice.IsVisible = !string.IsNullOrEmpty(notice.Text);
        };
        locationFilter.TextChanged += (_, _) => UpdateRecentLocations();
        trigger.Click += (_, _) =>
        {
            locationFilter.Text = "";
            UpdateRecentLocations();
            var surface = Required<Border>("RecentLocationSurface");
            var measure = new TextBlock { FontSize = 12, FontWeight = Avalonia.Media.FontWeight.SemiBold };
            var width = 300d;
            foreach (var item in _recentItems)
            {
                measure.Text = item.Name;
                measure.InvalidateMeasure();
                measure.Measure(Size.Infinity);
                width = Math.Max(width, measure.DesiredSize.Width + 94);
            }
            surface.Width = Math.Min(width + 25, Math.Clamp(ClientSize.Width - 32, 100, 640));
            popup.IsOpen = !popup.IsOpen;
            if (popup.IsOpen) Dispatcher.UIThread.Post(() =>
            {
                if (popup.IsOpen) locationFilter.Focus();
            }, DispatcherPriority.Loaded);
        };
        void Choose(RecentChangeItem item)
        {
            popup.IsOpen = false;
            trigger.Focus();
            PendingInspection = SelectRecentTargetAsync(item);
        }
        locations.AddHandler(PointerReleasedEvent, (_, args) =>
        {
            if (args.InitialPressMouseButton == MouseButton.Left && args.Source is Control source &&
                (source as ListBoxItem ?? source.FindAncestorOfType<ListBoxItem>())?.DataContext is RecentChangeItem item)
                Choose(item);
        }, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        locations.AddHandler(KeyDownEvent, (_, args) =>
        {
            if (args.Key == Key.Escape) { popup.IsOpen = false; trigger.Focus(); args.Handled = true; }
            else if (args.Key == Key.Enter && locations.SelectedItem is RecentChangeItem item)
            { args.Handled = true; Choose(item); }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        locationFilter.AddHandler(KeyDownEvent, (_, args) =>
        {
            if (args.Key == Key.Escape) { popup.IsOpen = false; trigger.Focus(); args.Handled = true; }
            else if (args.Key == Key.Down && locations.Items.Count > 0)
            { if (locations.SelectedIndex < 0) locations.SelectedIndex = 0; ListRegion(locations, locations).Focus(); args.Handled = true; }
            else if (args.Key == Key.Enter && (locations.SelectedItem ?? locations.Items.FirstOrDefault()) is RecentChangeItem item)
            { Choose(item); args.Handled = true; }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _recentClock.Tick += (_, _) =>
        {
            if (WindowState == WindowState.Minimized) return;
            foreach (var row in _recentItems) row.Notify();
            UpdateRecentLocationCaption();
            if (_recentDiffPending && !HasRecentTextSelection() && ActiveReviewPanel is null)
                PendingRecentChanges = RefreshRecentSelectionAsync();
        };
        Activated += (_, _) => { if (_recentVisible) PendingRecentChanges = RefreshRecentSelectionAsync(); };
        Closed += (_, _) => ExitRecentChanges();
    }

    private async Task EnterRecentChangesAsync(bool keepSelection = false, int order = 0, string? preferredWorktree = null)
    {
        if (_snapshot is null || _recentReader is null) return;
        var root = _recentVisible && _recentRepositoryRoot is not null ? _recentRepositoryRoot : _snapshot.Root;
        _loading?.Cancel(); _readingGraph?.Cancel(); _reviewingGraph?.Cancel(); _comparingRevisions?.Cancel();
        var previousTarget = keepSelection ? _recentSelected?.Target.Id : null;
        var previousPath = keepSelection ? _files.SelectedFile?.Path : null;
        if (keepSelection) order = Required<TabStrip>("RecentNavigationTabs").SelectedIndex;
        ExitRecentChanges();
        Required<TabStrip>("RecentNavigationTabs").SelectedIndex = order;
        _recentVisible = true;
        var cancellation = _recentCancellation = new CancellationTokenSource(); var token = cancellation.Token; var version = _recentVersion;
        _recentItems.Clear(); _recentSelected = null;
        Required<ListBox>("RecentBranches").IsEnabled = false;
        ShowHistorySidebar(false); ClearRevisionComparison(); ShowComparison();
        _updatingFiles = true;
        try
        {
            _allFiles = [];
            _files.UseAlphabeticalLayout(order == 0);
            _files.UpdateFiles([], null);
        }
        finally { _updatingFiles = false; }
        ShowState("Reading recent changes…", "Loading the current working tree.");

        Required<TextBlock>("RecentNotice").Text = "Reading local branches and worktrees…";
        _recentClock.Start(); UpdateComparisonSidebar();
        try
        {
            var catalog = await _recentReader.CatalogAsync(root, token);
            if (!RecentRequestCurrent(version, token)) return;
            _recentRepositoryRoot = catalog.Root;
            _recentItems.AddRange(catalog.Targets.Select(target => new RecentChangeItem(target)));
            _recentSelected = _recentItems.FirstOrDefault(row => preferredWorktree is not null && SessionRootComparer.Equals(row.Target.WorktreeRoot, preferredWorktree))
                ?? _recentItems.FirstOrDefault(row => row.Target.Id == previousTarget)
                ?? _recentItems.FirstOrDefault(row => SessionRootComparer.Equals(row.Target.WorktreeRoot, root))
                ?? _recentItems.FirstOrDefault();
            _updatingRecent = true;
            try { UpdateRecentLocations(); }
            finally { _updatingRecent = false; }
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _recentReady = ready.Task; StartRecentMonitor(version);
            try
            {
                Required<TextBlock>("RecentNotice").Text = catalog.HasMore ? "First 500 branches · up to 8 monitored worktrees" : "";
                var initial = _recentSelected;
                if (initial is not null) await SelectRecentTargetAsync(initial, initial.Target.Id == previousTarget || preferredWorktree is not null ? previousPath : null);
                else ShowState("No local locations.", "Refresh the repository to check again.");
                if (!RecentRequestCurrent(version, token)) return;
                Required<ListBox>("RecentBranches").IsEnabled = true;
                Dispatcher.UIThread.Post(() => _ = LoadOtherWorktreeSnapshotsAsync(initial, version, token), DispatcherPriority.Background);
            }
            finally { ready.TrySetResult(); }
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (RecentRequestCurrent(version, token)) Required<TextBlock>("RecentNotice").Text = error is InspectionException known ? known.Message : "Recent changes could not be loaded. Refresh to retry.";
        }
        finally { if (RecentRequestCurrent(version, token)) Required<ListBox>("RecentBranches").IsEnabled = true; }
    }

    private async Task LoadOtherWorktreeSnapshotsAsync(RecentChangeItem? initial, long version, CancellationToken token)
    {
        if (!RecentRequestCurrent(version, token)) return;
        foreach (var row in _recentItems.Where(row => row != initial && row.Target.GitDirectory is not null && !row.Target.IsUnavailable).ToArray())
        {
            if (!RecentRequestCurrent(version, token)) return;
            if (row.Snapshot is not null || row.ReadVersion != 0 || row == _recentSelected || !_recentItems.Contains(row)) continue;
            try
            {
                var snapshot = await _recentReader!.ChangesAsync(row.Target, null, null, token);
                if (!RecentRequestCurrent(version, token)) return;
                if (row.ReadVersion == 0) { row.Snapshot = snapshot; row.Notify(); }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception)
            {
                if (!RecentRequestCurrent(version, token)) return;
                if (row.ReadVersion == 0) { row.MonitorState = "Unavailable"; row.Notify(); }
            }
        }
    }

    private bool RecentRequestCurrent(long version, CancellationToken token) => !_closed && _recentVisible && version == _recentVersion && !token.IsCancellationRequested;
    private Task RestoreRecentChangesAsync(int tab) => EnterRecentChangesAsync(order: tab);
    private void StartRecentMonitor(long version, bool reconcile = false)
    {
        _recentMonitor?.Dispose();
        if (_activitySource is null) return;
        var ready = _recentReady;
        var watched = _recentItems.Where(row => row.Target.GitDirectory is not null && !row.Target.IsUnavailable).Select(row => row.Target).ToArray();
        var roots = watched.Where(target => target.WorktreeRoot is not null).ToDictionary(target => target.Id, target => target.WorktreeRoot!, StringComparer.Ordinal);
        ObserveWorkingTrees(watched);
        _recentMonitor = new(_activitySource, watched, async (batch, token) =>
        {
            await ready.WaitAsync(token);
            await Dispatcher.UIThread.InvokeAsync(async () =>
            { var task = ProcessRecentBatchAsync(batch, version, token); PendingRecentChanges = task; await task; });
        }, observed: activity => RecordWorkingTreeActivity(roots, activity));
        if (reconcile) _recentMonitor.Resynchronize();
    }
    private async Task ProcessRecentBatchAsync(IReadOnlyList<RepositoryActivity> batch, long version, CancellationToken token)
    {
        if (!RecentRequestCurrent(version, token)) return;
        var referenceChanges = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            if (batch.Any(activity => activity.References) && _snapshot is not null)
            {
                _graphPage = null;
                var catalog = await _recentReader!.CatalogAsync(_recentRepositoryRoot ?? _snapshot.Root, token);
                if (!RecentRequestCurrent(version, token)) return;
                var scopes = _recentItems.Select(row => row.Target.GitDirectory).ToArray();
                foreach (var target in catalog.Targets)
                {
                    var row = _recentItems.FirstOrDefault(row => row.Target.Id == target.Id);
                    if (row is null) { _recentItems.Add(new(target)); continue; }
                    if (row.Target.CommitId != target.CommitId || row.Target.Branch != target.Branch)
                    { referenceChanges.Add(target.Id); row.ObservedAt = DateTimeOffset.UtcNow; row.Unseen = true; PulseRecentRow(row); }
                    row.Target = target; row.Notify();
                }
                _recentItems.RemoveAll(row => !catalog.Targets.Any(target => target.Id == row.Target.Id));
                if (_recentSelected is { } removed && !_recentItems.Contains(removed))
                { _recentSelected = null; _loading?.Cancel(); _files.UpdateFiles([], null); ShowState("This location is no longer available.", "Choose another branch or worktree."); }
                UpdateRecentLocations();
                if (!scopes.SequenceEqual(_recentItems.Select(row => row.Target.GitDirectory)) || batch.Any(activity => activity.WatchTopology))
                    Dispatcher.UIThread.Post(() => { if (_recentVisible && version == _recentVersion) StartRecentMonitor(version, reconcile: true); });
            }
            foreach (var activity in batch)
            {
                if (activity.References && !activity.Metadata && activity.Paths.Count == 0 && !activity.Resync && !referenceChanges.Contains(activity.TargetId)) continue;
                await ProcessRecentActivityAsync(activity, version, token);
            }
            if (_recentSelected is { Target.WorktreeRoot: null } selected && referenceChanges.Contains(selected.Target.Id))
            {
                if (HasRecentTextSelection() || ActiveReviewPanel is not null || WindowState == WindowState.Minimized)
                { _recentDiffPending = true; UpdateRecentChrome(); }
                else await SelectRecentTargetAsync(selected);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception) { if (RecentRequestCurrent(version, token)) Required<TextBlock>("RecentNotice").Text = "Activity refresh failed. Previous state retained; refresh to retry."; }
    }
    private void ExitRecentChanges()
    {
        _recentVersion++; _recentVisible = false;
        CloseRepositoryWritePanels();
        UpdateRepositoryWriteChrome();
        Required<Border>("RecentFileHeadingIcon").IsVisible = false;
        Required<Popup>("RecentLocationPopup").IsOpen = false;
        _files.UseAlphabeticalLayout(false);
        _recentCancellation?.Cancel(); _recentCancellation?.Dispose(); _recentCancellation = null;
        CancelConflictTally();
        _recentMonitor?.Dispose(); _recentMonitor = null; _recentClock.Stop(); _recentDiffPending = false;
        _activityLog.PauseObserving(Clock());
    }

    private async Task ProcessRecentActivityAsync(RepositoryActivity activity, long version, CancellationToken token)
    {
        if (!RecentRequestCurrent(version, token)) return;
        var row = _recentItems.FirstOrDefault(row => row.Target.Id == activity.TargetId);
        if (row is null) return;
        if (_refreshingWriteSnapshot && row == _recentSelected)
        {
            _refreshDeferredAfterWrite = true;
            return;
        }
        try
        {
            var previous = row.Snapshot;
            var readVersion = ++row.ReadVersion;
            var next = await _recentReader!.ChangesAsync(row.Target, previous, activity, token);
            if (!RecentRequestCurrent(version, token) || row.ReadVersion != readVersion) return;
            var changed = previous is null || previous.MergeInProgress != next.MergeInProgress || !previous.Files.SequenceEqual(next.Files) &&
                !previous.Files.OrderBy(file => file.Path, StringComparer.Ordinal).SequenceEqual(next.Files.OrderBy(file => file.Path, StringComparer.Ordinal));
            var paths = activity.Paths.Select(path => path.TrimEnd('/')).ToHashSet(StringComparer.Ordinal);
            bool Touches(FileChange file) => ContainsPath(file.Path) || file.OriginalPath is { } old && ContainsPath(old);
            bool ContainsPath(string path)
            {
                if (paths.Contains(path)) return true;
                var length = path.Length;
                while (length > 0 && (length = path.LastIndexOf('/', length - 1)) >= 0)
                    if (paths.Contains(path[..length])) return true;
                return false;
            }
            var touched = paths.Count > 0 && next.Files.Any(Touches);
            row.Snapshot = next;
            if (changed || touched)
            {
                row.ObservedAt = DateTimeOffset.UtcNow; row.Unseen = row != _recentSelected;
                PulseRecentRow(row);
            }
            if (activity.Error is not null) { row.MonitorState = "Check monitoring"; Required<TextBlock>("RecentNotice").Text = activity.Error; }
            row.Notify();
            if (row == _recentSelected)
            {
                if (changed || touched) UpdateRecentLocationCaption();
                var selected = _files.SelectedFile?.Change;
                var refreshDiff = _recentDiffPending || activity.Resync || activity.Metadata ||
                    paths.Any(path => Path.GetFileName(path) == ".gitattributes") ||
                    (selected is null ? changed : Touches(selected) || changed && next.Files.FirstOrDefault(file => file.Path == selected.Path) != selected);
                if (!changed && !refreshDiff) return;
                if (refreshDiff && (HasRecentTextSelection() || ActiveReviewPanel is not null || WindowState == WindowState.Minimized))
                { _recentDiffPending = true; UpdateRecentChrome(); return; }

                _recentDiffPending = false;
                var shown = _files.SelectedFile?.Path;
                if (changed || previous is null || !ReferenceEquals(_snapshot, previous))
                    ApplyRecentSnapshot(next, loadDiff: false);
                else
                { _snapshot = next; UpdateConflictBanner(); StartConflictTally(next); }
                var moved = _files.SelectedFile is { } now && now.Path != shown;
                if (refreshDiff || moved) await LoadDiffAsync(live: !moved);
                UpdateRecentChrome();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (RecentRequestCurrent(version, token)) { row.MonitorState = "Update failed"; row.Notify(); Required<TextBlock>("RecentNotice").Text = error is InspectionException known ? known.Message : "Live refresh failed. Previous state retained; refresh to retry."; }
        }
    }

    private async Task SelectRecentTargetAsync(RecentChangeItem item, string? preferredPath = null)
    {
        var version = _recentVersion; var token = _recentCancellation?.Token ?? CancellationToken.None;
        _loading?.Cancel(); _comparingRevisions?.Cancel(); _recentSelected = item; _recentDiffPending = false; item.Unseen = false; item.Notify();
        UpdateComparisonSidebar();
        try
        {
            if (item.Target.WorktreeRoot is not null)
            {
                if (item.Target.GitDirectory is null && !item.Target.IsUnavailable)
                {
                    var catalog = await _recentReader!.CatalogAsync(item.Target.WorktreeRoot, token);
                    if (!RecentRequestCurrent(version, token) || _recentSelected != item) return;
                    foreach (var row in _recentItems)
                        if (catalog.Targets.FirstOrDefault(target => target.Id == row.Target.Id) is { } target)
                        { row.Target = target; row.MonitorState = target.GitDirectory is null ? "Paused · monitor limit" : "Live"; row.Notify(); }
                    StartRecentMonitor(version, reconcile: true);
                }
                var readVersion = ++item.ReadVersion;
                var snapshot = await _recentReader!.ChangesAsync(item.Target, null, null, token);
                if (!RecentRequestCurrent(version, token) || _recentSelected != item || item.ReadVersion != readVersion) return;
                item.Snapshot = snapshot; item.Notify();
                ApplyRecentSnapshot(snapshot, loadDiff: false);
                if (preferredPath is not null && snapshot.Files.Any(file => file.Path == preferredPath))
                    FilterFiles(preferredPath, loadDiff: false, incremental: true);
                if (_files.SelectedFile is not null)
                {
                    SelectRecentFileComparison();
                    await LoadDiffAsync();
                    _files.Focus();
                }
            }
            else if (item.Target.CommitId is { } commit && _history is not null && _revisions is not null && _snapshot is not null)
            {
                var readVersion = ++item.ReadVersion;
                var detail = await _history.CommitAsync(_recentRepositoryRoot ?? _snapshot.Root, commit, token);
                if (!RecentRequestCurrent(version, token) || _recentSelected != item || item.ReadVersion != readVersion) return;
                var endpoints = detail.Comparison();
                _readingRecentCommit = true;
                try { await CompareRevisionsAsync(new(endpoints.BaseName, endpoints.TargetName), endpoints, detail); }
                finally { _readingRecentCommit = false; }
                UpdateComparisonSidebar();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (RecentRequestCurrent(version, token)) ShowState("Location unavailable.", error is InspectionException known ? known.Message : "Refresh to retry this location."); }
    }

    private bool HasRecentTextSelection() => new[] { _diff, _before, _after }.Any(editor => editor.SelectionLength > 0) ||
        _conflictModel is not null && _mergeEditor.Result.SelectionLength > 0;
    private void PulseRecentRow(RecentChangeItem row)
    {
        if (_motion.Reduced) return;
        row.PulseOpacity = 1;
        DispatcherTimer.RunOnce(() => { row.PulseOpacity = 0; row.Notify(); }, TimeSpan.FromMilliseconds(450));
    }
    private async Task RefreshRecentSelectionAsync(bool force = false, bool fromWrite = false)
    {
        if (!_recentVisible || _recentSelected is not { } item) return;
        if (_refreshingWriteSnapshot && !fromWrite)
        {
            _refreshDeferredAfterWrite = true;
            return;
        }
        if (!force && (HasRecentTextSelection() || ActiveReviewPanel is not null || WindowState == WindowState.Minimized)) { _recentDiffPending = true; UpdateRecentChrome(); return; }
        if (force) _recentDiffPending = false;
        if (item.Target.WorktreeRoot is null)
        { _recentDiffPending = false; await SelectRecentTargetAsync(item); UpdateRecentChrome(); return; }
        var token = _recentCancellation?.Token ?? CancellationToken.None; var version = _recentVersion;
        try
        {
            var readVersion = ++item.ReadVersion;
            var next = await _recentReader!.ChangesAsync(item.Target, null, null, token);
            if (!RecentRequestCurrent(version, token) || _recentSelected != item || item.ReadVersion != readVersion) return;
            item.Snapshot = next; item.Notify(); _recentDiffPending = false;
            var shown = _files.SelectedFile?.Path;
            ApplyRecentSnapshot(next, loadDiff: false);
            // A resolved conflict hands the selection to the next one, which loads like a newly chosen file.
            await LoadDiffAsync(live: _files.SelectedFile?.Path == shown, replaceSelectedDiff: force); UpdateRecentChrome();
        }
        catch (OperationCanceledException) { }
        catch (Exception) { if (RecentRequestCurrent(version, token)) Required<TextBlock>("RecentNotice").Text = "Refresh failed. Previous state retained; try again."; }
    }

    private async Task RefreshAfterRepositoryWriteAsync()
    {
        var version = _recentVersion;
        _refreshingWriteSnapshot = true;
        try { await RefreshRecentSelectionAsync(force: true, fromWrite: true); }
        finally
        {
            _refreshingWriteSnapshot = false;
            if (_refreshDeferredAfterWrite)
            {
                _refreshDeferredAfterWrite = false;
                Dispatcher.UIThread.Post(() =>
                {
                    if (!_closed && _recentVersion == version)
                        PendingRecentChanges = RefreshRecentSelectionAsync();
                });
            }
        }
    }

    private void ApplyRecentSnapshot(RepositorySnapshot next, bool loadDiff)
    {
        var selected = SessionRootComparer.Equals(_snapshot?.Root, next.Root) ? _files.SelectedFile?.Path : null;
        // A selected conflict that this snapshot no longer reports as conflicted was resolved, whether it is still listed
        // (Take incoming) or left the list because it now matches HEAD (Keep current). Its successor comes from the list
        // as it was shown before this update, since the resolved file may be gone from the new one.
        var resolved = _recentVisible && selected is not null && _allFiles.Any(file => file.Path == selected && file.IsConflicted) &&
            !next.Files.Any(file => file.Path == selected && file.IsConflicted);
        var preferred = resolved ? ResolvedSuccessor(_files.FileItems, selected!, next.Files) ?? selected : selected;
        _snapshot = next; _allFiles = next.Files;
        // The conflict filter turns itself off once the listed working tree has no conflicts left.
        if (!next.Files.Any(file => file.IsConflicted)) _conflictsOnly = false;
        KeepConflictsVisibleForReview();
        UpdateConflictBanner();
        if (_revisionComparison is not null) ClearRevisionComparison();
        FilterFiles(preferred, loadDiff, incremental: true); _fileCount.Text = next.Files.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        // The badges count conflicts the way the merge editor does, which takes Git a while: they follow in the background.
        StartConflictTally(next);
        // A resolution never ends on an empty selection while files are still listed.
        if (resolved && _files.SelectedFile is null && _files.FileItems.Count > 0)
            FilterFiles(_files.FileItems[0].Path, loadDiff, incremental: true);
        else if (!resolved && selected is not null && !next.Files.Any(file => file.Path == selected))
        { _files.SelectedIndex = -1; ShowState("This file has no pending changes.", "Select another changed file to continue reviewing."); }
        SelectRecentFileComparison();
        UpdateRepositoryWriteChrome();
    }

    private void SelectRecentFileComparison()
    {
        if (!_recentVisible || _revisionComparison is not null || _files.SelectedFile is not { } file) return;
        var index = _comparison.SelectedIndex;
        if (index != 2)
        {
            var working = file.Change.IsUntracked || file.Change.WorkingTreeStatus != ".";
            var staged = !file.Change.IsUntracked && file.Change.IndexStatus != ".";
            if (index == 0 && !working && staged) index = 1;
            else if (index == 1 && !staged && working) index = 0;
        }
        var updating = _updatingFiles; _updatingFiles = true; _updatingRecent = true;
        try { _comparison.SelectedIndex = index; Required<TabStrip>("RecentDiffModes").SelectedIndex = index; }
        finally { _updatingFiles = updating; _updatingRecent = false; }
    }

    private void UpdateRecentLocationCaption()
    {
        Required<Avalonia.Controls.Shapes.Path>("RecentLocationIcon").Data = _recentSelected?.Icon ?? Appearance.ReviewGlyphs.Branch;
        var graph = _graphReferenceScope;
        var currentBranch = graph is not null && SessionRootComparer.Equals(graph.Root, _recentRepositoryRoot ?? _snapshot?.Root)
            ? graph.References.FirstOrDefault(item => item.IsCurrent)?.Name
            : null;
        Required<TextBlock>("RecentLocationName").Text = _recentSelected?.Name
            ?? (currentBranch is null ? "Current worktree" : Graph.GraphLayout.ShortReference(currentBranch));
        Required<TextBlock>("RecentLocationActivity").Text = _recentSelected?.Activity ?? "Branch or worktree";
        ToolTip.SetTip(Required<Button>("RecentLocationButton"), _recentSelected?.Details ?? "Choose branch or worktree");
    }

    private void UpdateRecentLocations()
    {
        var query = Required<TextBox>("RecentLocationFilter").Text?.Trim() ?? "";
        var list = Required<ListBox>("RecentBranches");
        list.ItemsSource = _recentItems.Where(item => item.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            item.Location.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        list.SelectedItem = _recentSelected;
    }

    private void UpdateRecentChrome()
    {
        UpdateRepositoryWriteChrome();
        UpdateRepositoryFilesButton();
        Required<Button>("RecentChangesButton").IsEnabled = _snapshot is not null && _recentReader is not null;
        Required<Button>("WorktreesButton").IsEnabled = _snapshot is not null && _worktrees is not null;
        Required<Button>("RecentChangesButton").Classes.Set("active-mode", _recentVisible);
        ScrollViewer.SetHorizontalScrollBarVisibility(_files, _recentVisible ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto);
        Required<Control>("RecentHeader").IsVisible = Required<Control>("RecentNavigationTabs").IsVisible = _recentVisible;
        Required<Control>("ComparisonEndpoints").IsVisible = Required<Control>("ComparisonNavigationTabs").IsVisible = !_recentVisible;
        Required<Button>("RecentLocationButton").IsVisible = _recentVisible;
        UpdateRecentLocationCaption();
        if (_recentVisible)
        {
            Required<Control>("ComparisonCommitPanel").IsVisible = Required<Control>("HistorySidebar").IsVisible = false;
            Required<Control>("ChangesNavigationHeader").IsVisible = false;
            _files.IsVisible = _filter.IsVisible = true;
            Required<Control>("SelectedBranchHeader").IsVisible = false;
            Required<TextBlock>("SelectedReferenceKind").Text = _recentSelected?.Target.WorktreeRoot is null ? "Branch · latest commit" : _recentSelected.Target.Branch is null ? "Worktree · detached HEAD" : "Branch · worktree";
            Required<TextBlock>("SelectedBranchName").IsVisible = true;
            Required<TextBlock>("SelectedBranchName").Text = _recentSelected?.Name ?? "Recent changes";
            ToolTip.SetTip(Required<Control>("SelectedBranchHeader"), _recentSelected?.Details);
            Required<Button>("CompareRevisionsButton").Classes.Set("active-mode", false);
        }
        UpdateRecentDiffModeVisibility();
        if (_recentVisible) _comparison.IsVisible = false;
        // The merge editor's toolbar holds this row; pending updates apply on their own once no text is selected.
        Required<Control>("ApplyRecentUpdatesButton").IsVisible = _recentVisible && _recentDiffPending && _conflictModel is null;
        UpdateConflictNavigation();
    }
}
