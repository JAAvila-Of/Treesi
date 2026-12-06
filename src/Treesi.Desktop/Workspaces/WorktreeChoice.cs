using Treesi.Domain;

namespace Treesi.Desktop.Workspaces;

/// <summary>One registered worktree as the Worktrees panel lists it, with what can be done to it from the active tab.</summary>
public sealed record WorktreeChoice(RepositoryWorktree Worktree, bool IsCurrent, bool IsOpen, bool IsMain = false)
{
    public string Name => Clean(Path.GetFileName(Path.TrimEndingDirectorySeparator(Worktree.Root)) is { Length: > 0 } name ? name : Worktree.Root);
    /// <summary>What assistive technology reads for the row; without it the list announces the record's type and members.
    /// It carries the branch and the state the row shows, so worktrees are told apart without the visual columns.</summary>
    public string AccessibleName => $"{Name} worktree, {Branch}, {string.Join(", ", States)}, {Location}";
    public string Location => Clean(Worktree.Root);
    public string Branch => Worktree.IsBare ? "Bare repository" : Worktree.IsDetached ? "Detached HEAD" : Worktree.Branch is { } name ? Clean(name[11..]) : "Unborn branch";
    public string State => string.Join(" · ", States);
    private IEnumerable<string> States => new[] { IsMain ? "Main" : null, IsCurrent ? "This tab" : IsOpen ? "Open tab" : "Not open", Worktree.IsLocked ? "Locked" : null, Worktree.IsPrunable ? "Folder missing" : null, Worktree.CommitId is null && !Worktree.IsBare ? "Unborn" : null }.OfType<string>();
    public bool CanOpen => !Worktree.IsBare && !Worktree.IsPrunable;

    /// <summary>Why the worktree cannot be removed from here, or null when it can.</summary>
    public string? RemoveBlocker =>
        IsMain || Worktree.IsBare ? "The main worktree holds the repository itself and cannot be removed."
        : IsCurrent ? "This tab is open on this worktree. Remove it from another worktree's tab."
        : IsOpen ? "Close this worktree's tab before removing it."
        : Worktree.IsLocked ? "Unlock this worktree before removing it."
        : Worktree.IsPrunable ? "This worktree's folder is gone. Use Clean up to drop its record."
        : null;

    public bool CanRemove => RemoveBlocker is null;

    /// <summary>Git locks linked worktrees only; a missing folder is cleaned up rather than locked.</summary>
    public bool CanLock => !IsMain && !Worktree.IsBare && !Worktree.IsPrunable;

    public string Details => string.Join('\n', new[] { Worktree.CommitId, Worktree.LockReason is { Length: > 0 } locked ? "Lock: " + Clean(locked) : null, Worktree.PruneReason is { Length: > 0 } prune ? "Prunable: " + Clean(prune) : null }.Where(item => item is not null));
    private static string Clean(string value) => HistoryCommitItem.Preview(string.Concat(value.Select(character => char.IsControl(character) ? ' ' : character)), 4096);
}
