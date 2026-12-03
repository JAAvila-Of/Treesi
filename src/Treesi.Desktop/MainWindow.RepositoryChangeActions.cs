using Avalonia.Automation;
using Avalonia.Controls;
using Treesi.Application;
using Treesi.Domain;

namespace Treesi.Desktop;

public sealed partial class MainWindow
{
    private IReadOnlyList<StashedChanges> _stashEntries = [];

    private void InitializeRepositoryChangeActions()
    {
        Required<Button>("ChangeBlockIndexButton").Click += (_, _) => ChangeSelectedBlock();
        Required<Button>("OpenStashButton").Click += (_, _) => PendingWrite = OpenStashAsync();
        Required<SearchablePicker>("StashPicker").PropertyChanged += (_, args) =>
        {
            if (args.Property == SearchablePicker.TextProperty) UpdateRepositoryWriteChrome();
        };
    }

    private bool IsCurrentWritableBlockDiff(FileDiff diff) =>
        _revisionComparison is null && _files.SelectedFile?.Change is
        { IsUntracked: false, IndexStatus: "." or "M", WorkingTreeStatus: "." or "M" } file &&
        diff.Path == file.Path && !diff.IsBinary &&
        diff.Options == _diffOptions && diff.Options is { FullContext: false, Whitespace: WhitespaceMode.Exact, ContextLines: > 0 } &&
        _comparison.SelectedIndex switch
        {
            0 => diff.Comparison == Comparison.WorkingTree,
            1 => diff.Comparison == Comparison.Staged,
            _ => false
        };

    // The hunk a block action changes: the one that holds the current change block, or the only hunk there is.
    private int SelectedWriteBlock => _currentDiff?.Hunks.Count == 1 ? 0 : HunkOfBlock(_blockIndex);

    private int HunkOfBlock(int block)
    {
        if (block < 0 || block >= _unifiedBlocks.Count) return -1;
        var hunk = -1;
        for (var index = 0; index < _unifiedHunks.Count && _unifiedHunks[index] <= _unifiedBlocks[block]; index++) hunk = index;
        return hunk;
    }

    private int BlocksInHunk(int hunk)
    {
        if (hunk < 0 || hunk >= _unifiedHunks.Count) return 0;
        int start = _unifiedHunks[hunk], end = hunk + 1 < _unifiedHunks.Count ? _unifiedHunks[hunk + 1] : int.MaxValue;
        return _unifiedBlocks.Count(row => row >= start && row < end);
    }

    private void UpdateBlockWriteChrome()
    {
        var button = Required<Button>("ChangeBlockIndexButton");
        var diff = _currentDiff;
        var visible = _snapshot?.MergeInProgress != true && _writer?.SupportsChangeActions == true && CurrentWriteTarget() is not null &&
            diff is { Hunks.Count: > 0 } && diff.Hunks.Count == _unifiedHunks.Count && IsCurrentWritableBlockDiff(diff);
        button.IsVisible = visible;
        if (!visible) return;
        var staged = diff!.Comparison == Comparison.Staged;
        var verb = staged ? "Unstage" : "Stage";
        var hunk = SelectedWriteBlock;
        // Git keeps nearby blocks in one hunk and the action applies the whole hunk, so the label itself says how many
        // blocks move: a tooltip is not read when the button is used from the keyboard.
        var blocks = SelectedWriteBlockCount;
        button.Content = blocks > 1 ? $"{verb} {blocks} blocks" : $"{verb} block";
        AutomationProperties.SetName(button, (string)button.Content);
        button.IsEnabled = !_writeBusy && !_cancel.IsVisible && hunk >= 0;
        var nearby = blocks - 1;
        ToolTip.SetTip(button, hunk < 0 ? "Use the arrows to select a change block."
            : nearby > 0 ? $"{verb} this change block together with {nearby} nearby {(nearby == 1 ? "block" : "blocks")}"
            : staged ? "Unstage only this change block" : "Stage only this change block");
    }

    // How many change blocks the block action moves: every block of the selected hunk, at least one.
    private int SelectedWriteBlockCount => Math.Max(1, BlocksInHunk(SelectedWriteBlock));

    private void ChangeSelectedBlock()
    {
        var block = SelectedWriteBlock;
        var count = SelectedWriteBlockCount;
        if (_writer is not { } writer || CurrentWriteTarget() is not { } target || _currentDiff is not { } diff ||
            !IsCurrentWritableBlockDiff(diff) || block < 0) return;
        PendingWrite = RunRepositoryWriteAsync(target, () => writer.ChangeBlockAsync(target, diff, block),
            (count > 1 ? $"{count} change blocks " : "Change block ") + (diff.Comparison == Comparison.Staged ? "unstaged." : "staged."),
            refreshCatalog: false);
    }

    private void UpdateStashChrome(bool available, RepositoryWriteTarget? target, bool draftAvailable)
    {
        var open = Required<Button>("OpenStashButton");
        open.IsVisible = _recentVisible && _writer?.SupportsChangeActions == true;
        open.IsEnabled = available && target?.Revision is not null;
        if (!Required<Control>("StashPanel").IsVisible) return;
        Required<Button>("SaveStashButton").IsEnabled = draftAvailable && _allFiles.Any(file => !file.IsUntracked);
        var selected = SelectedStash();
        Required<Button>("ApplyStashButton").IsEnabled = draftAvailable && selected is { IncludesUntracked: false } &&
            selected.BaseRevision == target?.Revision && _allFiles.Count == 0;
        Required<TextBlock>("StashApplyHint").Text = selected switch
        {
            null => _stashEntries.Count > 0 ? "Select a stash to restore its staged and unstaged changes." : "No saved stashes.",
            { IncludesUntracked: true } => "This stash includes untracked files. Apply it in your configured Git client.",
            { } item when item.BaseRevision != target?.Revision => $"Check out the original commit {item.BaseRevision[..8]} to apply this stash.",
            _ when _allFiles.Count > 0 => "A clean worktree is required to apply a stash.",
            _ => "Applying restores the staging area and keeps the saved stash."
        };
    }

    private StashedChanges? SelectedStash()
    {
        var value = Required<SearchablePicker>("StashPicker").Text;
        return _stashEntries.FirstOrDefault(item => item.Id == value);
    }

    private async Task OpenStashAsync()
    {
        if (_writer is not { SupportsChangeActions: true } writer || _writeBusy ||
            CurrentWriteTarget() is not { Revision: not null } target) return;
        CloseRepositoryWritePanels();
        _writeDraftTarget = target;
        var version = _writeDraftVersion;
        Required<TextBox>("StashName").Text = null;
        Required<TextBlock>("StashTargetSummary").Text = WriteTargetLabel(target);
        Required<TextBlock>("StashError").Text = null;
        Required<Control>("StashPanel").IsVisible = true;
        UpdateRepositoryWriteChrome();
        Required<TextBlock>("StashApplyHint").Text = "Reading saved stashes…";
        try
        {
            var entries = await writer.ReadStashesAsync(target, _recentCancellation?.Token ?? CancellationToken.None);
            if (_closed || version != _writeDraftVersion) return;
            _stashEntries = entries;
            Required<SearchablePicker>("StashPicker").ItemsSource = entries.DistinctBy(item => item.Id)
                .Select(item => new RevisionOption(item.Id, string.IsNullOrWhiteSpace(item.Summary) ? item.Id[..8] : item.Summary, item.Id[..8])).ToArray();
        }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            if (!_closed && version == _writeDraftVersion) Required<TextBlock>("StashError").Text = WriteError(exception);
        }
        if (!_closed && version == _writeDraftVersion) UpdateRepositoryWriteChrome();
    }

    private void SaveStash()
    {
        if (_writer is not { } writer || CurrentWriteTarget() is not { } target || _writeDraftTarget != target) return;
        var message = Required<TextBox>("StashName").Text ?? "";
        PendingWrite = RunRepositoryWriteAsync(target, () => writer.SaveStashAsync(target, message),
            "Tracked changes stashed.", Required<TextBlock>("StashError"), refreshCatalog: false);
    }

    private void ApplyStash()
    {
        if (_writer is not { } writer || CurrentWriteTarget() is not { } target || _writeDraftTarget != target ||
            SelectedStash() is not { } stash) return;
        PendingWrite = RunRepositoryWriteAsync(target, () => writer.ApplyStashAsync(target, stash.Id),
            "Stash applied. The saved entry is still available.", Required<TextBlock>("StashError"), refreshCatalog: false);
    }

    private void CloseStashPanel()
    {
        Required<Control>("StashPanel").IsVisible = false;
        _stashEntries = [];
        var picker = Required<SearchablePicker>("StashPicker");
        picker.IsDropDownOpen = false;
        picker.Text = null;
        picker.ItemsSource = Array.Empty<RevisionOption>();
    }
}
