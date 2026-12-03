using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Treesi.Application;
using Treesi.Domain;

namespace Treesi.Desktop;

public sealed partial class MainWindow
{
    private readonly IComparisonHistoryService? _comparisonHistory;
    private ComparisonHistoryPage? _comparisonCommitPage;
    private CancellationTokenSource? _readingComparisonCommits;
    private CommitDetail? _detailCommit;
    public Task PendingComparisonCommits { get; private set; } = Task.CompletedTask;

    private void InitializeComparisonSidebar()
    {
        Required<Button>("ComparisonBaseButton").Click += (_, _) => OpenRevisionPicker(Required<Button>("ComparisonBaseButton"));
        Required<Button>("ComparisonTargetButton").Click += (_, _) => OpenRevisionPicker(Required<Button>("ComparisonTargetButton"));
        Required<Button>("SwapComparisonButton").Click += (_, _) => PendingInspection = SwapComparisonAsync();
        Required<TabStrip>("ComparisonNavigationTabs").SelectionChanged += (_, _) => { ShowHistorySidebar(false); UpdateComparisonSidebar(); };
        Required<Button>("MoreComparisonCommitsButton").Click += (_, _) =>
        {
            if (_comparisonCommitPage?.NextOffset is { } offset) PendingComparisonCommits = LoadComparisonCommitsAsync(offset);
        };
        Required<Button>("InspectComparisonCommitButton").Click += (_, _) => PendingInspection = InspectComparisonCommitAsync();
        Required<ListBox>("ComparisonCommits").SelectionChanged += (_, _) => Required<Button>("InspectComparisonCommitButton").IsEnabled = _history is not null && Required<ListBox>("ComparisonCommits").SelectedItem is HistoryCommitItem;
        Required<ListBox>("ComparisonCommits").DoubleTapped += (_, _) => PendingInspection = InspectComparisonCommitAsync();
        Required<ListBox>("ComparisonCommits").KeyDown += (_, args) => { if (args.Key == Key.Enter) { args.Handled = true; PendingInspection = InspectComparisonCommitAsync(); } };
        UpdateComparisonSidebar();
    }

    private void UpdateComparisonSidebar()
    {
        var endpoints = _revisionComparison?.Endpoints;
        var branch = _graphPage?.Scope.Reference;
        var referenceKind = branch is null ? "References" : branch.StartsWith("refs/tags/", StringComparison.Ordinal) ? "Tag"
            : branch.StartsWith("refs/remotes/", StringComparison.Ordinal) ? "Remote branch"
            : branch.StartsWith("refs/heads/", StringComparison.Ordinal) ? "Branch"
            : branch == "HEAD" ? "HEAD" : RevisionEndpoints.IsCommitId(branch) ? "Commit"
            : _graphPage?.Scope.References.FirstOrDefault(item => item.Name == branch)?.Kind switch
            { "tag" => "Tag", "remote" => "Remote branch", "branch" => "Branch", "head" => "HEAD", _ => "Reference" };
        Required<TextBlock>("SelectedReferenceKind").Text = referenceKind;
        Required<TextBlock>("SelectedBranchName").Text = _graphPage is null ? "HEAD" : branch is null ? "All branches" : ShortRevision(branch);
        ToolTip.SetTip(Required<TextBlock>("SelectedBranchName"), branch ?? "All local branches");
        Required<Control>("SelectedBranchName").IsVisible = Required<Control>("SelectedBranchHeader").IsVisible = _graphVisible && _snapshot is not null;
        Required<Button>("CompareRevisionsButton").Classes.Set("active-mode", !_graphVisible && !RepositoryFilesVisible && _snapshot is not null);
        var basis = endpoints?.BaseName ?? (_comparison.SelectedIndex == 0 ? "Index" : "HEAD");
        var target = endpoints?.TargetName ?? (_comparison.SelectedIndex == 1 ? "Index" : "Working tree");
        Required<TextBlock>("ComparisonBaseName").Text = endpoints?.IsRootComparison == true ? "Empty tree" : ShortRevision(basis);
        Required<TextBlock>("ComparisonTargetName").Text = ShortRevision(target);
        Required<TextBlock>("ComparisonBaseId").Text = endpoints is null ? "Local snapshot" : endpoints.IsRootComparison ? "Initial commit comparison" : endpoints.EffectiveBaseCommitId[..12];
        Required<TextBlock>("ComparisonTargetId").Text = endpoints is null ? "Local snapshot" : endpoints.TargetCommitId[..12];
        ToolTip.SetTip(Required<Button>("ComparisonBaseButton"), endpoints is null ? basis : basis + "\n" + endpoints.EffectiveBaseCommitId);
        ToolTip.SetTip(Required<Button>("ComparisonTargetButton"), endpoints is null ? target : target + "\n" + endpoints.TargetCommitId);
        Required<Button>("SwapComparisonButton").IsEnabled = !_isComparingRevisions && endpoints is { IsRootComparison: false };
        ToolTip.SetTip(Required<Button>("SwapComparisonButton"), endpoints is null ? "Choose two committed revisions to reverse this comparison." : endpoints.IsRootComparison ? "An initial commit compares from the empty tree. Choose two revisions to swap." : "Swap base and target using these pinned commits");
        var commits = Required<TabStrip>("ComparisonNavigationTabs").SelectedIndex == 0;
        var historical = Required<Control>("HistorySidebar").IsVisible;
        Required<Control>("ComparisonCommitPanel").IsVisible = commits && !historical;
        Required<Control>("ChangesNavigationHeader").IsVisible = !commits && !historical;
        _files.IsVisible = _filter.IsVisible = !commits && !historical;
        if (endpoints is null) Required<TextBlock>("ComparisonCommitNotice").Text = "Working changes are not commits. Choose branches, commits or tags to list commits in a comparison.";
        UpdateRecentChrome();
    }

    private async Task SwapComparisonAsync()
    {
        if (_revisionComparison?.Endpoints is not { IsRootComparison: false } old || _isComparingRevisions) return;
        var effective = old.Mode == RevisionComparisonMode.Direct ? old.TargetCommitId : old.EffectiveBaseCommitId;
        var reversed = new RevisionEndpoints(old.Root, old.TargetName, old.TargetCommitId, old.BaseName, old.BaseCommitId, effective, old.Mode);
        await CompareRevisionsAsync(new(reversed.BaseName, reversed.TargetName, reversed.Mode), reversed);
    }

    private async Task LoadComparisonCommitsAsync(int offset = 0)
    {
        _readingComparisonCommits?.Cancel(); _readingComparisonCommits?.Dispose();
        var cancellation = _readingComparisonCommits = new CancellationTokenSource(); var token = cancellation.Token;
        var endpoints = _revisionComparison?.Endpoints;
        if (endpoints is null) return;
        if (offset == 0) { _comparisonCommitPage = null; Required<ListBox>("ComparisonCommits").ItemsSource = null; }
        Required<Button>("MoreComparisonCommitsButton").IsEnabled = false;
        Required<TextBlock>("ComparisonCommitNotice").Text = "Reading commits exclusive to target…";
        if (_comparisonHistory is null) { Required<TextBlock>("ComparisonCommitNotice").Text = "Comparison commit history is unavailable in this host."; return; }
        try
        {
            var page = await _comparisonHistory.ReadAsync(new(endpoints, offset), token);
            if (_closed || cancellation.IsCancellationRequested || _readingComparisonCommits != cancellation || _revisionComparison?.Endpoints != endpoints) return;
            var items = offset == 0 ? page.Items : (_comparisonCommitPage?.Items ?? []).Concat(page.Items).ToArray();
            _comparisonCommitPage = page with { Items = items };
            RenderComparisonCommits();
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!_closed && !cancellation.IsCancellationRequested && _readingComparisonCommits == cancellation)
                Required<TextBlock>("ComparisonCommitNotice").Text = error is InspectionException known ? known.Message : "Comparison commits could not be read. Refresh the comparison to retry.";
        }
    }

    private void RenderComparisonCommits()
    {
        Required<ListBox>("ComparisonCommits").ItemsSource = _comparisonCommitPage?.Items.Select(item => new HistoryCommitItem(item)).ToArray() ?? [];
        Required<TextBlock>("ComparisonCommitNotice").Text = _comparisonCommitPage is { } page ? $"{page.Items.Count} commits exclusive to target" + (page.NextOffset is not null ? " · more available" : "") : "No comparison commits loaded.";
        Required<Button>("MoreComparisonCommitsButton").IsEnabled = _comparisonCommitPage?.NextOffset is not null;
    }

    private async Task InspectComparisonCommitAsync()
    {
        if (_snapshot is null || _history is null || Required<ListBox>("ComparisonCommits").SelectedItem is not HistoryCommitItem selected) return;
        _choosingCommit?.Cancel(); _choosingCommit?.Dispose();
        var cancellation = _choosingCommit = new CancellationTokenSource(); var token = cancellation.Token; var root = _snapshot.Root;
        try
        {
            var detail = await _history.CommitAsync(root, selected.Commit.CommitId, token);
            if (_closed || cancellation.IsCancellationRequested || _choosingCommit != cancellation || _snapshot?.Root != root) return;
            _detailCommit = detail; _historyParent = 1; OpenCommitDetails();
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!_closed && !cancellation.IsCancellationRequested) Required<TextBlock>("ComparisonCommitNotice").Text = error is InspectionException known ? known.Message : "Commit details could not be read.";
        }
    }
}
