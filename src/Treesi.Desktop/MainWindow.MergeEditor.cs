using Treesi.Application;
using Treesi.Desktop.Merging;
using Treesi.Domain;

namespace Treesi.Desktop;

public sealed partial class MainWindow
{
    private MergeEditorView _mergeEditor = null!;
    private ConflictModel? _conflictModel;

    /// <summary>The conflicted file shown in the three-pane merge editor, if any.</summary>
    internal ConflictModel? ShownConflictModel => _conflictModel;

    private void InitializeMergeEditor() => _mergeEditor = Required<MergeEditorView>("MergeEditor");

    /// <summary>
    /// A conflicted file opens in the merge editor while a merge, rebase, cherry-pick or revert waits on it, from the
    /// working tree that can be written. Null when the file is not conflicted there or its versions are not supported
    /// text, which keeps the previous comparison and its notices.
    /// </summary>
    private async Task<ConflictModel?> ReadConflictModelAsync(FileChange change, CancellationToken token)
    {
        if (_merge is not { } merge || !change.IsConflicted || _revisionComparison is not null || _snapshot?.Operation.Kind is not
            (RepositoryOperationKind.Merge or RepositoryOperationKind.Rebase or RepositoryOperationKind.CherryPick or RepositoryOperationKind.Revert) ||
            CurrentWriteTarget() is not { } target) return null;
        return await merge.ReadConflictModelAsync(target, change.Path, token);
    }

    /// <summary>Replaces the comparison with the merge editor for <paramref name="model"/>, starting from what Git left.</summary>
    private void ShowMergeEditor(ConflictModel model)
    {
        ClearDiffWorkspace();
        _decoration.Clear();
        _diff.IsVisible = false; _emptyState.IsVisible = false; _diffLabel.IsVisible = false;
        _search.IsEnabled = _findNext.IsEnabled = false;
        _added.Text = "+0"; _removed.Text = "−0";
        _motion.Stop();
        _conflictModel = model;
        _mergeEditor.Show(model, MergeSession.Start(model.Model));
        _mergeEditor.IsVisible = true;
        ShowDiffNavigation(false);
        _comparisonLabel.Text = MergeDescription(model);
        UpdateConflictChrome();
        UpdateRecentDiffModeVisibility();
        UpdateAccessibleComparison();
    }

    private void HideMergeEditor()
    {
        if (_mergeEditor is null || _conflictModel is null && !_mergeEditor.IsVisible) return;
        _conflictModel = null;
        _mergeEditor.IsVisible = false;
        _mergeEditor.Clear();
        ShowDiffNavigation(true);
        UpdateRecentDiffModeVisibility();
    }

    // The diff layout and block navigation do not apply to the merge editor, which brings its own.
    private void ShowDiffNavigation(bool visible) =>
        _diffMode.IsVisible = _blockPosition.IsVisible = _previousBlock.IsVisible = _nextBlock.IsVisible = visible;

    /// <summary>The comparison line under the file name, such as "Merge · main ← topic".</summary>
    internal static string MergeDescription(ConflictModel model)
    {
        var operation = model.Operation switch
        {
            RepositoryOperationKind.Rebase => "Rebase",
            RepositoryOperationKind.CherryPick => "Cherry-pick",
            RepositoryOperationKind.Revert => "Revert",
            _ => "Merge"
        };
        return $"{operation} · {Side(model.Current)} ← {Side(model.Incoming)}";

        static string Side(MergeSideInfo side) => MergeEditorView.SideName(side) is var (name, commit) && name.Length > 0 ? name : commit ?? "";
    }
}
