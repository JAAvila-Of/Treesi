using Avalonia.Controls;
using Avalonia.Threading;
using Treesi.Application;
using Treesi.Domain;

namespace Treesi.Desktop;

public sealed partial class MainWindow
{
    private static readonly string[] WorkingTreeConfirmations =
        ["BranchConfirmation", "StashConfirmation", "MergeConfirmation", "ConflictConfirmation", "MergeWriteConfirmation", "SyncConfirmation"];
    private readonly WorkingTreeActivityLog _activityLog = new();
    private PendingWorkingTreeWrite? _pendingWorkingTreeWrite;

    private sealed record PendingWorkingTreeWrite(WorkingTreeAction Action, RepositoryWriteTarget Target, WorkingTreeConfirmation View,
        string? Subject, Func<string?> CurrentSubject, string? ScopePath, Action Run)
    {
        /// <summary>The confirmed text must still describe what <see cref="Run"/> will act on.</summary>
        public bool StillDescribes(RepositoryWriteTarget? target) => target == Target && CurrentSubject() == Subject;
    }

    /// <summary>Time source for activity windows; replaceable by headless tests.</summary>
    internal Func<DateTimeOffset> Clock { get; set; } = () => DateTimeOffset.UtcNow;

    private void InitializeWorkingTreeSafety()
    {
        foreach (var name in WorkingTreeConfirmations)
        {
            var view = Required<WorkingTreeConfirmation>(name);
            view.Confirmed += () => ConfirmWorkingTreeWrite(view);
            view.Cancelled += CancelWorkingTreeConfirmation;
        }
        Required<Button>("SwitchLocalBranchButton").Click += (_, _) => RequestWorkingTreeWrite(WorkingTreeAction.Switch,
            "BranchConfirmation", () => Required<SearchablePicker>("SwitchBranchName").Text, null, () => ChangeBranch(BranchChange.Switch));
        Required<Button>("PullUpstreamButton").Click += (_, _) => RequestWorkingTreeWrite(WorkingTreeAction.Pull,
            "SyncConfirmation", () => null, null, () => StartSync(RemoteSyncAction.Pull, "Pull completed.", "Pulling upstream…"));
        Required<Button>("SaveStashButton").Click += (_, _) => RequestWorkingTreeWrite(WorkingTreeAction.SaveStash,
            "StashConfirmation", () => null, null, SaveStash);
        Required<Button>("ApplyStashButton").Click += (_, _) => RequestWorkingTreeWrite(WorkingTreeAction.ApplyStash,
            "StashConfirmation", () => SelectedStash() is { } stash ? StashLabel(stash) : null, null, ApplyStash);
        Required<Button>("StartMergeButton").Click += (_, _) => RequestWorkingTreeWrite(WorkingTreeAction.StartMerge,
            "MergeConfirmation", () => SelectedMergeSource()?.Name, null, StartMerge);
        Required<Button>("RequestAbortMergeButton").Click += (_, _) => RequestWorkingTreeWrite(WorkingTreeAction.AbortMerge,
            "MergeConfirmation", () => null, null, () => CompleteMerge(abort: true));
        // The merge editor's write panel holds only its confirmation, so cancelling it closes the panel too.
        Required<WorkingTreeConfirmation>("MergeWriteConfirmation").Cancelled += () =>
        {
            if (Required<Control>("MergeWritePanel").IsVisible) _modals.Dismiss();
        };
        Required<Button>("KeepCurrentButton").Click += (_, _) => RequestConflictResolution(ConflictSide.Current);
        Required<Button>("TakeIncomingButton").Click += (_, _) => RequestConflictResolution(ConflictSide.Incoming);
        _recentClock.Tick += (_, _) => RefreshWorkingTreeConfirmation();
    }

    private static string StashLabel(StashedChanges stash) => string.IsNullOrWhiteSpace(stash.Summary) ? stash.Id[..8] : stash.Summary;

    private void RequestConflictResolution(ConflictSide side)
    {
        var path = _resolutionDraft?.Path;
        RequestWorkingTreeWrite(WorkingTreeAction.ResolveConflict, "ConflictConfirmation", () => _resolutionDraft?.Path, path, () => ResolveConflict(side));
    }

    private void RequestWorkingTreeWrite(WorkingTreeAction action, string viewName, Func<string?> subjectSource, string? scopePath, Action run)
    {
        if (_writeBusy || CurrentWriteTarget() is not { } target) return;
        CancelWorkingTreeConfirmation();
        var view = Required<WorkingTreeConfirmation>(viewName);
        var subject = subjectSource();
        _pendingWorkingTreeWrite = new(action, target, view, subject, subjectSource, scopePath, run);
        view.CanConfirm = true;
        view.Show(WorkingTreeCopy.Effect(action, subject), DescribeActivity(_pendingWorkingTreeWrite));
    }

    private void ConfirmWorkingTreeWrite(WorkingTreeConfirmation view)
    {
        if (_pendingWorkingTreeWrite is not { } pending || pending.View != view || _writeBusy) return;
        var current = pending.StillDescribes(CurrentWriteTarget());
        CancelWorkingTreeConfirmation();
        if (current) pending.Run();
    }

    private void CancelWorkingTreeConfirmation()
    {
        if (_pendingWorkingTreeWrite is not { } pending) return;
        _pendingWorkingTreeWrite = null;
        pending.View.Hide();
    }

    private void RefreshWorkingTreeConfirmation()
    {
        if (_pendingWorkingTreeWrite is not { } pending) return;
        if (!pending.StillDescribes(CurrentWriteTarget()))
        {
            CancelWorkingTreeConfirmation();
            return;
        }
        pending.View.CanConfirm = !_writeBusy;
        pending.View.UpdateActivity(DescribeActivity(pending));
    }

    private string? DescribeActivity(PendingWorkingTreeWrite pending)
    {
        var now = Clock();
        return WorkingTreeCopy.Activity(_activityLog.Summarize(pending.Target.Root, now, pending.ScopePath), now, pending.ScopePath is not null);
    }

    /// <summary>Runs on the monitor thread as each event arrives, so timing matches the write that caused it.</summary>
    private void RecordWorkingTreeActivity(IReadOnlyDictionary<string, string> roots, RepositoryActivity activity)
    {
        if (activity.Error is not null || !roots.TryGetValue(activity.TargetId, out var root)) return;
        _activityLog.Record(root, activity.Paths, activity.Metadata || activity.References, Clock());
        Dispatcher.UIThread.Post(RefreshWorkingTreeConfirmation);
    }

    private void ObserveWorkingTrees(IEnumerable<RecentChangeTarget> targets)
    {
        var now = Clock();
        foreach (var target in targets)
            if (target.WorktreeRoot is { } root) _activityLog.BeginObserving(root, now);
    }
}
