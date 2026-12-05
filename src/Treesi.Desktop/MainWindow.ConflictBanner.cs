using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Treesi.Domain;

namespace Treesi.Desktop;

public sealed partial class MainWindow
{
    private CancellationTokenSource? _checkingOperation;
    private bool _conflictsOnly, _reviewingConflicts, _updatingConflictNavigation;
    // The working trees whose current operation was seen with conflicts, so a stop without any (a rebase at an edit or
    // break) does not read as conflicts resolved.
    private readonly HashSet<(string Root, RepositoryOperationKind Kind)> _operationsWithConflicts = [];
    internal Task PendingOperationCheck { get; private set; } = Task.CompletedTask;

    /// <summary>The copy of the continue command to the clipboard, for headless tests to wait on.</summary>
    internal Task PendingCopy { get; private set; } = Task.CompletedTask;

    private void InitializeConflictBanner()
    {
        Required<Button>("ReviewConflictsButton").Click += (_, _) => PendingInspection = ReviewConflictsAsync();
        Required<Button>("PreviousConflictButton").Click += (_, _) => SelectAdjacentConflict(-1);
        Required<Button>("NextConflictButton").Click += (_, _) => SelectAdjacentConflict(1);
        Required<Button>("CopyContinueButton").Click += (_, _) => PendingCopy = CopyContinueCommandAsync();
        var chip = Required<ToggleButton>("ConflictFilterChip");
        chip.IsCheckedChanged += (_, _) =>
        {
            if (_updatingConflictNavigation || _conflictsOnly == (chip.IsChecked == true)) return;
            _conflictsOnly = chip.IsChecked == true;
            PendingInspection = ShowRecentFileAsync(_files.SelectedFile?.Path);
        };
        Required<Control>("HomeSurface").PropertyChanged += (_, args) =>
        {
            if (args.Property == IsVisibleProperty) UpdateConflictBanner();
        };
        // Recent changes refreshes itself on activation; every other view only needs the cheap index-only check.
        Activated += (_, _) =>
        {
            if (_snapshot is not null && !_recentVisible && !_isOpeningWorkspace) PendingOperationCheck = CheckOperationAsync();
        };
        Closed += (_, _) => { _checkingOperation?.Cancel(); _checkingOperation?.Dispose(); _checkingOperation = null; };
        UpdateConflictBanner();
    }

    /// <summary>
    /// The banner's text. It counts conflicted files, not the conflict blocks inside them. Once none is left, an operation
    /// that continues outside Treesi names the provider's command, as resolved only when <paramref name="hadConflicts"/>.
    /// </summary>
    internal static string ConflictBannerCopy(RepositoryOperationState state, bool hadConflicts = true)
    {
        // Only a merge completes from Treesi; the provider names the command that continues the others.
        if (state.ConflictCount == 0 && state.ContinueCommand is { Length: > 0 } command)
            return (hadConflicts ? "All conflicts resolved · run " : "No conflicts left · run ") + command;
        var operation = state.Kind switch
        {
            RepositoryOperationKind.Merge => "Merge in progress",
            RepositoryOperationKind.Rebase => "Rebase in progress",
            RepositoryOperationKind.CherryPick => "Cherry-pick in progress",
            RepositoryOperationKind.Revert => "Revert in progress",
            _ => null
        };
        var conflicts = state.ConflictCount switch
        {
            0 => operation is null ? "" : "no conflicts left",
            1 => "1 conflicted file",
            var count => count.ToString(CultureInfo.InvariantCulture) + " conflicted files"
        };
        return operation is null ? conflicts : operation + " · " + conflicts;
    }

    /// <summary>Shows the active tab's operation state. Hidden on the Home surface and when nothing needs attention.</summary>
    private void UpdateConflictBanner()
    {
        var banner = Required<Border>("ConflictBanner");
        var state = _snapshot?.Operation ?? RepositoryOperationState.None;
        var visible = !_closed && _snapshot is not null && state.NeedsAttention && !Required<Control>("HomeSurface").IsVisible;
        if (_snapshot is { } snapshot)
        {
            if (state.Kind == RepositoryOperationKind.None) _operationsWithConflicts.RemoveWhere(seen => seen.Root == snapshot.Root);
            else if (state.ConflictCount > 0) _operationsWithConflicts.Add((snapshot.Root, state.Kind));
        }
        if (visible)
        {
            // The provider's own record of a stop on conflicts outlives Treesi; what this session saw is only the fallback.
            var copy = ConflictBannerCopy(state, state.HadConflicts ?? _operationsWithConflicts.Contains((_snapshot!.Root, state.Kind)));
            Required<TextBlock>("ConflictBannerText").Text = copy;
            ToolTip.SetTip(Required<TextBlock>("ConflictBannerText"), copy);
            AutomationProperties.SetName(banner, copy);
            var review = Required<Button>("ReviewConflictsButton");
            var mergeReview = state.ConflictCount == 0 && state.Kind == RepositoryOperationKind.Merge;
            review.Content = mergeReview ? "Review merge" : "Review conflicts";
            ToolTip.SetTip(review, mergeReview ? "Open the merge panel to commit or abort" : "Open Recent changes at the first conflicted file");
            review.IsVisible = _recentReader is not null && (state.ConflictCount > 0 || mergeReview && _merge is not null);
            var command = state.ConflictCount == 0 && state.ContinueCommand is { Length: > 0 } continuing ? continuing : null;
            var copyCommand = Required<Button>("CopyContinueButton");
            copyCommand.IsVisible = command is not null;
            ToolTip.SetTip(copyCommand, command is null ? null : $"Copy “{command}” to run it in a terminal");
        }
        // No show or hide transition: the row appears at once, so reduced motion needs no special case.
        banner.IsVisible = visible;
        UpdateConflictNavigation();
    }

    /// <summary>Puts the banner's continue command on the clipboard, exactly as it reads there.</summary>
    private async Task CopyContinueCommandAsync()
    {
        if (_snapshot?.Operation is not { ConflictCount: 0, ContinueCommand: { Length: > 0 } command } ||
            TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        try
        {
            await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(clipboard, command);
            _status.Text = "Command copied · run it in a terminal to continue";
        }
        catch (Exception) { _status.Text = "The command could not be copied"; }
    }

    /// <summary>
    /// Re-reads the operation state of the active repository without reading working-tree status. A result for a tab or
    /// session that is no longer active is ignored.
    /// </summary>
    internal async Task CheckOperationAsync()
    {
        if (_closed || _snapshot is not { } snapshot) return;
        var tab = _activeRepositoryTab; var session = _sessionVersion;
        _checkingOperation?.Cancel(); _checkingOperation?.Dispose();
        var cancellation = _checkingOperation = new CancellationTokenSource(); var token = cancellation.Token;
        RepositoryOperationState state;
        try { state = await _inspector.ReadOperationAsync(snapshot.Root, token); }
        catch (Exception) { return; } // A failed background check keeps the last known state.
        finally { if (_checkingOperation == cancellation) { _checkingOperation = null; cancellation.Dispose(); } }
        // Recent changes reads its own snapshots, so a check that finishes after entering it is stale as well.
        if (_closed || cancellation.IsCancellationRequested || session != _sessionVersion || !ReferenceEquals(tab, _activeRepositoryTab) ||
            _recentVisible || _snapshot is not { } current || !SessionRootComparer.Equals(current.Root, snapshot.Root) || current.Operation == state) return;
        _snapshot = current with { Operation = state };
        UpdateConflictBanner();
        // The Changes list was read before the operation changed; reload it through the regular refresh.
        if (ChangesListVisible) await (PendingInspection = RefreshWorkspaceAsync());
    }

    private bool ChangesListVisible => !_isOpeningWorkspace && !_recentVisible && !_graphVisible && !RepositoryFilesVisible &&
        _revisionComparison is null && Required<Control>("WorkspaceFrame").IsVisible && !Required<Control>("HomeSurface").IsVisible;

    /// <summary>
    /// Opening for history skips the working status, so its snapshot cannot count conflicts. The index-only operation
    /// read runs alongside the open and fills in the count, so the banner never shows an operation with a stale count.
    /// </summary>
    private async Task<RepositorySnapshot> OpenForHistoryWithOperationAsync(string path, CancellationToken token)
    {
        var operation = ReadOperationOrNullAsync(path, token);
        RepositorySnapshot snapshot;
        // A failed open still waits for the operation read, so no Git process outlives the request it belongs to.
        try { snapshot = await _inspector.OpenForHistoryAsync(path, token); }
        catch { await operation; throw; }
        return await operation is { } state ? snapshot with { Operation = state } : snapshot;
    }

    private async Task<RepositoryOperationState?> ReadOperationOrNullAsync(string path, CancellationToken token)
    {
        try
        {
            var directory = File.Exists(path) ? Path.GetDirectoryName(Path.GetFullPath(path)) ?? path : path;
            return await _inspector.ReadOperationAsync(directory, token);
        }
        catch (Exception) { return null; } // The open reports its own failure; the snapshot keeps its own state.
    }

    /// <summary>
    /// Opens Recent changes at the active worktree with the conflict filter on, so the first listed file is the first
    /// conflict. A merge without conflicts left opens the merge panel instead.
    /// </summary>
    internal async Task ReviewConflictsAsync()
    {
        if (_closed || _isOpeningWorkspace || _recentReader is null || _snapshot is not { } snapshot) return;
        var order = _recentVisible ? Required<TabStrip>("RecentNavigationTabs").SelectedIndex : 0;
        if (snapshot.Operation.ConflictCount > 0) _conflictsOnly = _reviewingConflicts = true;
        try { await EnterRecentChangesAsync(order: order, preferredWorktree: snapshot.Root); }
        finally { _reviewingConflicts = false; }
        if (_closed || !_recentVisible || _snapshot is not { } current || !SessionRootComparer.Equals(current.Root, snapshot.Root)) return;
        if (current.Operation.ConflictCount == 0 && current.MergeInProgress && _merge is not null) await (PendingWrite = OpenMergeAsync());
    }

    /// <summary>
    /// While Review conflicts loads the working tree, the user's text filter stays unless it hides every conflict;
    /// the conflict filter does the narrowing.
    /// </summary>
    private void KeepConflictsVisibleForReview()
    {
        if (!_reviewingConflicts) return;
        _reviewingConflicts = false;
        var text = _filter.Text ?? "";
        if (text.Length == 0 || !_allFiles.Any(file => file.IsConflicted) ||
            _allFiles.Any(file => file.IsConflicted && file.Path.Contains(text, StringComparison.OrdinalIgnoreCase))) return;
        _updatingFiles = true;
        try { _filter.Text = ""; }
        finally { _updatingFiles = false; }
    }

    /// <summary>The conflict filter applies only while Recent changes lists a working tree that still has conflicts.</summary>
    private bool ConflictFilterActive => _conflictsOnly && _recentVisible && _revisionComparison is null && _allFiles.Any(file => file.IsConflicted);

    /// <summary>
    /// During an operation, with the conflict filter off, the A–Z list shows the conflicted files first under their own
    /// heading, then the files already resolved or merged.
    /// </summary>
    private bool GroupsConflictedFiles => _recentVisible && _revisionComparison is null && !ConflictFilterActive &&
        _snapshot?.Operation.Kind is { } kind && kind != RepositoryOperationKind.None;

    /// <summary>
    /// Applies the conflict filter to the text-filtered <paramref name="files"/> and picks the file to select. While the
    /// filter is on, a preferred file it hides gives way to the next conflict in list order.
    /// </summary>
    private (ChangedFileItem[] Files, string? Preferred) ApplyConflictView(ChangedFileItem[] files, string? preferred, bool alphabetical)
    {
        if (!ConflictFilterActive) return (files, preferred);
        var ordered = FileTreeView.Arrange(files, alphabetical);
        var index = Array.FindIndex(ordered, item => item.Path == preferred);
        if (index >= 0 && !ordered[index].Change.IsConflicted) preferred = AdjacentConflict(ordered, index, 1)?.Path;
        return (files.Where(item => item.Change.IsConflicted).ToArray(), preferred);
    }

    /// <summary>
    /// The file to select after <paramref name="resolved"/> stopped being a conflict, looked up in the list as it was
    /// <paramref name="shown"/> before the update: the next file that is still conflicted in <paramref name="next"/>
    /// (wrapping), else the resolved file while it is still listed, else the nearest file that is still listed.
    /// </summary>
    private static string? ResolvedSuccessor(IReadOnlyList<ChangedFileItem> shown, string resolved, IReadOnlyList<FileChange> next)
    {
        var index = -1;
        for (var position = 0; position < shown.Count && index < 0; position++) if (shown[position].Path == resolved) index = position;
        if (index < 0) return null;
        var conflicted = next.Where(file => file.IsConflicted).Select(file => file.Path).ToHashSet(StringComparer.Ordinal);
        for (var distance = 1; distance < shown.Count; distance++)
            if (shown[(index + distance) % shown.Count].Path is var path && conflicted.Contains(path)) return path;
        var listed = next.Select(file => file.Path).ToHashSet(StringComparer.Ordinal);
        if (listed.Contains(resolved)) return resolved;
        for (var position = index + 1; position < shown.Count; position++) if (listed.Contains(shown[position].Path)) return shown[position].Path;
        for (var position = index - 1; position >= 0; position--) if (listed.Contains(shown[position].Path)) return shown[position].Path;
        return null;
    }

    /// <summary>
    /// The conflicted file after (<paramref name="step"/> 1) or before (-1) position <paramref name="index"/> of a list in
    /// display order, wrapping at either end. The index may be -1 or the list length to start from an edge.
    /// </summary>
    private static ChangedFileItem? AdjacentConflict(IReadOnlyList<ChangedFileItem> ordered, int index, int step)
    {
        for (var distance = 1; distance <= ordered.Count; distance++)
        {
            var item = ordered[((index + step * distance) % ordered.Count + ordered.Count) % ordered.Count];
            if (item.Change.IsConflicted) return item;
        }
        return null;
    }

    /// <summary>Moves to the previous (-1) or next (1) conflicted file in list order, wrapping at either end.</summary>
    internal void SelectAdjacentConflict(int direction)
    {
        if (_closed || !_recentVisible || _revisionComparison is not null || direction == 0) return;
        var step = Math.Sign(direction);
        var start = _files.SelectedIndex;
        if (start < 0) start = step > 0 ? -1 : _files.FileItems.Count;
        if (AdjacentConflict(_files.FileItems, start, step) is { } item) PendingInspection = ShowRecentFileAsync(item.Path);
    }

    /// <summary>
    /// Lists the Recent changes files again preferring <paramref name="path"/>, and loads a diff only when the selection
    /// moved. The chip and the conflict navigation both select through here.
    /// </summary>
    private Task ShowRecentFileAsync(string? path)
    {
        if (_closed || !_recentVisible) return Task.CompletedTask;
        var before = _files.SelectedFile?.Path;
        FilterFiles(path, loadDiff: false, incremental: true);
        if (_files.SelectedFile is not { } selected || selected.Path == before) return Task.CompletedTask;
        SelectRecentFileComparison();
        return LoadDiffAsync();
    }

    private void UpdateConflictNavigation()
    {
        var count = _recentVisible && _revisionComparison is null ? _allFiles.Count(file => file.IsConflicted) : 0;
        var chip = Required<ToggleButton>("ConflictFilterChip");
        _updatingConflictNavigation = true;
        try
        {
            chip.IsVisible = count > 0;
            chip.Content = "Conflicts (" + count.ToString(CultureInfo.InvariantCulture) + ")";
            chip.IsChecked = count > 0 && _conflictsOnly;
        }
        finally { _updatingConflictNavigation = false; }
        // The narrowest sidebar leaves about 100 px beside the header actions: while the chip is shown it takes the place
        // of the "Files" heading and the total count, which moves to its tooltip and its accessible name.
        Required<TextBlock>("RecentFilesHeading").IsVisible = Required<Border>("RecentFileCountBadge").IsVisible = count == 0;
        var total = _allFiles.Count.ToString(CultureInfo.InvariantCulture) + (_allFiles.Count == 1 ? " changed file" : " changed files");
        ToolTip.SetTip(chip, "Show only conflicted files · " + total);
        AutomationProperties.SetName(chip, "Show only conflicted files, " + count.ToString(CultureInfo.InvariantCulture) +
            (count == 1 ? " conflict" : " conflicts") + " of " + total);
        var stepping = _recentVisible && _revisionComparison is null && (_snapshot?.Operation.ConflictCount ?? 0) > 1;
        Required<Button>("PreviousConflictButton").IsVisible = Required<Button>("NextConflictButton").IsVisible = stepping;
    }
}
