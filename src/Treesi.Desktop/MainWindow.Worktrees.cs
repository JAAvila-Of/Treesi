using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Treesi.Application;
using Treesi.Desktop.Workspaces;
using Treesi.Domain;

namespace Treesi.Desktop;

public sealed partial class MainWindow
{
    private readonly IWorktreeService? _worktrees;
    private readonly WorktreeWriteService? _worktreeWriter;
    private CancellationTokenSource? _listingWorktrees;
    private Control? _worktreesAnchor;
    private RepositoryWorktrees? _worktreeList;
    private bool _worktreeBusy;
    // The folder last filled in for the person; once the field holds anything else, it is theirs and stays.
    private string? _suggestedWorktreeFolder;
    private WorktreeChoice? _pendingWorktreeRemoval;

    /// <summary>The latest worktree list read or write, for inspection; completed when none is running.</summary>
    internal Task PendingWorktrees { get; private set; } = Task.CompletedTask;

    private void InitializeWorktrees()
    {
        Required<Button>("WorktreesButton").Click += (_, _) => OpenWorktrees(Required<Button>("WorktreesButton"));
        Required<Button>("DiscoverWorktreesButton").Click += (_, _) => OpenWorktrees(Required<Button>("DiscoverWorktreesButton"));
        Required<Button>("RefreshWorktreesButton").Click += (_, _) => PendingInspection = LoadWorktreesAsync();
        Required<Button>("OpenWorktreeButton").Click += (_, _) => PendingInspection = OpenSelectedWorktreeAsync();
        var list = Required<ListBox>("RelatedWorktrees");
        list.SelectionChanged += (_, _) => { CancelWorktreeRemoval(); UpdateWorktreeSelection(); };
        list.KeyDown += (_, args) => { if (args.Key == Key.Enter) { args.Handled = true; PendingInspection = OpenSelectedWorktreeAsync(); } };
        list.ContainerPrepared += (_, args) =>
        {
            if (list.ItemsView[args.Index] is WorktreeChoice choice) AutomationProperties.SetName(args.Container, choice.AccessibleName);
        };
        list.DoubleTapped += (_, _) => PendingInspection = OpenSelectedWorktreeAsync();

        Required<Button>("NewWorktreeButton").Click += (_, _) => ShowNewWorktreeForm();
        Required<Button>("CancelNewWorktreeButton").Click += (_, _) => HideNewWorktreeForm(focusList: true);
        Required<Button>("CreateWorktreeButton").Click += (_, _) => PendingWorktrees = CreateWorktreeAsync();
        Required<TabStrip>("NewWorktreeMode").SelectionChanged += (_, _) => UpdateNewWorktree(suggest: true);
        Required<TextBox>("NewWorktreeBranchName").TextChanged += (_, _) => UpdateNewWorktree(suggest: true);
        Required<SearchablePicker>("NewWorktreeExistingBranch").PropertyChanged += (_, args) =>
        {
            if (args.Property == SearchablePicker.TextProperty) UpdateNewWorktree(suggest: true);
        };
        Required<TextBox>("NewWorktreeFolder").TextChanged += (_, _) => UpdateNewWorktree(suggest: false);

        Required<Button>("RemoveWorktreeButton").Click += (_, _) => RequestWorktreeRemoval();
        Required<Button>("KeepWorktreeButton").Click += (_, _) => { CancelWorktreeRemoval(); Required<Button>("RemoveWorktreeButton").Focus(); };
        Required<Button>("ConfirmRemoveWorktreeButton").Click += (_, _) =>
        {
            if (_pendingWorktreeRemoval is not { } choice || SelectedWorktree() != choice) { CancelWorktreeRemoval(); return; }
            CancelWorktreeRemoval();
            PendingWorktrees = RunWorktreeWriteAsync((writer, root) => writer.RemoveAsync(root, choice.Worktree.Root), $"Removed {choice.Name}. Its branch stays.",
                choice.Worktree.Root);
        };
        Required<Button>("LockWorktreeButton").Click += (_, _) =>
        {
            if (SelectedWorktree() is not { CanLock: true } choice) return;
            var locking = !choice.Worktree.IsLocked;
            PendingWorktrees = RunWorktreeWriteAsync((writer, root) => writer.SetLockAsync(root, choice.Worktree.Root, locking),
                locking ? $"Locked {choice.Name}." : $"Unlocked {choice.Name}.");
        };
        Required<Button>("PruneWorktreesButton").Click += (_, _) =>
            PendingWorktrees = RunWorktreeWriteAsync((writer, root) => writer.PruneAsync(root), "Cleaned up the records of missing worktrees.");
    }

    private void OpenWorktrees(Control anchor)
    {
        if (_closed || _snapshot is null || _worktrees is null) return;
        CloseWorkspacePicker(false);
        _worktreesAnchor = anchor;
        HideNewWorktreeForm(focusList: false);
        CancelWorktreeRemoval();
        Required<Control>("WorktreesPanel").IsVisible = true;
        Required<Button>("RefreshWorktreesButton").Focus();
        PendingInspection = LoadWorktreesAsync();
    }

    private void CloseWorktrees(bool focus = true)
    {
        _listingWorktrees?.Cancel(); _listingWorktrees?.Dispose(); _listingWorktrees = null;
        CancelWorktreeRemoval();
        Required<Control>("WorktreesPanel").IsVisible = false;
        // Opened from the workspace chooser, whose panel is closed by now, focus returns to the chooser's button.
        if (focus) (_worktreesAnchor is { IsEffectivelyVisible: true } anchor ? anchor : Required<Button>("WorkspacePickerButton")).Focus();
    }

    private async Task LoadWorktreesAsync(string? select = null)
    {
        if (_closed || _snapshot is null || _worktrees is null || !Required<Control>("WorktreesPanel").IsVisible) return;
        _listingWorktrees?.Cancel(); _listingWorktrees?.Dispose();
        var cancellation = _listingWorktrees = new CancellationTokenSource(); var token = cancellation.Token; var root = _snapshot.Root;
        var list = Required<ListBox>("RelatedWorktrees");
        var previous = select ?? SelectedWorktree()?.Worktree.Root;
        list.ItemsSource = null; _worktreeList = null; UpdateWorktreeSelection();
        Required<TextBlock>("WorktreeNotice").Text = "Reading registered worktrees…";
        try
        {
            var result = await _worktrees.ListAsync(root, token);
            if (_closed || cancellation.IsCancellationRequested || _listingWorktrees != cancellation || _snapshot?.Root != root || !Required<Control>("WorktreesPanel").IsVisible) return;
            _worktreeList = result;
            var choices = result.Items.Select((item, index) => new WorktreeChoice(item, SessionRootComparer.Equals(SessionRoot(item.Root), SessionRoot(root)),
                FindRepositoryTab(item.Root) is not null, IsMain: index == 0 && !item.IsBare)).ToArray();
            list.ItemsSource = choices;
            list.SelectedItem = choices.FirstOrDefault(item => previous is not null && SessionRootComparer.Equals(SessionRoot(item.Worktree.Root), SessionRoot(previous)))
                ?? choices.FirstOrDefault(item => item.IsCurrent) ?? choices.FirstOrDefault();
            var missing = choices.Count(item => item.Worktree.IsPrunable);
            Required<Button>("PruneWorktreesButton").IsVisible = missing > 0;
            Required<TextBlock>("WorktreeNotice").Text = (choices.Length == 1 ? "Only this folder so far · New worktree adds another." : $"{choices.Length} folders")
                + (missing > 0 ? $" · {missing} with a missing folder" : "");
            UpdateWorktreeSelection();
            ListRegion(list, Required<Button>("RefreshWorktreesButton")).Focus();
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!_closed && !cancellation.IsCancellationRequested && _listingWorktrees == cancellation)
                Required<TextBlock>("WorktreeNotice").Text = error is InspectionException known ? known.Message : "Registered worktrees could not be read. Refresh to retry.";
        }
    }

    private WorktreeChoice? SelectedWorktree() =>
        Required<Control>("NewWorktreeForm").IsVisible ? null : Required<ListBox>("RelatedWorktrees").SelectedItem as WorktreeChoice;

    private void UpdateWorktreeSelection()
    {
        var choice = SelectedWorktree();
        var writable = _worktreeWriter is not null && !_worktreeBusy && _worktreeList is not null;
        Required<Button>("OpenWorktreeButton").IsEnabled = choice?.CanOpen == true && !_worktreeBusy;
        Required<Button>("NewWorktreeButton").IsEnabled = writable;
        Required<Button>("PruneWorktreesButton").IsEnabled = writable;
        var remove = Required<Button>("RemoveWorktreeButton");
        remove.IsVisible = _worktreeWriter is not null;
        remove.IsEnabled = writable && choice?.CanRemove == true;
        ToolTip.SetTip(remove, choice?.RemoveBlocker ?? "Delete this worktree's folder. Its branch and commits stay.");
        var lockButton = Required<Button>("LockWorktreeButton");
        lockButton.IsVisible = _worktreeWriter is not null;
        lockButton.IsEnabled = writable && choice?.CanLock == true;
        lockButton.Content = choice?.Worktree.IsLocked == true ? "Unlock" : "Lock";
        Required<TextBlock>("WorktreeDetails").Text = choice?.Details ?? "";
    }

    private async Task OpenSelectedWorktreeAsync()
    {
        if (SelectedWorktree() is not { CanOpen: true } choice || _worktreeBusy) return;
        CloseWorktrees(false);
        if (FindRepositoryTab(choice.Worktree.Root) is { } tab) { SelectRepositoryTab(tab); ActivateRepositoryTab(tab); return; }
        await OpenRepositoryAsync(choice.Worktree.Root);
    }

    private void RequestWorktreeRemoval()
    {
        if (SelectedWorktree() is not { CanRemove: true } choice || _worktreeBusy) return;
        _pendingWorktreeRemoval = choice;
        // Only a folder Treesi has been watching can say what happened in it lately; Git refuses a folder with changes anyway.
        var now = Clock();
        var summary = _activityLog.Summarize(choice.Worktree.Root, now, null);
        var activity = summary.ObservedFor > TimeSpan.Zero || summary.FileCount > 0 || summary.MetadataChanged ? WorkingTreeCopy.Activity(summary, now, false) : null;
        Required<TextBlock>("RemoveWorktreeEffect").Text =
            $"Delete the folder {choice.Location}? Branch {choice.Branch} and its commits stay. Git keeps the folder if it has changes or untracked files.";
        var activityText = Required<TextBlock>("RemoveWorktreeActivity");
        activityText.Text = activity;
        activityText.IsVisible = activity is not null;
        Required<Control>("RemoveWorktreeConfirmation").IsVisible = true;
        Required<Button>("KeepWorktreeButton").Focus();
    }

    private void CancelWorktreeRemoval()
    {
        _pendingWorktreeRemoval = null;
        Required<Control>("RemoveWorktreeConfirmation").IsVisible = false;
    }

    // Runs one worktree change from the active tab's folder, then reads the list again.
    private async Task RunWorktreeWriteAsync(Func<WorktreeWriteService, string, Task> write, string success, string? changedFolder = null, string? select = null)
    {
        if (_worktreeWriter is not { } writer || _snapshot is null || _worktreeBusy) return;
        var root = _snapshot.Root;
        _worktreeBusy = true;
        if (changedFolder is not null) _activityLog.BeginOwnWrite(changedFolder);
        UpdateWorktreeSelection();
        Required<TextBlock>("WorktreeNotice").Text = "Applying the worktree change…";
        string? message = null;
        try
        {
            await write(writer, root);
            message = success;
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { message = WriteError(error); }
        finally
        {
            if (changedFolder is not null) _activityLog.EndOwnWrite(changedFolder, Clock());
            _worktreeBusy = false;
        }
        if (_closed || _snapshot?.Root != root || !Required<Control>("WorktreesPanel").IsVisible) return;
        if (message == success) RefreshAfterWorktreeChange(root);
        await LoadWorktreesAsync(select);
        if (message is not null) Required<TextBlock>("WorktreeNotice").Text = message;
    }

    // Views that show worktrees follow a change made here: the branch and worktree picker, and the graph's marks.
    private void RefreshAfterWorktreeChange(string root)
    {
        if (_recentVisible) PendingInspection = EnterRecentChangesAsync(keepSelection: true);
        if (_graphPage is not null) PendingGraphWorktrees = LoadGraphWorktreesAsync(root, _sessionVersion, CancellationToken.None);
    }

    private void ShowNewWorktreeForm()
    {
        if (_worktreeWriter is null || _worktreeList is null || _worktreeBusy) return;
        CancelWorktreeRemoval();
        Required<ListBox>("RelatedWorktrees").IsVisible = false;
        Required<Control>("NewWorktreeForm").IsVisible = true;
        Required<Control>("WorktreeActions").IsVisible = false;
        Required<Button>("NewWorktreeButton").IsVisible = Required<Button>("RefreshWorktreesButton").IsVisible = Required<Button>("PruneWorktreesButton").IsVisible = false;
        Required<TextBlock>("WorktreeDetails").Text = "";
        Required<TextBlock>("WorktreesTitle").Text = "New worktree";
        Required<TextBlock>("NewWorktreeError").Text = null;
        Required<TabStrip>("NewWorktreeMode").SelectedIndex = 0;
        Required<TextBox>("NewWorktreeBranchName").Text = "";
        _suggestedWorktreeFolder = null;
        Required<TextBox>("NewWorktreeFolder").Text = "";
        SuggestWorktreeFolder("");
        var taken = _worktreeList.Items.Select(item => item.Branch).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var picker = Required<SearchablePicker>("NewWorktreeExistingBranch");
        picker.ItemsSource = null; picker.Text = null;
        PendingWorktrees = LoadWorktreeBranchesAsync(picker, taken);
        UpdateNewWorktree(suggest: false);
        Required<TextBox>("NewWorktreeBranchName").Focus();
    }

    // Local branches that no worktree has checked out yet, which Git can check out into a new folder.
    private async Task LoadWorktreeBranchesAsync(SearchablePicker picker, HashSet<string> taken)
    {
        if (_revisions is null || _snapshot is null) return;
        try
        {
            var references = await _revisions.ReferencesAsync(_snapshot.Root, CancellationToken.None);
            if (_closed || !Required<Control>("NewWorktreeForm").IsVisible) return;
            picker.ItemsSource = references.Items.Where(item => item.Kind == "branch" && !taken.Contains(item.Name))
                .Select(item => new RevisionOption(item.Name[11..], item.Name[11..], item.ObjectId[..Math.Min(8, item.ObjectId.Length)])).ToArray();
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            if (!_closed) Required<TextBlock>("NewWorktreeBranchHint").Text = "Local branches could not be read. Use a new branch instead.";
        }
    }

    private void HideNewWorktreeForm(bool focusList)
    {
        Required<Control>("NewWorktreeForm").IsVisible = false;
        Required<SearchablePicker>("NewWorktreeExistingBranch").IsDropDownOpen = false;
        Required<ListBox>("RelatedWorktrees").IsVisible = true;
        Required<Control>("WorktreeActions").IsVisible = true;
        Required<Button>("NewWorktreeButton").IsVisible = Required<Button>("RefreshWorktreesButton").IsVisible = true;
        Required<Button>("PruneWorktreesButton").IsVisible = _worktreeList?.Items.Any(item => item.IsPrunable) == true;
        Required<TextBlock>("WorktreesTitle").Text = "Worktrees";
        UpdateWorktreeSelection();
        if (focusList) Required<ListBox>("RelatedWorktrees").Focus();
    }

    private (string Branch, bool Create) NewWorktreeBranch() => Required<TabStrip>("NewWorktreeMode").SelectedIndex == 0
        ? ((Required<TextBox>("NewWorktreeBranchName").Text ?? "").Trim(), true)
        : ((Required<SearchablePicker>("NewWorktreeExistingBranch").Text ?? "").Trim(), false);

    private void UpdateNewWorktree(bool suggest)
    {
        if (!Required<Control>("NewWorktreeForm").IsVisible) return;
        var creating = Required<TabStrip>("NewWorktreeMode").SelectedIndex == 0;
        Required<TextBox>("NewWorktreeBranchName").IsVisible = creating;
        Required<SearchablePicker>("NewWorktreeExistingBranch").IsVisible = !creating;
        var (branch, _) = NewWorktreeBranch();
        if (suggest) SuggestWorktreeFolder(branch);
        var current = _worktreeList?.Items.FirstOrDefault(item => _snapshot is not null && SessionRootComparer.Equals(SessionRoot(item.Root), SessionRoot(_snapshot.Root)));
        var start = current is null ? "this checkout's commit"
            : $"{(current.Branch is { } name ? name[11..] : "detached HEAD")}{(current.CommitId is { } id ? " · " + id[..8] : "")}";
        Required<TextBlock>("NewWorktreeBranchHint").Text = creating
            ? $"The new branch starts at {start}, the commit this tab has checked out."
            : "Branches already checked out in a worktree are not listed: Git checks a branch out in one place at a time.";
        var folder = (Required<TextBox>("NewWorktreeFolder").Text ?? "").Trim();
        Required<Button>("CreateWorktreeButton").IsEnabled = !_worktreeBusy && branch.Length > 0 && folder.Length > 0 && Path.IsPathFullyQualified(folder);
    }

    // Next to the main worktree, named after the repository and the branch, until the person types a folder of their own.
    private void SuggestWorktreeFolder(string branch)
    {
        var field = Required<TextBox>("NewWorktreeFolder");
        if (!string.IsNullOrEmpty(field.Text) && field.Text != _suggestedWorktreeFolder || _worktreeList?.Items.FirstOrDefault() is not { } main) return;
        var mainRoot = Path.TrimEndingDirectorySeparator(main.Root);
        var parent = Path.GetDirectoryName(mainRoot) ?? mainRoot;
        var invalid = Path.GetInvalidFileNameChars();
        var suffix = string.Concat(branch.Select(character => invalid.Contains(character) || character is '/' or '\\' || char.IsWhiteSpace(character) ? '-' : character)).Trim('-', '.');
        var name = Path.GetFileName(mainRoot) + (suffix.Length > 0 ? "-" + suffix : "-worktree");
        field.Text = _suggestedWorktreeFolder = Path.Combine(parent, name);
    }

    private async Task CreateWorktreeAsync()
    {
        if (_worktreeWriter is not { } writer || _snapshot is null || _worktreeBusy) return;
        var (branch, create) = NewWorktreeBranch();
        var folder = (Required<TextBox>("NewWorktreeFolder").Text ?? "").Trim();
        if (branch.Length == 0 || folder.Length == 0) return;
        var root = _snapshot.Root;
        var openTab = Required<CheckBox>("NewWorktreeOpenTab").IsChecked == true;
        var error = Required<TextBlock>("NewWorktreeError");
        error.Text = null;
        _worktreeBusy = true;
        UpdateNewWorktree(suggest: false);
        try
        {
            await writer.AddAsync(root, new WorktreeAddition(folder, branch, create));
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            _worktreeBusy = false;
            if (!_closed) { error.Text = WriteError(failure); UpdateNewWorktree(suggest: false); }
            return;
        }
        _worktreeBusy = false;
        if (_closed || _snapshot?.Root != root) return;
        if (openTab)
        {
            RefreshAfterWorktreeChange(root);
            CloseWorktrees(false);
            await OpenRepositoryAsync(folder);
            return;
        }
        HideNewWorktreeForm(focusList: true);
        RefreshAfterWorktreeChange(root);
        await LoadWorktreesAsync(folder);
        Required<TextBlock>("WorktreeNotice").Text = $"Created {Path.GetFileName(Path.TrimEndingDirectorySeparator(folder))} with branch {branch}.";
    }
}
