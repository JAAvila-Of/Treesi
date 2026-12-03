using Avalonia.Controls;
using Avalonia.Input;
using Treesi.Application;
using Treesi.Desktop.Merging;
using Treesi.Domain;

namespace Treesi.Desktop;

public sealed partial class MainWindow
{
    private MergeEditorView _mergeEditor = null!;
    private Control _mergeToolbar = null!;
    private double _selectorsMinWidth;
    private ConflictModel? _conflictModel;

    /// <summary>The conflicted file shown in the three-pane merge editor, if any.</summary>
    internal ConflictModel? ShownConflictModel => _conflictModel;

    private void InitializeMergeEditor()
    {
        _mergeEditor = Required<MergeEditorView>("MergeEditor");
        // The merge actions take the comparison header's row, between the files switch and the wrap switch, so the
        // code keeps every other row.
        _selectorsMinWidth = Required<Control>("ComparisonSelectors").MinWidth;
        var toolbar = _mergeToolbar = _mergeEditor.DetachToolbar();
        toolbar.IsVisible = false;
        Grid.SetColumn(toolbar, 2);
        Grid.SetColumnSpan(toolbar, 6);
        Required<Grid>("ComparisonToolbarItems").Children.Add(toolbar);
        // Accept keeps a whole side through the Resolve panel's confirmation; Apply is wired with the result's write.
        _mergeEditor.AcceptRequested += (_, side) =>
        {
            OpenConflictResolution();
            if (_resolutionDraft is not null) RequestConflictResolution(side == MergeSide.Current ? ConflictSide.Current : ConflictSide.Incoming);
        };
    }

    /// <summary>True while the merge editor shows a conflicted file.</summary>
    private bool MergeEditorShown => _conflictModel is not null && _mergeEditor.IsVisible;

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
        // Comparison options reload the file, which would drop the merge's decisions, and none of them apply to it.
        Required<Button>("DiffOptionsButton").IsEnabled = false;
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

    // The diff layout and block navigation do not apply to the merge editor, whose toolbar takes their place in the
    // same row. The comparison selectors keep their place only while one of them is shown.
    private void ShowDiffNavigation(bool visible)
    {
        _diffMode.IsVisible = _blockPosition.IsVisible = _previousBlock.IsVisible = _nextBlock.IsVisible = visible;
        Required<Control>("ComparisonSelectors").MinWidth = visible ? _selectorsMinWidth : 0;
        _mergeToolbar.IsVisible = !visible;
        Required<Control>("ApplyRecentUpdatesButton").IsVisible = visible && _recentVisible && _recentDiffPending;
    }

    /// <summary>Alt+Up/Down move between the merge's changes and conflicts; Alt+Left/Right take a side in the current one.</summary>
    private bool HandleMergeKeys(KeyEventArgs args)
    {
        if (!MergeEditorShown || (args.KeyModifiers & KeyModifiers.Alt) == 0 || (args.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0) return false;
        switch (args.Key)
        {
            case Key.Up or Key.Down:
                _mergeEditor.Navigate(args.Key == Key.Up ? -1 : 1);
                break;
            // A text box outside the editor keeps its own keys.
            case Key.Left or Key.Right when FocusManager?.GetFocusedElement() is not TextBox:
                _mergeEditor.TakeCurrentRegion(args.Key == Key.Left ? MergeSide.Current : MergeSide.Incoming);
                break;
            default:
                return false;
        }
        args.Handled = true;
        return true;
    }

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
