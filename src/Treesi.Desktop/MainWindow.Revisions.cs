using Avalonia.Automation;
using Avalonia.Controls;
using Treesi.Application;
using Treesi.Domain;

namespace Treesi.Desktop;

public sealed partial class MainWindow
{
    private readonly IRevisionService? _revisions;
    private RevisionComparison? _revisionComparison;
    private CancellationTokenSource? _comparingRevisions, _listingReferences;
    private string? _workingSelectedPath;
    private bool _isComparingRevisions;
    private Control? _revisionPickerAnchor;

    private void InitializeRevisions()
    {
        Required<Button>("CompareRevisionsButton").Click += (_, _) => OpenRevisionPicker(Required<Button>("CompareRevisionsButton"));
        Required<Button>("RevisionEndpointsButton").Click += (_, _) => { if (_historyCommit is null) OpenRevisionPicker(Required<Button>("RevisionEndpointsButton")); else OpenCommitDetails(); };
        Required<Button>("BackToRevisionDraftButton").Click += (_, _) => ShowReferencePicker(false);
        Required<Button>("BrowseRevisionReferencesButton").Click += (_, _) => PendingInspection = LoadReferencesAsync();
        Required<Button>("ApplyRevisionButton").Click += (_, _) => PendingInspection = ApplyRevisionDraftAsync();
        Required<Button>("ReturnToWorkingButton").Click += (_, _) => { if (_snapshot is not null) PendingInspection = OpenWorkingRepositoryAsync(_snapshot.Root); };
        Required<Button>("SwapRevisionsButton").Click += (_, _) =>
        {
            var from = Required<SearchablePicker>("BaseRevisionInput"); var to = Required<SearchablePicker>("TargetRevisionInput");
            (from.Text, to.Text) = (to.Text, from.Text);
        };
        Required<Button>("UseReferenceAsBaseButton").Click += (_, _) => UseReference("BaseRevisionInput");
        Required<Button>("UseReferenceAsTargetButton").Click += (_, _) => UseReference("TargetRevisionInput");
        Required<ListBox>("RevisionReferencesList").SelectionChanged += (_, _) => UpdateReferenceActions();
        InitializeCompareChoices();
    }

    private void OpenRevisionPicker(Control? anchor = null)
    {
        if (_snapshot is null || _revisions is null) return;
        _revisionPickerAnchor = anchor ?? Required<Button>("CompareRevisionsButton");
        Required<Control>("CommitDetailsPanel").IsVisible = false;
        CloseComparisonOptions(false);
        var current = _revisionComparison?.Endpoints;
        Required<SearchablePicker>("BaseRevisionInput").Text = current?.BaseName ?? "HEAD~1";
        Required<SearchablePicker>("TargetRevisionInput").Text = current?.TargetName ?? "HEAD";
        Required<SearchablePicker>("RevisionModeSelector").SelectedIndex = (int)(current?.Mode ?? RevisionComparisonMode.Direct);
        Required<Control>("RevisionError").IsVisible = false;
        Required<Control>("ReturnToWorkingButton").IsVisible = current is not null;
        ShowReferencePicker(false);
        Required<Control>("RevisionPanel").IsVisible = true;
        Required<Border>("RevisionPanel").Focus();
        ApplyComparisonChoiceFilter();
        PendingInspection = LoadComparisonChoicesAsync();
    }

    private void CloseRevisionPicker(bool cancel = true, bool focus = true)
    {
        if (cancel) _comparingRevisions?.Cancel();
        _listingReferences?.Cancel(); _loadingCrossCommits?.Cancel();
        foreach (var name in new[] { "BaseRevisionInput", "TargetRevisionInput", "RevisionModeSelector", "ComparisonTypeSelector", "ComparisonBaseBranch", "ComparisonTargetBranch", "WorkingComparisonSelector" }) Required<SearchablePicker>(name).IsDropDownOpen = false;
        Required<Control>("RevisionPanel").IsVisible = false;
        if (focus)
        {
            (_revisionPickerAnchor ?? Required<Button>("CompareRevisionsButton")).Focus();
        }
    }

    private void ShowReferencePicker(bool show)
    {
        Required<Grid>("RevisionPanelLayout").Height = show ? 360 : CompareType == 3 ? 360 : CompareType == 5 ? 210 : 270;
        Required<Control>("RevisionDraft").IsVisible = !show;
        Required<Control>("RevisionDraftActions").IsVisible = !show;
        Required<Control>("RevisionReferencePicker").IsVisible = show;
        Required<Control>("RevisionReferenceActions").IsVisible = show;
        if (!show) _listingReferences?.Cancel();
        if (Required<Control>("RevisionPanel").IsVisible)
        {
            if (show) Required<Button>("BackToRevisionDraftButton").Focus();
            else Required<SearchablePicker>("BaseRevisionInput").Focus();
        }
    }

    private void UseReference(string input)
    {
        if (Required<ListBox>("RevisionReferencesList").SelectedItem is not RevisionReference selected) return;
        Required<SearchablePicker>(input).Text = selected.Name;
        ShowReferencePicker(false); Required<SearchablePicker>(input).Focus();
    }

    private void UpdateReferenceActions()
    {
        var selected = Required<ListBox>("RevisionReferencesList").SelectedItem is RevisionReference;
        Required<Button>("UseReferenceAsBaseButton").IsEnabled = selected;
        Required<Button>("UseReferenceAsTargetButton").IsEnabled = selected;
    }

    private async Task LoadReferencesAsync()
    {
        if (_snapshot is null || _revisions is null) return;
        _listingReferences?.Cancel(); _listingReferences?.Dispose();
        var cancellation = _listingReferences = new CancellationTokenSource(); var token = cancellation.Token;
        var root = _snapshot.Root;
        var list = Required<ListBox>("RevisionReferencesList"); list.ItemsSource = null;
        ShowReferencePicker(true); UpdateReferenceActions();
        Required<TextBlock>("RevisionReferenceNotice").Text = "Reading local references…";
        try
        {
            var references = await _revisions.ReferencesAsync(root, token);
            if (_closed || cancellation.IsCancellationRequested || _listingReferences != cancellation || _snapshot?.Root != root) return;
            list.ItemsSource = references.Items; list.SelectedIndex = references.Items.Count > 0 ? 0 : -1;
            FocusReferencesAfterLayout();
            Required<TextBlock>("RevisionReferenceNotice").Text = references.HasMore ? "First 200 entries shown. Type a full ref or commit ID if omitted." :
                references.Items.Count == 0 ? "No references are available locally. Return and enter an available commit ID." : "Choose a local reference. Its commit is resolved when you compare.";
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!cancellation.IsCancellationRequested && !_closed) Required<TextBlock>("RevisionReferenceNotice").Text = error is InspectionException known ? known.Message : "Local references could not be read.";
        }
    }

    private async Task ApplyRevisionDraftAsync()
    {
        if (CompareType < 0) { ShowRevisionError("Choose a comparison type from the searchable list."); return; }
        var selection = new RevisionSelection(Required<SearchablePicker>("BaseRevisionInput").Text ?? "", Required<SearchablePicker>("TargetRevisionInput").Text ?? "",
            (RevisionComparisonMode)Required<SearchablePicker>("RevisionModeSelector").SelectedIndex);
        try { selection.Validate(); }
        catch (InspectionException error) { ShowRevisionError(error.Message); return; }
        await CompareRevisionsAsync(selection);
    }

    private async Task CompareRevisionsAsync(RevisionSelection selection, RevisionEndpoints? pinned = null, CommitDetail? commit = null, int parent = 1, string? preferredPath = null)
    {
        if (!_readingRecentCommit) ExitRecentChanges();
        if (_snapshot is null || _revisions is null) return;
        Cancel(); SaveCurrentWorkspace();
        _comparingRevisions?.Dispose();
        var cancellation = _comparingRevisions = new CancellationTokenSource(); var token = cancellation.Token;
        var root = _snapshot.Root;
        var preferred = preferredPath ?? _files.SelectedFile?.Path;
        var working = _revisionComparison is null ? preferred : _workingSelectedPath;
        _isComparingRevisions = true; SetRevisionInputAvailability(false);
        Required<Control>("RevisionError").IsVisible = false;
        SetBusy(true); _status.Text = "Resolving local commits…";
        try
        {
            var endpoints = pinned ?? await _revisions.ResolveAsync(root, selection, token);
            token.ThrowIfCancellationRequested();
            var comparison = await _revisions.CompareAsync(endpoints, token);
            if (_closed || cancellation.IsCancellationRequested || _comparingRevisions != cancellation || _snapshot?.Root != root) return;
            _revisionComparison = comparison; _workingSelectedPath = working;
            _detailCommit = null;
            _historyCommit = commit; _historyParent = parent;
            if (commit is null) ShowHistorySidebar(false);
            _allFiles = comparison.Files.Select(file => new FileChange(file.Path, null, ".", file.Status)).ToArray();
            _updatingFiles = true; _filter.Text = ""; _updatingFiles = false;
            _fileCount.Text = comparison.Files.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
            UpdateRevisionChrome(); ShowComparison(); CloseRevisionPicker(false, false);
            _isComparingRevisions = false;
            FilterFiles(preferred);
            var diff = PendingInspection;
            PendingComparisonCommits = LoadComparisonCommitsAsync();
            await Task.WhenAll(diff, PendingComparisonCommits);
        }
        catch (OperationCanceledException) { if (_comparingRevisions == cancellation && !_closed) _status.Text = "Revision comparison cancelled; no new comparison was loaded."; }
        catch (Exception error)
        {
            if (!_closed && !cancellation.IsCancellationRequested && _comparingRevisions == cancellation)
            {
                if (!Required<Control>("RevisionPanel").IsVisible) OpenRevisionPicker();
                ShowRevisionError(error is InspectionException known ? known.Message : "The local comparison could not be loaded.");
            }
        }
        finally
        {
            if (_comparingRevisions == cancellation)
            {
                _isComparingRevisions = false;
                if (!_isOpeningWorkspace) SetRevisionInputAvailability(true);
                SetBusy(false);
            }
        }
    }

    private void ShowRevisionError(string message)
    {
        var error = Required<TextBlock>("RevisionError"); error.Text = message; error.IsVisible = true;
        Required<Grid>("RevisionPanelLayout").Height = 460;
        _status.Text = "Revision comparison stopped; the previous comparison remains available.";
    }

    private void SetRevisionInputAvailability(bool enabled)
    {
        _files.IsEnabled = enabled;
        _filter.IsEnabled = _comparison.IsEnabled = enabled && _snapshot is not null;
        Required<Button>("DiffOptionsButton").IsEnabled = enabled && _snapshot is not null && _conflictModel is null;
        Required<Button>("CompareRevisionsButton").IsEnabled = enabled && _snapshot is not null && _revisions is not null;
        Required<Button>("HistoryButton").IsEnabled = enabled && _snapshot is not null && _history is not null && _revisions is not null;
    }

    private void ClearRevisionComparison()
    {
        _revisionComparison = null; _workingSelectedPath = null;
        _detailCommit = null;
        _readingComparisonCommits?.Cancel(); _comparisonCommitPage = null; RenderComparisonCommits();
        ResetHistory();
        UpdateRevisionChrome();
    }

    private void UpdateRevisionChrome()
    {
        var endpoints = _revisionComparison?.Endpoints;
        _comparison.IsVisible = endpoints is null;
        var button = Required<Button>("RevisionEndpointsButton"); button.IsVisible = endpoints is not null;
        Required<TextBlock>("ChangesHeading").Text = endpoints is null ? "Changed files" : "Between commits";
        Required<TextBlock>("WorkspaceScopeHint").Text = endpoints is null ? "Local changes · read only" : "Pinned local commits";
        UpdateComparisonSidebar();
        if (endpoints is null) return;
        var kind = endpoints.IsRootComparison ? "Empty tree" : _historyCommit is not null ? $"Parent {_historyParent}" : endpoints.Mode == RevisionComparisonMode.MergeBase ? "Merge base" : "Direct";
        button.Content = endpoints.IsRootComparison ? $"Empty tree → {endpoints.TargetCommitId[..6]}" : $"{kind} {endpoints.EffectiveBaseCommitId[..6]} → {endpoints.TargetCommitId[..6]}";
        var refresh = _historyCommit is null ? "Refresh resolves names again." : "Refresh retains these pinned commits. Use History Go to resolve a reference again.";
        var description = endpoints.IsRootComparison ? $"Empty tree to initial commit {endpoints.TargetCommitId}. {refresh}" :
            $"{kind}: {endpoints.BaseName} ({endpoints.BaseCommitId}) to {endpoints.TargetName} ({endpoints.TargetCommitId}). Effective base: {endpoints.EffectiveBaseCommitId}. {refresh}";
        ToolTip.SetTip(button, description); AutomationProperties.SetName(button, description);
    }

    private Task RefreshWorkspaceAsync()
    {
        if (_recentVisible) return RefreshRecentSelectionAsync(force: true);
        if (_revisionComparison is { Endpoints: var endpoints })
            return CompareRevisionsAsync(new(endpoints.BaseName, endpoints.TargetName, endpoints.Mode), _historyCommit is null ? null : endpoints, _historyCommit, _historyParent);
        return _snapshot is null ? Task.CompletedTask : OpenWorkingRepositoryAsync(_snapshot.Root);
    }
}
