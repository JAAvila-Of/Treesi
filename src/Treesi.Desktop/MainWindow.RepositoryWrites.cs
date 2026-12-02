using Avalonia.Controls;
using Treesi.Application;
using Treesi.Domain;

namespace Treesi.Desktop;

public sealed partial class MainWindow
{
    private RepositoryWriteService? _writer;
    private bool _writeBusy;
    private long _writeDraftVersion;
    private RepositoryWriteTarget? _writeDraftTarget;
    private CommitDraft? _commitDraft;
    internal Task PendingWrite { get; private set; } = Task.CompletedTask;

    private void InitializeRepositoryWrites(RepositoryWriteService? writer)
    {
        _writer = writer;
        Required<Button>("StageFileButton").Click += (_, _) => ChangeSelectedIndex(IndexChange.Stage);
        Required<Button>("UnstageFileButton").Click += (_, _) => ChangeSelectedIndex(IndexChange.Unstage);
        Required<Button>("OpenCommitButton").Click += (_, _) => PendingWrite = OpenCommitDraftAsync();
        Required<Button>("CreateCommitButton").Click += (_, _) => CommitStagedFiles();
        Required<Button>("OpenBranchActionsButton").Click += (_, _) => OpenBranchActions();
        Required<Button>("CreateLocalBranchButton").Click += (_, _) => ChangeBranch(BranchChange.Create);
        InitializeRepositoryChangeActions();
        InitializeWorkingTreeSafety();
        foreach (var field in new[] { "CommitWriteMessage", "CreateBranchName" })
            Required<TextBox>(field).PropertyChanged += (_, args) =>
            {
                if (args.Property == TextBox.TextProperty) UpdateRepositoryWriteChrome();
            };
        Required<SearchablePicker>("SwitchBranchName").PropertyChanged += (_, args) =>
        {
            if (args.Property == SearchablePicker.TextProperty) UpdateRepositoryWriteChrome();
        };
        UpdateRepositoryWriteChrome();
    }

    private RepositoryWriteTarget? CurrentWriteTarget()
    {
        if (!_recentVisible || _recentSelected is not { Target: { IsUnavailable: false, WorktreeRoot: { } root } target, Snapshot: not null }
            || !SessionRootComparer.Equals(_snapshot?.Root, root)) return null;
        return new(root, target.Branch, target.CommitId);
    }

    private void UpdateRepositoryWriteChrome()
    {
        var target = _writer is null ? null : CurrentWriteTarget();
        var canWrite = target is not null && !_writeBusy;
        var available = canWrite && _snapshot?.MergeInProgress != true;
        var file = _files.SelectedFile?.Change;
        var actions = file is null ? default : _writer?.DescribeIndexActions(file) ?? default;
        Required<Control>("RecentWriteActions").IsVisible = _recentVisible && _writer is not null;
        Required<Control>("RepositoryReadOnlyGlyph").IsVisible = target is null;
        Required<TextBlock>("RepositoryAccessLabel").Text = target is null ? "Read-only" : "Local Git";
        if (_recentVisible && _revisionComparison is null)
            Required<TextBlock>("WorkspaceScopeHint").Text = target is null ? "Local changes · read only" : "Local changes";
        Required<Button>("StageFileButton").IsEnabled = available && actions.CanStage;
        Required<Button>("UnstageFileButton").IsEnabled = available && actions.CanUnstage;
        Required<Button>("OpenCommitButton").IsEnabled = available && target?.Branch is not null &&
            _allFiles.Any(item => _writer!.DescribeIndexActions(item).CanUnstage);
        Required<Button>("OpenBranchActionsButton").IsEnabled = available;
        var draftAvailable = available && _writeDraftTarget is not null && _writeDraftTarget == target;
        Required<Button>("CreateCommitButton").IsEnabled = draftAvailable && _commitDraft?.StagedFileCount > 0 &&
            !string.IsNullOrWhiteSpace(Required<TextBox>("CommitWriteMessage").Text);
        Required<Button>("CreateLocalBranchButton").IsEnabled = draftAvailable && target?.Revision is not null &&
            !string.IsNullOrWhiteSpace(Required<TextBox>("CreateBranchName").Text);
        Required<Button>("SwitchLocalBranchButton").IsEnabled = draftAvailable &&
            !string.IsNullOrWhiteSpace(Required<SearchablePicker>("SwitchBranchName").Text);
        UpdateRemoteSyncChrome(available, target, draftAvailable);
        UpdateStashChrome(available, target, draftAvailable);
        UpdateBlockWriteChrome();
        UpdateMergeChrome(target, canWrite);
        RefreshWorkingTreeConfirmation();
    }

    private void ChangeSelectedIndex(IndexChange change)
    {
        if (_writer is not { } writer || CurrentWriteTarget() is not { } target || _files.SelectedFile is not { } file) return;
        PendingWrite = RunRepositoryWriteAsync(target, () => writer.ChangeIndexAsync(target, file.Path, change),
            change == IndexChange.Stage ? "File staged." : "File unstaged.", refreshCatalog: false);
    }

    private async Task OpenCommitDraftAsync()
    {
        if (_writer is not { } writer || _writeBusy || CurrentWriteTarget() is not { Branch: not null } target) return;
        CloseRepositoryWritePanels();
        _writeDraftTarget = target;
        var version = _writeDraftVersion;
        var summary = Required<TextBlock>("CommitWriteSummary");
        var error = Required<TextBlock>("CommitWriteError");
        var message = Required<TextBox>("CommitWriteMessage");
        summary.Text = "Checking the staging area…";
        error.Text = null;
        message.Text = "";
        Required<Control>("CommitWritePanel").IsVisible = true;
        message.Focus();
        try
        {
            var draft = await writer.ReadCommitDraftAsync(target, _recentCancellation?.Token ?? CancellationToken.None);
            if (version != _writeDraftVersion || _closed) return;
            _commitDraft = draft;
            summary.Text = $"{draft.StagedFileCount} staged {(draft.StagedFileCount == 1 ? "file" : "files")} · {WriteTargetLabel(target)}";
        }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            if (version == _writeDraftVersion && !_closed) error.Text = WriteError(exception);
        }
        if (!_closed) UpdateRepositoryWriteChrome();
    }

    private void CommitStagedFiles()
    {
        if (_writer is not { } writer || _commitDraft is not { } commit || CurrentWriteTarget() is not { } target || _writeDraftTarget != target) return;
        var message = Required<TextBox>("CommitWriteMessage").Text ?? "";
        var name = Required<TextBox>("CommitWriteName").Text?.Trim() ?? "";
        var email = Required<TextBox>("CommitWriteEmail").Text?.Trim() ?? "";
        var author = name.Length == 0 && email.Length == 0 ? null : new CommitAuthor(name, email);
        PendingWrite = RunRepositoryWriteAsync(target, () => writer.CommitAsync(target, commit, message, author),
            "Commit created.", Required<TextBlock>("CommitWriteError"));
    }

    private void OpenBranchActions()
    {
        if (_writeBusy || CurrentWriteTarget() is not { } target) return;
        CloseRepositoryWritePanels();
        _writeDraftTarget = target;
        var input = Required<TextBox>("CreateBranchName");
        var picker = Required<SearchablePicker>("SwitchBranchName");
        picker.ItemsSource = _recentItems.Where(item => item.Target.Branch is not null && item.Target.Branch != target.Branch)
            .Select(item => new RevisionOption(item.Name, item.Name, item.Target.WorktreeRoot is null ? "" : "Checked out in another worktree"))
            .ToArray();
        picker.Text = null;
        input.Text = "";
        Required<TextBlock>("BranchWriteError").Text = null;
        Required<TextBlock>("BranchWriteSummary").Text = WriteTargetLabel(target);
        Required<Control>("BranchWritePanel").IsVisible = true;
        UpdateRepositoryWriteChrome();
        if (target.Revision is null) picker.Focus(); else input.Focus();
    }

    private void ChangeBranch(BranchChange change)
    {
        if (_writer is not { } writer || CurrentWriteTarget() is not { } target || _writeDraftTarget != target) return;
        var name = change == BranchChange.Create ? Required<TextBox>("CreateBranchName").Text?.Trim() : Required<SearchablePicker>("SwitchBranchName").Text;
        if (string.IsNullOrWhiteSpace(name)) return;
        PendingWrite = RunRepositoryWriteAsync(target, () => writer.ChangeBranchAsync(target, name, change),
            change == BranchChange.Create ? "Branch created." : "Branch switched.", Required<TextBlock>("BranchWriteError"));
    }

    private async Task RunRepositoryWriteAsync(RepositoryWriteTarget target, Func<Task> write, string success, TextBlock? error = null,
        bool refreshCatalog = true, string activity = "Applying local Git change…", Func<Task>? afterWrite = null)
    {
        if (_writeBusy || CurrentWriteTarget() != target) return;
        var version = _recentVersion;
        _writeBusy = true;
        _activityLog.BeginOwnWrite(target.Root);
        if (error is not null) error.Text = null;
        _status.Text = activity;
        UpdateRepositoryWriteChrome();
        try
        {
            await write();
            if (_closed || version != _recentVersion || !SessionRootComparer.Equals(_recentSelected?.Target.WorktreeRoot, target.Root)) return;
            if (afterWrite is not null) await afterWrite();
            else
            {
                CloseRepositoryWritePanels();
                if (refreshCatalog) await EnterRecentChangesAsync(keepSelection: true, preferredWorktree: target.Root);
                else await RefreshAfterRepositoryWriteAsync();
            }
            if (!_closed && _recentVersion == (afterWrite is null && refreshCatalog ? version + 1 : version)) _status.Text = success;
        }
        catch (Exception exception)
        {
            if (_closed || version != _recentVersion) return;
            var message = WriteError(exception);
            if (error is not null && error.IsEffectivelyVisible) error.Text = message;
            _status.Text = message;
        }
        finally
        {
            _activityLog.EndOwnWrite(target.Root, Clock());
            _writeBusy = false;
            if (!_closed) UpdateRepositoryWriteChrome();
        }
    }

    private void CloseRepositoryWritePanels()
    {
        CancelWorkingTreeConfirmation();
        _writeDraftVersion++;
        _writeDraftTarget = null;
        _commitDraft = null;
        CloseSyncPanel();
        CloseStashPanel();
        CloseMergePanels();
        Required<SearchablePicker>("SwitchBranchName").IsDropDownOpen = false;
        Required<Control>("CommitWritePanel").IsVisible = Required<Control>("BranchWritePanel").IsVisible = false;
    }

    private string WriteTargetLabel(RepositoryWriteTarget target) =>
        $"{_recentSelected?.Name ?? "Current revision"} · {target.Root}";

    private static string WriteError(Exception error) =>
        error is InspectionException known ? known.Message : "Git could not complete this action. Refresh the repository before retrying.";
}
