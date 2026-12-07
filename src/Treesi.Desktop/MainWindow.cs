using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using AvaloniaEdit;
using Treesi.Application;
using Treesi.Desktop.Appearance;
using Treesi.Desktop.Workspaces;
using Treesi.Domain;

namespace Treesi.Desktop;

public sealed partial class MainWindow : Window
{
    private readonly IInspectionService _inspector;
    private readonly ThemeController _appearance;
    private readonly TextBlock _repositoryName, _repositoryLabel, _fileTitle, _comparisonLabel, _status, _fileCount, _added, _removed, _emptyTitle, _emptyDescription;
    private readonly FileTreeView _files;
    private readonly TextBox _filter, _search;
    private readonly TextEditor _diff;
    private readonly ComboBox _comparison, _themes;
    private readonly Button _refresh, _cancel, _findNext;
    private readonly Control _emptyState, _diffLabel;
    private readonly DiffDecoration _decoration;
    private readonly WorkspaceMotion _motion;
    private IReadOnlyList<FileChange> _allFiles = [];
    private RepositorySnapshot? _snapshot;
    private CancellationTokenSource? _opening, _loading;
    private bool _updatingFiles;
    private bool _closed;
    private readonly IRepositoryFolderPicker _repositoryFolders;
    public Task PendingInspection { get; private set; } = Task.CompletedTask;
    public Task PendingMotion => _motion.Pending;

    public MainWindow(IInspectionService inspector, string? initialPath, ThemeController appearance, IMotionPreferenceStore? motionPreferences = null, IWorkspaceHistoryStore? workspaceHistory = null, IRevisionService? revisions = null, IHistoryService? history = null, IWorkspaceCatalogStore? workspaceCatalog = null, IGraphService? graphs = null, IWorktreeService? worktrees = null, GraphicsPreferences? graphics = null, IRepositoryProfileReader? profiles = null, IRepositoryFolderPicker? folderPicker = null, bool showStartupSplash = false, IComparisonHistoryService? comparisonHistory = null, IRecentChangesReader? recentChanges = null, IRepositoryActivitySource? activitySource = null, IRepositoryFilesReader? repositoryFiles = null, RepositoryWriteService? writer = null, RepositorySyncService? sync = null, RepositoryMergeService? merge = null, ICommitSearchService? commitSearch = null, ISearchPreferenceStore? searchPreferences = null, ITextSearchService? textSearch = null, IReadingPreferenceStore? readingPreferences = null, WorktreeWriteService? worktreeWriter = null)
    {
        _inspector = inspector;
        _comparisonHistory = comparisonHistory;
        _profiles = profiles;
        _revisions = revisions;
        _worktreeWriter = worktreeWriter;
        _history = history;
        _graphs = graphs;
        _worktrees = worktrees;
        _appearance = appearance;
        AvaloniaXamlLoader.Load(this);
        _repositoryFolders = folderPicker ?? new RepositoryFolderPicker(() => StorageProvider);
        Required<Image>("WorkspaceBrandImage").Source = BrandImages.Small(_appearance.Current);
        _repositoryName = Required<TextBlock>("RepositoryName"); _repositoryLabel = Required<TextBlock>("RepositoryLocation");
        _fileTitle = Required<TextBlock>("FileTitle"); _comparisonLabel = Required<TextBlock>("ComparisonDescription");
        _status = Required<TextBlock>("OperationStatus"); _fileCount = Required<TextBlock>("FileCount");
        _added = Required<TextBlock>("AddedCount"); _removed = Required<TextBlock>("RemovedCount");
        _emptyTitle = Required<TextBlock>("EmptyTitle"); _emptyDescription = Required<TextBlock>("EmptyDescription");
        _files = Required<FileTreeView>("ChangedFiles"); _filter = Required<TextBox>("FileFilter");
        _search = Required<TextBox>("DiffSearch"); _diff = Required<TextEditor>("DiffEditor");
        _comparison = Required<ComboBox>("ComparisonSelector"); _themes = Required<ComboBox>("ThemeSelector");
        _refresh = Required<Button>("RefreshButton"); _cancel = Required<Button>("CancelButton");
        _findNext = Required<Button>("FindNextButton");
        _filter.IsEnabled = false; _comparison.IsEnabled = false;
        _search.IsEnabled = false; _findNext.IsEnabled = false;
        _emptyState = Required<Control>("EmptyState"); _diffLabel = Required<Control>("DiffLabel");
        _diff.Options.EnableHyperlinks = false;
        _diff.Options.EnableEmailHyperlinks = false;
        _diff.Options.AllowScrollBelowDocument = false;
        _decoration = new DiffDecoration(_diff, ruler: Required<DiffOverviewRuler>("DiffEditorRuler"));
        _motion = new WorkspaceMotion(this) { Reduced = motionPreferences?.Load() ?? false };
        var reduceMotion = Required<CheckBox>("ReduceMotionToggle");
        reduceMotion.IsChecked = _motion.Reduced;
        reduceMotion.PropertyChanged += (_, args) =>
        {
            if (args.Property != CheckBox.IsCheckedProperty) return;
            _motion.Reduced = reduceMotion.IsChecked == true;
            if (_motion.Reduced) Required<ProgressBar>("BusyIndicator").IsIndeterminate = false;
            if (motionPreferences is not null && !motionPreferences.Save(_motion.Reduced))
                _status.Text = "Motion preference changed for this session; it could not be saved.";
        };
        InitializeModals(graphics);
        InitializeMergeEditor();
        InitializeDiffWorkspace();
        InitializePresentation();
        InitializeDiffOptions();
        InitializeRevisions();
        InitializeHistory();
        InitializeComparisonSidebar();
        InitializeGraph();
        InitializeRecentChanges(recentChanges, activitySource);
        InitializeRepositorySync(sync);
        InitializeRepositoryMerge(merge);
        InitializeConflictBanner();
        InitializeRepositoryWrites(writer);
        InitializeRepositoryFiles(repositoryFiles);
        InitializeAccessibility();
        InitializeSearchEverywhere(commitSearch, textSearch, searchPreferences);
        InitializeReading(readingPreferences);
        InitializeErrorNotice();
        InitializeSessions();
        _themes.ItemsSource = ThemeCatalog.All;
        _themes.SelectedItem = appearance.Current;
        _themes.SelectionChanged += (_, _) =>
        {
            if (_themes.SelectedItem is ThemeDefinition theme && !_appearance.Apply(theme))
                _status.Text = "Theme changed for this session; the preference could not be saved.";
        };
        _appearance.Changed += OnThemeChanged;
        _files.FileSelected += () =>
        {
            UpdateRepositoryWriteChrome();
            if (_updatingFiles) return;
            SelectRecentFileComparison();
            PendingInspection = LoadDiffAsync();
        };
        _comparison.SelectionChanged += (_, _) => { if (!_updatingFiles) PendingInspection = LoadDiffAsync(); };
        _filter.PropertyChanged += (_, args) => { if (args.Property == TextBox.TextProperty) FilterFiles(); };
        Required<Button>("OpenFolderButton").Click += async (_, _) => await PickAsync(false);
        Required<Button>("OpenFileButton").Click += async (_, _) => await PickAsync(true);
        _refresh.Click += (_, _) => PendingInspection = RefreshWorkspaceAsync();
        _cancel.Click += (_, _) => { Cancel(); _status.Text = _isOpeningWorkspace ? "Cancelling opening…" : "Cancelling inspection…"; };
        _findNext.Click += (_, _) => FindNext();
        _search.KeyDown += (_, args) => { if (args.Key == Key.Enter) { FindNext((args.KeyModifiers & KeyModifiers.Shift) != 0); args.Handled = true; } };
        KeyDown += async (_, args) =>
        {
            if (HandleReviewNavigation(args)) return;
            if (!_graphVisible && !Required<Control>("HomeSurface").IsVisible && HandleMergeKeys(args)) return;
            if (!_graphVisible && !Required<Control>("HomeSurface").IsVisible && (args.KeyModifiers & KeyModifiers.Alt) != 0 && args.Key is Key.Up or Key.Down)
            {
                NavigateBlock(args.Key == Key.Up ? -1 : 1); args.Handled = true; return;
            }
            if (args.Key == Key.Escape)
            {
                if (_modals.Dismiss()) { }
                else if (Required<Control>("WorktreesPanel").IsVisible) CloseWorktrees();
                else if (Required<Control>("WorkspacePickerPanel").IsVisible) CloseWorkspacePicker();
                else if (_graphVisible && _graphInspector) CloseGraphInspector();
                else if (Required<Control>("CommitDetailsPanel").IsVisible) CloseCommitDetails();
                else if (Required<Control>("RevisionPanel").IsVisible) CloseRevisionPicker();
                else if (Required<Control>("DiffOptionsPanel").IsVisible) CloseComparisonOptions();
                else if (Required<Control>("OpenRecoveryNotice").IsVisible) DismissOpenRecovery();
                else if (_isOpeningWorkspace) Cancel();
                else if (Required<Control>("HomeSurface").IsVisible && _snapshot is not null) ShowComparison();
                else if (_focusMode) SetFocusMode(false);
                else Cancel();
                args.Handled = true;
                return;
            }
            if ((args.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) == 0) return;
            switch (args.Key)
            {
                case Key.O: args.Handled = true; await PickAsync(false); break;
                case Key.R:
                    args.Handled = true;
                    PendingInspection = RepositoryFilesVisible ? _repositoryFiles!.BrowseAsync()
                        : _graphVisible ? RefreshGraphAsync() : RefreshWorkspaceAsync();
                    await PendingInspection;
                    break;
                case Key.B:
                    if (Required<Control>("HomeSurface").IsVisible) break;
                    args.Handled = true; ToggleFilesPanel(); break;
                case Key.F:
                    if (Required<Control>("HomeSurface").IsVisible) break;
                    args.Handled = true;
                    if ((args.KeyModifiers & KeyModifiers.Shift) != 0) SetFocusMode(!_focusMode);
                    else FocusFind();
                    break;
            }
        };
        InitializeWorkspaces(workspaceHistory, initialPath);
        InitializeWorkspaceGroups(workspaceCatalog);
        InitializeRepositoryNavigation();
        InitializeActionIcons();
        InitializeWorktrees();
        InitializeFileDrop();
        Closed += (_, _) =>
        {
            SaveCurrentWorkspace();
            _repositoryTabs.Clear(); _activeRepositoryTab = null;
            _closed = true;
            DropConflictPrefetch();
            _diffSyntax.Cancel();
            ExitRepositoryFiles();
            CloseWorktrees(false);
            _readingGraph?.Cancel(); _readingGraph?.Dispose(); _readingGraph = null;
            _reviewingGraph?.Cancel(); _reviewingGraph?.Dispose(); _reviewingGraph = null;
            CancelWorkspaceRootCheck();
            _readingProfiles?.Cancel(); _readingProfiles?.Dispose();
            Cancel(); _appearance.Changed -= OnThemeChanged;
            _opening?.Dispose(); _opening = null;
            _loading?.Dispose(); _loading = null;
            _comparingRevisions?.Dispose(); _comparingRevisions = null;
            _listingReferences?.Dispose(); _listingReferences = null;
            _listingHistory?.Dispose(); _choosingCommit?.Dispose(); _readingComparisonCommits?.Dispose(); _loadingCrossCommits?.Dispose();
            _decoration.Dispose();
            _beforeDecoration.Dispose(); _afterDecoration.Dispose();
            _motion.Dispose();
        };
        Opened += (_, _) => { ApplyPresentation(); UpdateLayout(); _modals.Place(); UpdateLayout(); };
        InitializeLoading(initialPath, showStartupSplash);
        InitializeExternalLaunch();
    }

    private T Required<T>(string name) where T : Control => this.FindControl<T>(name) ?? throw new InvalidOperationException($"Missing control: {name}");

    private void OnThemeChanged(ThemeDefinition theme)
    {
        Required<Image>("WorkspaceBrandImage").Source = BrandImages.Small(theme);
        _themes.SelectedItem = theme;
        _decoration.Refresh();
        _beforeDecoration.Refresh(); _afterDecoration.Refresh();
        _motion.Reveal(Required<Control>("FileHeading"));
    }

    private async Task PickAsync(bool file)
    {
        if (file)
        {
            if (await _repositoryFolders.PickFileAsync("Open a file inside a Git repository") is { } path && !_closed) await OpenWorkingRepositoryAsync(path);
        }
        else
        {
            if (await _repositoryFolders.PickAsync("Open a Git repository") is { } path && !_closed) await OpenRepositoryAsync(path);
        }
    }

    public Task OpenRepositoryAsync(string path) => OpenChosenRepositoryAsync(path, null);

    private async Task OpenWorkspaceAsync(string path, WorkspaceEntry? resume, bool? temporary = null, Guid? attachToWorkspace = null, bool showGraph = true)
    {
        ExitRecentChanges();
        CloseWorkspacePicker(false);
        CloseWorktrees(false);
        Required<Control>("CommitDetailsPanel").IsVisible = false;
        Cancel();
        SaveRepositorySession();
        _sessionVersion++; _conflictsOnly = _reviewingConflicts = false; // The conflict filter belongs to the repository being reviewed.
        CloseRevisionPicker(true, false);
        _comparingRevisions?.Dispose(); _comparingRevisions = null; _isComparingRevisions = false;
        CloseComparisonOptions(false);
        SaveCurrentWorkspace();
        var previous = _revisionComparison is null ? _files.SelectedFile?.Path : _workingSelectedPath;
        var previousRoot = _snapshot?.Root;
        var wasHome = Required<Control>("HomeSurface").IsVisible;
        _opening?.Dispose();
        var cancellation = _opening = new CancellationTokenSource(); var token = cancellation.Token;
        _isOpeningWorkspace = true;
        Required<Button>("DiffOptionsButton").IsEnabled = false;
        Required<Button>("CompareRevisionsButton").IsEnabled = false;
        Required<Button>("HistoryButton").IsEnabled = false;
        _files.IsEnabled = false; _filter.IsEnabled = false; _comparison.IsEnabled = false;
        Required<Control>("OpenRecoveryNotice").IsVisible = false;
        Required<TextBlock>("HomeNotice").IsVisible = false;
        Required<Button>("RetryOpenButton").IsVisible = false;
        SetBusy(true); _status.Text = "Opening location…";
        BeginRepositoryLoader(cancellation, "Opening repository…");
        try
        {
            var openGraph = showGraph && _graphs is not null;
            var snapshot = openGraph
                ? await OpenForHistoryWithOperationAsync(path, token)
                : await _inspector.InspectAsync(path, token);
            if (_opening != cancellation || _closed) return;
            if (cancellation.IsCancellationRequested)
            {
                _status.Text = "Opening cancelled; no new workspace was loaded.";
                return;
            }
            var isTemporary = temporary ?? (attachToWorkspace is null && !RepositoryBelongsToWorkspace(snapshot.Root));
            if (FindRepositoryTab(snapshot.Root, isTemporary) is null && _repositoryTabs.Count >= MaximumRepositoryTabs)
                throw new InspectionException("session_limit", "Eight repository tabs are already open. Close a tab before opening another repository.");
            if (attachToWorkspace is { } workspaceId) _workspaceCatalog.AddRepository(workspaceId, snapshot.Root);
            _updatingFiles = true;
            try
            {
                if (!SessionRootComparer.Equals(snapshot.Root, previousRoot))
                {
                    ResetWorkspaceDiffOptions();
                    _search.Text = ""; _viewOptions = new();
                    foreach (var decoration in new[] { _decoration, _beforeDecoration, _afterDecoration }) decoration.SetViewOptions(_viewOptions);
                    UpdateOptionsIndicator();
                    _comparison.SelectedIndex = 0; _diffMode.SelectedIndex = 0;
                    _focusMode = false; _filesPanelVisible = true; ApplyPresentation();
                }
                ClearRevisionComparison();
                _files.SetFiles([]);
                _filter.Text = "";
                if (resume is not null)
                {
                    _comparison.SelectedIndex = (int)resume.Comparison;
                    _diffMode.SelectedIndex = resume.Split ? 1 : 0;
                    _focusMode = false; _filesPanelVisible = resume.FilesVisible; ApplyPresentation();
                }
            }
            finally { _updatingFiles = false; }
            _snapshot = snapshot; _allFiles = snapshot.Files;
            UpdateConflictBanner();
            if (!SessionRootComparer.Equals(snapshot.Root, previousRoot)) RestoreGraph(null);
            RegisterRepositoryTab(snapshot, isTemporary);
            UpdateRepositoryEmptyState();
            var selected = snapshot.SelectedPath ?? resume?.SelectedPath ?? (snapshot.Root == previousRoot ? previous : null);
            if (selected is not null && !_allFiles.Any(item => item.Path == selected))
                _allFiles = [new FileChange(selected, null, ".", "."), .. _allFiles];
            _repositoryName.Text = Path.GetFileName(snapshot.Root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            _repositoryLabel.Text = snapshot.Root;
            ToolTip.SetTip(_repositoryLabel, snapshot.Root);
            _refresh.IsEnabled = true;
            _isOpeningWorkspace = false;
            if (openGraph) { RestoreGraph(null); ShowState("Choose a file to inspect its changes.", "Open Recent changes to inspect the working tree."); ShowGraph(); }
            else ShowComparison();
            _failedWorkspace = null;
            if (!openGraph || _allFiles.Count > 0) FilterFiles(selected, loadDiff: !openGraph);
            _fileCount.Text = snapshot.Files.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (!openGraph && _allFiles.Count == 0)
            {
                _fileTitle.Text = "Working tree is clean";
                _comparisonLabel.Text = "No local file changes were reported.";
                ShowState("All clear.", "Your working tree has no reported changes. Refresh when you are ready to check again.");
                _status.Text = "Inspection complete · Submodule contents excluded";
            }
            var saved = CurrentWorkspace() is not { } current || _workspaceHistory.Remember(current);
            if (openGraph) PendingInspection = LoadGraphAsync(reference: "HEAD", currentBranch: true);
            await PendingInspection;
            if (wasHome && !openGraph && _opening == cancellation && !cancellation.IsCancellationRequested) FocusComparison();
            if (_opening == cancellation && !cancellation.IsCancellationRequested && !saved)
                _status.Text = "Workspace opened for this session; the recent shortcut could not be saved.";
        }
        catch (OperationCanceledException) { if (_opening == cancellation) _status.Text = "Opening cancelled; no new workspace was loaded."; }
        catch (Exception exception) { if (_opening == cancellation && !cancellation.IsCancellationRequested) ShowOpenFailure(path, resume, exception, temporary, attachToWorkspace, showGraph); }
        finally
        {
            EndRepositoryLoader(cancellation);
            if (_opening == cancellation)
            {
                _isOpeningWorkspace = false;
                _files.IsEnabled = true;
                _filter.IsEnabled = _snapshot is not null; _comparison.IsEnabled = _snapshot is not null;
                Required<Button>("DiffOptionsButton").IsEnabled = _snapshot is not null && _conflictModel is null;
                Required<Button>("CompareRevisionsButton").IsEnabled = _snapshot is not null && _revisions is not null;
                Required<Button>("HistoryButton").IsEnabled = _snapshot is not null && _history is not null && _revisions is not null;
                SetBusy(false);
            }
        }
    }

    private void FilterFiles(string? preferred = null, bool loadDiff = true, bool incremental = false)
    {
        if (_updatingFiles || _closed) return;
        preferred ??= _files.SelectedFile?.Path;
        var alphabetical = _recentVisible && Required<Avalonia.Controls.Primitives.TabStrip>("RecentNavigationTabs").SelectedIndex == 0;
        var filtered = _allFiles.Where(file => file.Path.Contains(_filter.Text ?? "", StringComparison.OrdinalIgnoreCase))
            .Select(file => new ChangedFileItem(file, _revisionComparison is not null, _recentVisible) { ShowDirectory = alphabetical, ConflictCount = ConflictCountFor(file) }).ToArray();
        (filtered, preferred) = ApplyConflictView(filtered, preferred, alphabetical);
        _updatingFiles = true;
        try
        {
            _files.UseAlphabeticalLayout(alphabetical, groupConflicts: GroupsConflictedFiles);
            if (incremental || _recentVisible) _files.UpdateFiles(filtered, preferred);
            else _files.SetFiles(filtered, preferred);
        }
        finally { _updatingFiles = false; }
        UpdateConflictNavigation();
        if (filtered.Length == 0 && _snapshot is not null)
        {
            _loading?.Cancel();
            Required<Border>("RecentFileHeadingIcon").IsVisible = false;
            if (_revisionComparison is { Endpoints: var endpoints } && _allFiles.Count == 0)
            {
                _fileTitle.Text = "No changed files";
                _comparisonLabel.Text = $"{endpoints.EffectiveBaseCommitId[..8]} → {endpoints.TargetCommitId[..8]}";
                ShowState("No changed files between these commits.", "Submodule contents are excluded. Choose another comparison or return to working changes.");
                _status.Text = "Revision comparison complete · 0 files";
            }
            else if (_recentVisible && _allFiles.Count == 0)
            {
                _fileTitle.Text = "Working tree is clean";
                _comparisonLabel.Text = "Recent changes";
                ShowState("No pending changes.", "Saved changes will appear here when detected.");
                _status.Text = "Working tree is clean";
            }
            else
            {
                _fileTitle.Text = _allFiles.Count == 0 ? "Working tree is clean" : "No matching files";
                ShowState("No matching files.", "Try a different file name or clear the filter to see all changes.");
                _status.Text = "No files match the current filter";
            }
        }
        if (loadDiff) PendingInspection = LoadDiffAsync();
    }

    private async Task LoadDiffAsync(DiffOptions? rollbackOptions = null, bool live = false, bool replaceSelectedDiff = false)
    {
        if (_closed) return;
        _loading?.Cancel(); _loading?.Dispose(); _loading = null;
        if (_snapshot is null || _files.SelectedFile is not { } item) return;
        var cancellation = _loading = new CancellationTokenSource(); var token = cancellation.Token;
        var requestedOptions = _diffOptions;
        // A live refresh keeps the merge editor in place while it checks whether the conflict changed.
        var retain = (live || rollbackOptions is not null) && _currentDiff is not null || live && _conflictModel is not null;
        var comparison = _comparison.SelectedIndex switch { 1 => Comparison.Staged, 2 => Comparison.Head, _ => Comparison.WorkingTree };
        _fileTitle.Text = item.Name;
        if (!retain)
        {
            UpdateComparisonDescription();
            ShowState("Loading differences…", "Reading the selected file and comparison.");
        }
        else if (!live) { _search.IsEnabled = _findNext.IsEnabled = false; }
        if (!live)
        {
            Required<Button>("DiffOptionsButton").IsEnabled = false;
        }
        _status.Text = "Loading diff…"; if (!live) SetBusy(true);
        var start = Stopwatch.GetTimestamp();
        try
        {
            var revisions = _revisionComparison;
            // A live refresh of the conflict on screen checks its fingerprint first and rereads the model only when it moved.
            // A file another program holds open keeps the editor and its draft as they are until its next change.
            if (live && await CheckShownConflictAsync(item.Change, token) is var shownState && shownState != ShownConflictState.Changed)
            {
                if (_closed || _loading != cancellation) return;
                if (shownState == ShownConflictState.Unreadable) { _status.Text = ConflictFileInUseStatus; return; }
                _mergeEditor.OutsideChange = false;
                _status.Text = "Live · no new differences";
                return;
            }
            if (_closed || _loading != cancellation) return;
            var (model, prefetched) = await ReadConflictForShowingAsync(item.Change, live, token);
            if (_closed || _loading != cancellation) return;
            if (model is not null) token.ThrowIfCancellationRequested();
            if (ShowConflictRead(item.Path, model, live, replaceSelectedDiff, start))
            {
                // A conflict opened from the background read is confirmed against the working tree, then the next one
                // is read ahead in turn.
                if (!live && _conflictModel?.Path == item.Path)
                {
                    if (prefetched) PendingConflictConfirmation = ConfirmThenPrefetchAsync(item);
                    else PrefetchNextConflict(item.Path);
                }
                return;
            }
            ConflictReview? reviewed = null;
            var result = _merge is { } mergeService && _snapshot.MergeInProgress && item.Change.IsConflicted && CurrentWriteTarget() is { } mergeTarget
                ? (reviewed = await mergeService.ReadConflictAsync(mergeTarget, item.Path, requestedOptions, token)).Diff
                : revisions is not null && _revisions is not null
                ? await _revisions.DiffAsync(revisions.Endpoints, item.Path, requestedOptions, token)
                : _recentVisible && _recentReader is not null ? await _recentReader.DiffAsync(_snapshot, item.Path, comparison, requestedOptions, token)
                : await _inspector.DiffAsync(_snapshot.Root, item.Path, comparison, token, requestedOptions);
            if (_closed || _loading != cancellation) return;
            if (cancellation.IsCancellationRequested)
            {
                if (rollbackOptions is not null) RestoreComparisonOptions(rollbackOptions, requestedOptions, "Reload cancelled."); else if (!live) ShowCancelledDiff();
                return;
            }
            if (live && ((!replaceSelectedDiff && HasRecentTextSelection()) || WindowState == WindowState.Minimized))
            { _recentDiffPending = true; UpdateRecentChrome(); return; }
            if (live && _currentDiff is { } current && current.Path == result.Path && current.Patch == result.Patch &&
                current.Comparison == result.Comparison && _mergeConflict?.Fingerprint == reviewed?.Fingerprint)
            { _status.Text = "Live · no new differences"; return; }
            if (retain && !live && (result.Patch.Length > TextPreview.CharacterLimit || result.IsBinary))
            {
                RestoreComparisonOptions(rollbackOptions!, requestedOptions, result.IsBinary ? "The new result is binary." : $"The result exceeds the {TextPreview.CharacterLimit:N0}-character preview limit. Use narrower context or the CLI.");
                return;
            }
            PreparedDiff? prepared = null;
            if (!result.IsBinary && result.Patch.Length is >= 16000 and <= TextPreview.CharacterLimit)
            {
                prepared = await Task.Run(() => PreparedDiff.Create(result), token);
                if (_closed || _loading != cancellation) return;
                token.ThrowIfCancellationRequested();
                if (live && ((!replaceSelectedDiff && HasRecentTextSelection()) || WindowState == WindowState.Minimized))
                { _recentDiffPending = true; UpdateRecentChrome(); return; }
            }
            var anchor = retain && !live ? CaptureSourceAnchor() : null;
            var positions = live ? new[] { CaptureEditor(_diff), CaptureEditor(_before), CaptureEditor(_after) } : null;
            UpdateComparisonDescription();
            if (reviewed is not null) _comparisonLabel.Text = "Current branch → incoming branch";
            if (result.Patch.Length > TextPreview.CharacterLimit)
                ShowState("This change is too large to preview.", $"The desktop preview is limited to {TextPreview.CharacterLimit:N0} characters. Narrow your selection or use the structured CLI.");
            else if (result.IsBinary)
                ShowState("Binary file changed.", "A text comparison is not available for this file.");
            else if (result.Patch.Length == 0 && reviewed is null)
                ShowState(_diffOptions.Whitespace == WhitespaceMode.Exact ? "No differences here." : "No differences for these options.",
                    _diffOptions.Whitespace == WhitespaceMode.Exact ? "This file has no changes for the selected comparison. Try another comparison above." :
                    "Whitespace is being ignored. Return to Exact in Options to verify all changes.");
            else
            {
                _mergeConflict = reviewed;
                SetWorkspaceDiff(result, animate: !live, prepared);
                _emptyState.IsVisible = false; _diffLabel.IsVisible = true;
                _search.IsEnabled = true; _findNext.IsEnabled = true;
                if (anchor is { } saved) RestoreSourceAnchor(saved, result);
                if (positions is not null)
                {
                    void RestoreLivePosition()
                    {
                        if (_closed || !ReferenceEquals(_currentDiff, result)) return;
                        var editors = new[] { _diff, _before, _after };
                        for (var i = 0; i < editors.Length; i++)
                        { editors[i].ScrollToHorizontalOffset(positions[i].Horizontal); editors[i].ScrollToVerticalOffset(positions[i].Vertical); }
                    }
                    RestoreLivePosition(); Avalonia.Threading.Dispatcher.UIThread.Post(RestoreLivePosition, Avalonia.Threading.DispatcherPriority.Loaded);
                }
            }
            var added = result.Hunks.Sum(hunk => hunk.Lines.Count(line => line.Kind == DiffLineKind.Added));
            var removed = result.Hunks.Sum(hunk => hunk.Lines.Count(line => line.Kind == DiffLineKind.Removed));
            _added.Text = $"+{added}"; _removed.Text = $"−{removed}";
            // Blocks are runs of changed lines, as the block counter shows them; a result that is not shown has its hunks.
            var blocks = ReferenceEquals(_currentDiff, result) ? _unifiedBlocks.Count : result.Hunks.Count;
            _status.Text = $"{blocks} change {(blocks == 1 ? "block" : "blocks")} · {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F0} ms";
        }
        catch (OperationCanceledException)
        {
            if (_loading == cancellation)
            {
                if (rollbackOptions is not null) RestoreComparisonOptions(rollbackOptions, requestedOptions, "Reload cancelled."); else if (!live) ShowCancelledDiff();
            }
        }
        catch (Exception exception)
        {
            if (_loading == cancellation)
            {
                if (rollbackOptions is not null) RestoreComparisonOptions(rollbackOptions, requestedOptions, cancellation.IsCancellationRequested ? "Reload cancelled." : exception is InspectionException known ? known.Message : "The comparison could not be reloaded.");
                else if (live) _status.Text = "Live refresh interrupted; previous diff retained. Refresh to retry.";
                else if (cancellation.IsCancellationRequested) ShowCancelledDiff();
                else ShowError(exception);
            }
        }
        finally
        {
            if (_loading == cancellation)
            {
                if (live) _search.IsEnabled = _findNext.IsEnabled = _currentDiff is not null;
                SetBusy(false);
                Required<Button>("DiffOptionsButton").IsEnabled = _snapshot is not null && !_isOpeningWorkspace && !_isComparingRevisions && _conflictModel is null;
            }
        }
    }

    private void ShowState(string title, string description)
    {
        _emptyState.IsVisible = true; _diff.IsVisible = false; _diffLabel.IsVisible = false;
        _search.IsEnabled = false; _findNext.IsEnabled = false;
        _emptyTitle.Text = title; _emptyDescription.Text = description;
        _decoration.Clear(); _added.Text = "+0"; _removed.Text = "−0";
        _motion.Stop();
        ClearDiffWorkspace();
    }

    private void FocusFind()
    {
        if (RepositoryFilesVisible) _repositoryFiles!.FocusSearch();
        else if (_graphVisible) Required<TextBox>("GraphFindInput").Focus();
        else _search.Focus();
    }

    private void FindNext(bool backwards = false)
    {
        var term = _search.Text;
        if (string.IsNullOrEmpty(term)) { _search.Focus(); return; }
        if (MergeEditorShown)
        {
            _status.Text = _mergeEditor.Find(term, backwards) ? "Match selected in merge" : "Text not found in the merge";
            return;
        }
        if (_currentDiff is null) { _status.Text = "There is no text diff to search"; return; }
        var editor = ActiveEditor;
        var text = editor.Text;
        var next = backwards ? editor.SelectionStart > 0 && text.Length > 0 ? text.LastIndexOf(term, Math.Min(editor.SelectionStart - 1, text.Length - 1), StringComparison.OrdinalIgnoreCase) : -1
            : text.IndexOf(term, Math.Min(editor.SelectionStart + editor.SelectionLength, text.Length), StringComparison.OrdinalIgnoreCase);
        if (next < 0 && _diffMode.SelectedIndex == 1)
        {
            var other = editor == _before ? _after : _before;
            var match = backwards ? other.Text.LastIndexOf(term, StringComparison.OrdinalIgnoreCase) : other.Text.IndexOf(term, StringComparison.OrdinalIgnoreCase);
            if (match >= 0) { editor = other; text = other.Text; next = match; }
        }
        if (next < 0) next = backwards ? text.LastIndexOf(term, StringComparison.OrdinalIgnoreCase) : text.IndexOf(term, StringComparison.OrdinalIgnoreCase);
        if (next < 0) { _status.Text = "Text not found in the current diff"; return; }
        editor.Focus(); editor.Select(next, term.Length);
        var location = editor.Document.GetLocation(next);
        _ = RevealLine(editor, location.Line, column: location.Column);
        RevealMatch(editor, next, term.Length);
        _status.Text = "Match selected in diff";
    }

    private void SetBusy(bool value)
    {
        value |= _isOpeningWorkspace || _isComparingRevisions;
        _cancel.IsVisible = value;
        var progress = Required<ProgressBar>("BusyIndicator");
        progress.IsIndeterminate = value && !_motion.Reduced;
        progress.IsVisible = value;
        UpdateBlockWriteChrome();
        UpdateConflictChrome();
    }
    private void Cancel() { StopRepositoryLoader(); _opening?.Cancel(); _loading?.Cancel(); _comparingRevisions?.Cancel(); _listingReferences?.Cancel(); _listingHistory?.Cancel(); _choosingCommit?.Cancel(); _addingWorkspaceRepository?.Cancel(); _readingGraph?.Cancel(); _reviewingGraph?.Cancel(); _readingComparisonCommits?.Cancel(); _loadingCrossCommits?.Cancel(); _listingWorktrees?.Cancel(); }
    private void ShowCancelledDiff()
    {
        ShowState("Comparison cancelled.", "No complete result is available. Select a file or refresh to try again.");
        _status.Text = "Diff cancelled";
    }
    private void ShowError(Exception exception)
    {
        ShowState("This selection could not be inspected.", exception is InspectionException inspection ? inspection.Message : "Check that the selected path is accessible and try again.");
        _status.Text = "Inspection stopped";
    }
}
