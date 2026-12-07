using System.Diagnostics;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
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
    // The drafts and working tree of the conflict shown, kept from when it was shown: a tab switch changes the active
    // tab's store before the editor is hidden.
    private MergeDraftStore? _conflictDrafts;
    private string? _conflictRoot;
    private readonly MergeDraftStore _windowDrafts = new();

    private const string OutsideChangeStatus = "This file changed outside Treesi. Reload it to review the latest version.";

    /// <summary>The active repository tab's merge drafts.</summary>
    private MergeDraftStore MergeDrafts => _activeRepositoryTab?.MergeDrafts ?? _windowDrafts;

    /// <summary>The active repository tab's merge drafts, for inspection.</summary>
    internal MergeDraftStore ActiveMergeDrafts => MergeDrafts;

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
        // Accept keeps a whole side and Apply writes the result, both after the inline confirmation.
        _mergeEditor.AcceptRequested += (_, side) => RequestMergeWrite(side);
        _mergeEditor.ApplyRequested += (_, _) => RequestMergeWrite(null);
        _mergeEditor.ReloadRequested += (_, _) => ReloadMergeDraft();
        _mergeEditor.SessionChanged += (_, session) => FollowShownConflict(session);
        Closed += (_, _) => CancelConflictTally();
        // A tunnel handler on the view runs before the panes' TextAreas, which would swallow these keys.
        _mergeEditor.AddHandler(KeyDownEvent, OnMergeFindKey, RoutingStrategies.Tunnel);
    }

    // F3 and Shift+F3 find in the merge and Ctrl+F or Cmd+F focuses the field; focus stays in the pane for F3. Only
    // those exact gestures are consumed, so typing, AltGr and Ctrl+Shift+F (focus mode) pass through.
    private void OnMergeFindKey(object? sender, KeyEventArgs args)
    {
        var modifiers = args.KeyModifiers;
        if (args.Key == Key.F3 && (modifiers & ~KeyModifiers.Shift) == 0)
        {
            if (_search.IsEffectivelyEnabled) FindNext((modifiers & KeyModifiers.Shift) != 0);
            args.Handled = true;
        }
        else if (args.Key == Key.F && (modifiers == KeyModifiers.Control || modifiers == KeyModifiers.Meta))
        {
            FocusFind();
            args.Handled = true;
        }
    }

    /// <summary>True while the merge editor shows a conflicted file.</summary>
    private bool MergeEditorShown => _conflictModel is not null && _mergeEditor.IsVisible;

    /// <summary>
    /// A conflicted file opens in the merge editor while a merge, rebase, cherry-pick or revert waits on it, from the
    /// working tree that can be written. Null when the file is not conflicted there or its versions are not supported
    /// text, which keeps the previous comparison and its notices.
    /// </summary>
    private async Task<ConflictModel?> ReadConflictModelAsync(FileChange change, CancellationToken token) =>
        ConflictSource(change) is var (merge, target) ? await merge.ReadConflictModelAsync(target, change.Path, token) : null;

    // The next conflicted file, read in the background while the person works on the one shown.
    private sealed record ConflictPrefetch(RepositoryWriteTarget Target, string Path, Task<ConflictModel?> Read, CancellationTokenSource Cancellation);
    private ConflictPrefetch? _conflictPrefetch;

    /// <summary>The background read of the next conflicted file and its path, for inspection; null when none is running or kept.</summary>
    internal (string Path, Task<ConflictModel?> Read)? PendingConflictPrefetch => _conflictPrefetch is { } prefetch ? (prefetch.Path, prefetch.Read) : null;

    /// <summary>The check of a conflict opened from the background read, for inspection; completed when none is running.</summary>
    internal Task PendingConflictConfirmation { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Reads a conflict for showing, taking the background read of the next conflicted file when it is that file, so
    /// stepping to it opens without waiting for Git. Any other read cancels the background one first: reads share the
    /// working tree's write gate, and the person's choice must not queue behind a guess. Returns whether the model came
    /// from the background read, which the caller confirms afterwards.
    /// </summary>
    private async Task<(ConflictModel? Model, bool Prefetched)> ReadConflictForShowingAsync(FileChange change, bool live, CancellationToken token)
    {
        // The background read only stands for this file while it is still a conflict of the same working tree, branch and
        // commit it was read from; a file resolved or an operation ended meanwhile is read the usual way.
        if (!live && _conflictPrefetch is { } prefetch && prefetch.Path == change.Path && ConflictSource(change) is var (_, target) &&
            target == prefetch.Target)
        {
            ConflictModel? model = null;
            try { model = await prefetch.Read.WaitAsync(token); }
            catch (Exception error) when (error is InspectionException or OperationCanceledException && !token.IsCancellationRequested) { }
            finally
            {
                if (ReferenceEquals(_conflictPrefetch, prefetch)) _conflictPrefetch = null;
                // Left for another file while waiting, or nothing usable: the read must not keep the write gate.
                if (model is null) Release(prefetch);
                else prefetch.Cancellation.Dispose();
            }
            if (model is not null) return (model, true);
        }
        // A live check of the file shown waits its turn instead: the background read is for the file the person goes to next.
        else if (!live) DropConflictPrefetch();
        return (await ReadConflictModelAsync(change, token), false);
    }

    /// <summary>Starts reading the conflicted file after <paramref name="shown"/> in the list, unless one is already being read.</summary>
    private void PrefetchNextConflict(string shown)
    {
        DropConflictPrefetch();
        var items = _files.FileItems;
        var index = items.ToList().FindIndex(item => item.Path == shown);
        if (index < 0 || AdjacentConflict(items, index, 1) is not { } next || next.Path == shown ||
            ConflictSource(next.Change) is not var (merge, target)) return;
        var cancellation = new CancellationTokenSource();
        var read = merge.ReadConflictModelAsync(target, next.Path, cancellation.Token);
        // A background read that fails or is cancelled only means the next file is read when it is opened.
        _ = read.ContinueWith(static done => _ = done.Exception, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
        _conflictPrefetch = new ConflictPrefetch(target, next.Path, read, cancellation);
    }

    private void DropConflictPrefetch()
    {
        if (_conflictPrefetch is not { } prefetch) return;
        _conflictPrefetch = null;
        Release(prefetch);
    }

    private static void Release(ConflictPrefetch prefetch)
    {
        prefetch.Cancellation.Cancel();
        // The read may still be running; its token source is released once it has stopped.
        _ = prefetch.Read.ContinueWith(_ => prefetch.Cancellation.Dispose(), TaskScheduler.Default);
    }

    /// <summary>
    /// After a conflict opened from the background read, checks its fingerprint against the working tree now; when the
    /// conflict moved since the read, a live reload replaces it the usual way (or keeps a draft with the outside notice).
    /// </summary>
    private async Task ConfirmPrefetchedConflictAsync(ChangedFileItem item)
    {
        try
        {
            if (_closed || _files.SelectedFile?.Path != item.Path || _conflictModel?.Path != item.Path) return;
            // A file held open by another program is checked again on its next change.
            if (await CheckShownConflictAsync(item.Change, CancellationToken.None) != ShownConflictState.Changed) return;
        }
        catch (InspectionException) { }
        if (!_closed && _files.SelectedFile?.Path == item.Path) await LoadDiffAsync(live: true);
    }

    // The next file is read ahead only once the file just opened is confirmed, so a reload of it never queues behind
    // the read of another.
    private async Task ConfirmThenPrefetchAsync(ChangedFileItem item)
    {
        await ConfirmPrefetchedConflictAsync(item);
        if (!_closed && _conflictModel?.Path == item.Path && _files.SelectedFile?.Path == item.Path) PrefetchNextConflict(item.Path);
    }

    private enum ShownConflictState { Changed, Unchanged, Unreadable }

    private const string ConflictFileInUseStatus = "Live · the file is in use by another program";

    /// <summary>
    /// On a live refresh of the conflict the merge editor shows, reads only its fingerprint, which takes a few Git
    /// processes instead of the whole model's. Unchanged and Unreadable (the file is held open by another program, so its
    /// state cannot be told this time) both keep the editor as it is; Changed reads the file again.
    /// </summary>
    private async Task<ShownConflictState> CheckShownConflictAsync(FileChange change, CancellationToken token)
    {
        if (_conflictModel is not { } shown || shown.Path != change.Path || ConflictSource(change) is not var (merge, target) ||
            target.Root != _conflictRoot) return ShownConflictState.Changed;
        var fingerprint = await merge.ReadConflictFingerprintAsync(target, change.Path, token);
        return fingerprint == shown.Fingerprint ? ShownConflictState.Unchanged
            : fingerprint == ConflictFingerprint.Unreadable ? ShownConflictState.Unreadable
            : ShownConflictState.Changed;
    }

    // The service and working tree a conflicted file is read from, while an operation waits on it outside a revision comparison.
    private (RepositoryMergeService Merge, RepositoryWriteTarget Target)? ConflictSource(FileChange change) =>
        change.IsConflicted ? OperationConflictSource() : null;

    // The service and working tree conflicts are read from while a merge, rebase, cherry-pick or revert waits on them. Other
    // conflicts, such as a stash pop's, have no merge editor.
    private (RepositoryMergeService Merge, RepositoryWriteTarget Target)? OperationConflictSource() =>
        _merge is { } merge && _revisionComparison is null && _snapshot?.Operation.Kind is
            RepositoryOperationKind.Merge or RepositoryOperationKind.Rebase or RepositoryOperationKind.CherryPick or RepositoryOperationKind.Revert &&
            CurrentWriteTarget() is { } target ? (merge, target) : null;

    // One count request stays within what the merge service takes; files past it keep the plain conflict mark.
    // Each conflicted file's count as the merge editor shows it, for the working tree at _conflictCountRoot, with the conflict
    // state the last count was read from; null while unknown.
    private readonly Dictionary<string, (int? Count, ConflictFingerprint? Fingerprint)> _conflictCounts = new(StringComparer.Ordinal);
    private string? _conflictCountRoot;
    private CancellationTokenSource? _conflictTally;

    /// <summary>The background count of the listed conflicts, for inspection; null or completed when none is running.</summary>
    internal Task? PendingConflictTally { get; private set; }

    /// <summary>Counts replaced or cancelled while still running, for inspection; completed when none runs.</summary>
    internal Task PendingCancelledTallies => Task.WhenAll(_cancelledTallies.ToArray());

    // A replaced count may ignore its cancellation and keep running; it stays referenced until it ends.
    private readonly List<Task> _cancelledTallies = [];

    // The counts belong to Recent changes' working tree, outside a revision comparison.
    private bool ListShowsConflictCounts => _recentVisible && _revisionComparison is null && SessionRootComparer.Equals(_conflictCountRoot, _snapshot?.Root);

    /// <summary>The count a new list item for <paramref name="change"/> starts from: the last one known for its path.</summary>
    private int? ConflictCountFor(FileChange change) =>
        change.IsConflicted && ListShowsConflictCounts && _conflictCounts.TryGetValue(change.Path, out var known) ? known.Count : null;

    private void ShowConflictCounts()
    {
        foreach (var item in _files.FileItems) item.ConflictCount = ConflictCountFor(item.Change);
    }

    /// <summary>
    /// After a Recent changes snapshot, counts each conflicted file's conflicts in the background as the merge editor would
    /// show them, replacing a count still running. The list keeps the last counts meanwhile; a file never counted shows the
    /// plain conflict mark until its count arrives.
    /// </summary>
    private void StartConflictTally(RepositorySnapshot snapshot)
    {
        CancelConflictTally();
        var conflicted = snapshot.Files.Where(file => file.IsConflicted).Select(file => file.Path).Distinct(StringComparer.Ordinal).ToArray();
        var source = OperationConflictSource();
        if (!SessionRootComparer.Equals(_conflictCountRoot, snapshot.Root) || source is null) _conflictCounts.Clear();
        _conflictCountRoot = snapshot.Root;
        var listed = conflicted.ToHashSet(StringComparer.Ordinal);
        foreach (var path in _conflictCounts.Keys.Where(path => !listed.Contains(path)).ToArray()) _conflictCounts.Remove(path);
        ShowConflictCounts();
        if (conflicted.Length == 0 || source is not var (merge, target) || !SessionRootComparer.Equals(target.Root, snapshot.Root)) return;
        var paths = conflicted.Take(RepositoryMergeService.MaxTallyPaths).ToArray();
        var cancellation = _conflictTally = new CancellationTokenSource(); var token = cancellation.Token;
        // The service checks the request and starts Git before its first await, which must not happen on the interface thread.
        var counting = Task.Run(() => merge.CountConflictsAsync(target, paths, token), token);
        // Nothing else awaits the count, so a fault in it reaches the window's error notice instead of vanishing.
        PendingConflictTally = MergeEditorView.Surface(ApplyConflictTallyAsync(counting, cancellation, target.Root, paths));
    }

    private void CancelConflictTally()
    {
        _conflictTally?.Cancel();
        _conflictTally = null;
        _cancelledTallies.RemoveAll(task => task.IsCompleted);
        if (PendingConflictTally is { IsCompleted: false } running)
            _cancelledTallies.Add(running.ContinueWith(static _ => { }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default));
        PendingConflictTally = null;
    }

    /// <summary>
    /// Shows the counts once they arrive, unless another count replaced this one meanwhile. A file with a draft taken on the
    /// same conflict counts the draft's pending conflicts; any other file its merge model's. A file left out of the result
    /// (not supported by the editor, or unreadable this time) keeps the count it had, and shows the plain conflict mark only
    /// while none is known. A count that Git cannot give or that
    /// was replaced leaves the badges as they were; any other failure is a fault and is thrown.
    /// </summary>
    private async Task ApplyConflictTallyAsync(Task<IReadOnlyList<ConflictTally>> counting, CancellationTokenSource cancellation, string root,
        IReadOnlyList<string> paths)
    {
        var tab = _activeRepositoryTab; var session = _sessionVersion;
        IReadOnlyList<ConflictTally>? tallies = null;
        bool current;
        try { tallies = await counting; }
        catch (Exception error) when (error is InspectionException or OperationCanceledException) { }
        finally
        {
            current = _conflictTally == cancellation;
            if (current) _conflictTally = null;
            cancellation.Dispose();
        }
        if (!current || tallies is null || _closed || session != _sessionVersion || !ReferenceEquals(tab, _activeRepositoryTab) ||
            !SessionRootComparer.Equals(_conflictCountRoot, root)) return;
        var counted = new Dictionary<string, ConflictTally>(StringComparer.Ordinal);
        foreach (var tally in tallies) counted[tally.Path] = tally;
        var drafts = MergeDrafts;
        foreach (var path in paths)
            if (counted.TryGetValue(path, out var tally))
                _conflictCounts[path] = (drafts.TryGetDraft(root, path, out var draft) && draft.Model.Fingerprint == tally.Fingerprint && draft.History.Current is { } pending
                    ? pending.UnresolvedConflicts
                    : tally.Conflicts, tally.Fingerprint);
        ShowConflictCounts();
    }

    /// <summary>
    /// The list follows the conflict shown in the merge editor as it is decided, edited, undone or redone, while the draft
    /// is on the conflict the file holds, by the same rule as the count: the last count's conflict state, or before any
    /// count, no change outside Treesi. A draft the file has moved away from keeps the file's own count.
    /// </summary>
    private void FollowShownConflict(MergeSession session)
    {
        if (_mergeEditor.Model is not { } model || _conflictRoot is not { } root || !SessionRootComparer.Equals(root, _conflictCountRoot) ||
            !ListShowsConflictCounts) return;
        var known = _conflictCounts.GetValueOrDefault(model.Path);
        if (known.Fingerprint is { } latest ? latest != model.Fingerprint : _mergeEditor.OutsideChange) return;
        _conflictCounts[model.Path] = (session.UnresolvedConflicts, known.Fingerprint);
        foreach (var item in _files.FileItems)
            if (item.Path == model.Path) item.ConflictCount = ConflictCountFor(item.Change);
    }

    /// <summary>
    /// Shows the merge editor for the file just read, or keeps it, and returns false when the file is not one for the
    /// editor, so the comparison loads instead. A draft with edits is never replaced by what was read: when its file
    /// changed outside Treesi (another conflict, or none), the draft stays with a notice and Reload, and Apply waits for
    /// the reload. A live refresh that would replace the editor waits while text is selected in the result or the
    /// window is minimised.
    /// </summary>
    private bool ShowConflictRead(string path, ConflictModel? model, bool live, bool replaceSelected, long started)
    {
        var root = CurrentWriteTarget()?.Root;
        var draft = root is not null && MergeDrafts.TryGetDraft(root, path, out var saved) && saved.HasEdits ? saved : null;
        var outside = draft is not null && draft.Model.Fingerprint != model?.Fingerprint;
        if (root is null || model is null && !outside) return false;
        if (live && _conflictModel is { } shown && shown.Path == path && (outside ? ReferenceEquals(shown, draft!.Model) : shown.Fingerprint == model!.Fingerprint))
        {
            // The same draft or the same conflict: only the notice follows the latest read.
            _mergeEditor.OutsideChange = outside;
            _status.Text = outside ? OutsideChangeStatus : "Live · no new differences";
            return true;
        }
        if (live && ((!replaceSelected && HasRecentTextSelection()) || WindowState == WindowState.Minimized))
        { _recentDiffPending = true; UpdateRecentChrome(); return true; }
        ShowMergeEditor(outside ? draft!.Model : model!, root, outside ? draft : null);
        if (outside)
        {
            _mergeEditor.OutsideChange = true;
            _status.Text = OutsideChangeStatus;
            return true;
        }
        var conflicts = _mergeEditor.Session.UnresolvedConflicts;
        _status.Text = $"{conflicts} {(conflicts == 1 ? "conflict" : "conflicts")} · {Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0} ms";
        return true;
    }

    /// <summary>
    /// Replaces the comparison with the merge editor for <paramref name="model"/>: its draft when one was taken on the
    /// same conflict (or <paramref name="draft"/> itself), otherwise a new draft starting from what Git left.
    /// </summary>
    private void ShowMergeEditor(ConflictModel model, string root, MergeDraftEntry? draft = null)
    {
        ClearDiffWorkspace();
        _decoration.Clear();
        _diff.IsVisible = false; _emptyState.IsVisible = false; _diffLabel.IsVisible = false;
        _search.IsEnabled = _findNext.IsEnabled = true;
        _search.PlaceholderText = "Find in merge…";
        AutomationProperties.SetName(_search, "Find text in the merge editor");
        _added.Text = "+0"; _removed.Text = "−0";
        _motion.Stop();
        var drafts = MergeDrafts;
        if (draft is null && (!drafts.TryGetDraft(root, model.Path, out draft) || draft.Model.Fingerprint != model.Fingerprint))
        {
            var history = new MergeHistory();
            history.Reset(MergeSession.Start(model.Model));
            draft = drafts.Save(root, model, history);
        }
        _conflictModel = draft.Model; _conflictDrafts = drafts; _conflictRoot = root;
        _mergeEditor.Show(draft.Model, draft.History);
        if (draft.Place is { } place) _mergeEditor.RestorePlace(place);
        _mergeEditor.IsVisible = true;
        ShowDiffNavigation(false);
        // Comparison options reload the file, which would drop the merge's decisions, and none of them apply to it.
        Required<Button>("DiffOptionsButton").IsEnabled = false;
        _comparisonLabel.Text = MergeDescription(draft.Model);
        UpdateConflictChrome();
        UpdateRecentDiffModeVisibility();
        UpdateAccessibleComparison();
    }

    private void HideMergeEditor()
    {
        if (_mergeEditor is null || _conflictModel is null && !_mergeEditor.IsVisible) return;
        // A draft with edits keeps where the result was left; one without edits has nothing to come back to.
        if (_conflictModel is { } shown && _conflictDrafts is { } drafts && _conflictRoot is { } root &&
            drafts.TryGetDraft(root, shown.Path, out var draft) && ReferenceEquals(draft.History, _mergeEditor.History))
        {
            if (draft.HasEdits) draft.Place = _mergeEditor.Place;
            else drafts.Remove(root, shown.Path);
        }
        _conflictModel = null; _conflictDrafts = null; _conflictRoot = null;
        _mergeEditor.IsVisible = false;
        _mergeEditor.Clear();
        _search.PlaceholderText = "Find in diff…";
        AutomationProperties.SetName(_search, "Find text in diff");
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

    /// <summary>Drops the shown draft, whose file changed outside Treesi, and reads the file again.</summary>
    private void ReloadMergeDraft()
    {
        if (_conflictModel is not { } model || _conflictDrafts is not { } drafts || _conflictRoot is not { } root) return;
        drafts.Remove(root, model.Path);
        PendingInspection = LoadDiffAsync();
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
