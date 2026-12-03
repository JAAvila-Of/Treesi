using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Treesi.Application;
using Treesi.Domain;

namespace Treesi.Desktop;

public sealed partial class MainWindow
{
    private RepositoryMergeService? _merge;
    private MergeDraft? _mergeDraft;
    private ConflictReview? _mergeConflict;
    private ResolutionTarget? _resolutionDraft;
    private IReadOnlyList<MergeSource> _mergeSources = [];

    private void InitializeRepositoryMerge(RepositoryMergeService? merge)
    {
        _merge = merge;
        Required<Button>("OpenMergeButton").Click += (_, _) => PendingWrite = OpenMergeAsync();
        Required<Button>("CommitMergeButton").Click += (_, _) => CompleteMerge(abort: false);
        Required<Button>("ResolveConflictButton").Click += (_, _) => OpenConflictResolution();
        Required<SearchablePicker>("MergeSourcePicker").PropertyChanged += (_, args) =>
        {
            if (args.Property == SearchablePicker.TextProperty) UpdateRepositoryWriteChrome();
        };
    }

    private void UpdateMergeChrome(RepositoryWriteTarget? target, bool available)
    {
        var open = Required<Button>("OpenMergeButton");
        open.IsVisible = _recentVisible && _merge is not null;
        open.IsEnabled = available && target is { Branch: not null, Revision: not null };
        open.Content = _recentVisible && _snapshot?.MergeInProgress == true ? "Review merge" : "Merge";
        if (_recentVisible) UpdateRecentDiffModeVisibility();
        var editing = available && target == _writeDraftTarget;
        Required<Button>("StartMergeButton").IsEnabled = editing && _allFiles.Count == 0 && SelectedMergeSource() is not null;
        Required<Button>("CommitMergeButton").IsEnabled = editing && _mergeDraft is { ConflictCount: 0 };
        Required<Button>("RequestAbortMergeButton").IsEnabled = editing && _mergeDraft is not null;
        Required<Button>("KeepCurrentButton").IsEnabled = Required<Button>("TakeIncomingButton").IsEnabled = editing && _resolutionDraft is not null;
        UpdateConflictChrome();
    }

    private void UpdateRecentDiffModeVisibility() =>
        Required<TabStrip>("RecentDiffModes").IsVisible = _recentVisible && _revisionComparison is null && _conflictModel is null &&
            !(_snapshot?.MergeInProgress == true && _files.SelectedFile?.Change.IsConflicted == true);

    /// <summary>A conflicted file as it was read, which a whole-file resolution must still match.</summary>
    private sealed record ResolutionTarget(string Path, ConflictFingerprint Fingerprint);

    /// <summary>The conflict shown for the selected file, from the merge editor or the two-pane comparison.</summary>
    private ResolutionTarget? ShownConflict()
    {
        var target = _conflictModel is { } model ? new ResolutionTarget(model.Path, model.Fingerprint)
            : _mergeConflict is { } review ? new ResolutionTarget(review.Diff.Path, review.Fingerprint) : null;
        return target is not null && _files.SelectedFile?.Path == target.Path ? target : null;
    }

    private void UpdateConflictChrome()
    {
        var resolve = Required<Button>("ResolveConflictButton");
        var available = _recentVisible && _snapshot?.MergeInProgress == true && ShownConflict() is not null;
        // The merge editor offers the same whole-file choice as Accept current and Accept incoming in its toolbar.
        resolve.IsVisible = available && _conflictModel is null;
        resolve.IsEnabled = !_writeBusy && !_cancel.IsVisible;
        if (_mergeEditor is not null) _mergeEditor.CanAccept = available && _conflictModel is not null && resolve.IsEnabled;
    }

    private MergeSource? SelectedMergeSource()
    {
        var name = Required<SearchablePicker>("MergeSourcePicker").Text;
        return _mergeSources.FirstOrDefault(source => source.Name == name);
    }

    private async Task OpenMergeAsync()
    {
        if (_merge is not { } merge || _writeBusy || CurrentWriteTarget() is not { Branch: { } branch, Revision: not null } target) return;
        CloseRepositoryWritePanels();
        _writeDraftTarget = target;
        var version = _writeDraftVersion;
        var summary = Required<TextBlock>("MergeSummary");
        var error = Required<TextBlock>("MergeError");
        summary.Text = "Checking the worktree…";
        error.Text = null;
        Required<Control>("MergePanel").IsVisible = true;
        try
        {
            var draft = await merge.ReadAsync(target, _recentCancellation?.Token ?? CancellationToken.None);
            if (_closed || version != _writeDraftVersion || CurrentWriteTarget() != target) return;
            _mergeDraft = draft;
            var name = BranchName(branch);
            if (draft is null)
            {
                summary.Text = _allFiles.Count == 0 ? $"Merge a local branch into {name}." : $"Commit or stash changes in {name} before merging.";
                _mergeSources = _recentItems.Where(item => item.Target.Branch is not null && item.Target.Branch != branch && item.Target.CommitId is not null)
                    .Select(item => new MergeSource(BranchName(item.Target.Branch!), item.Target.CommitId!)).Distinct().ToArray();
                Required<SearchablePicker>("MergeSourcePicker").ItemsSource =
                    _mergeSources.Select(source => new RevisionOption(source.Name, source.Name, source.Revision[..8])).ToArray();
                Required<Control>("MergeSetup").IsVisible = _mergeSources.Count > 0;
                if (_mergeSources.Count == 0 && _allFiles.Count == 0) summary.Text = "Create another local branch before preparing a merge.";
            }
            else
            {
                summary.Text = draft.ConflictCount > 0
                    ? $"{draft.ConflictCount} unresolved · {name} ← {draft.IncomingRevision[..8]}"
                    : $"Ready to commit · {name} ← {draft.IncomingRevision[..8]}";
                Required<Control>("MergeReviewActions").IsVisible = true;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            if (!_closed && version == _writeDraftVersion) error.Text = WriteError(exception);
        }
        if (!_closed && version == _writeDraftVersion) UpdateRepositoryWriteChrome();
    }

    private void StartMerge()
    {
        if (_merge is not { } merge || CurrentWriteTarget() is not { } target || target != _writeDraftTarget ||
            SelectedMergeSource() is not { } source) return;
        PendingWrite = RunRepositoryWriteAsync(target, () => merge.StartAsync(target, source),
            "Merge prepared. Review the files before committing.", Required<TextBlock>("MergeError"), refreshCatalog: false);
    }

    private void CompleteMerge(bool abort)
    {
        if (_merge is not { } merge || CurrentWriteTarget() is not { } target || target != _writeDraftTarget || _mergeDraft is not { } draft) return;
        PendingWrite = RunRepositoryWriteAsync(target, () => abort ? merge.AbortAsync(target, draft) : merge.CommitAsync(target, draft),
            abort ? "Merge aborted." : "Merge committed.", Required<TextBlock>("MergeError"), refreshCatalog: !abort);
    }

    private void OpenConflictResolution()
    {
        if (_writeBusy || ShownConflict() is not { } conflict || CurrentWriteTarget() is not { } target) return;
        CloseRepositoryWritePanels();
        _resolutionDraft = conflict;
        _writeDraftTarget = target;
        Required<TextBlock>("ConflictPath").Text = conflict.Path;
        Required<TextBlock>("ConflictError").Text = null;
        Required<Control>("ResolveConflictPanel").IsVisible = true;
        UpdateRepositoryWriteChrome();
    }

    private void ResolveConflict(ConflictSide side)
    {
        if (_merge is not { } merge || _resolutionDraft is not { } conflict ||
            CurrentWriteTarget() is not { } target || target != _writeDraftTarget) return;
        PendingWrite = RunRepositoryWriteAsync(target, () => merge.ResolveAsync(target, conflict.Path, conflict.Fingerprint, side),
            "Resolution staged.", Required<TextBlock>("ConflictError"), refreshCatalog: false);
    }

    private void CloseMergePanels()
    {
        _mergeDraft = null;
        _resolutionDraft = null;
        _mergeSources = [];
        Required<Control>("MergeSetup").IsVisible = Required<Control>("MergeReviewActions").IsVisible = false;
        Required<Control>("MergePanel").IsVisible = Required<Control>("ResolveConflictPanel").IsVisible = false;
        var picker = Required<SearchablePicker>("MergeSourcePicker");
        picker.IsDropDownOpen = false;
        picker.Text = null;
    }
}
