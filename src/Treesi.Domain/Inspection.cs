namespace Treesi.Domain;

public enum Comparison { WorkingTree, Staged, Head, Revisions }
public enum DiffLineKind { Context, Added, Removed, Metadata }

public sealed record FileChange(string Path, string? OriginalPath, string IndexStatus, string WorkingTreeStatus)
{
    public bool IsUntracked => IndexStatus == "?";
    public bool IsConflicted { get; init; }

    /// <summary>
    /// How many conflict blocks the working file of a conflicted file still has, as counted by the provider; 0 when
    /// unknown, such as for a file that is not conflicted, too large to read or not a regular file in the worktree.
    /// </summary>
    public int ConflictBlocks { get; init; }
    public override string ToString() => $"{IndexStatus}{WorkingTreeStatus}   {Path}";
}
public enum RepositoryOperationKind { None, Merge, Rebase, CherryPick, Revert }

public sealed record RepositoryOperationState(RepositoryOperationKind Kind, int ConflictCount)
{
    public static RepositoryOperationState None { get; } = new(RepositoryOperationKind.None, 0);
    public bool NeedsAttention => Kind != RepositoryOperationKind.None || ConflictCount > 0;

    /// <summary>
    /// The provider's own command that goes on with the operation once its conflicts are resolved, for operations that
    /// continue outside Treesi (rebase, cherry-pick, revert). Null when there is none, such as for a merge or no operation.
    /// </summary>
    public string? ContinueCommand { get; init; }

    /// <summary>
    /// True when the provider's own state says the operation stopped on conflicts, even after they were resolved outside
    /// Treesi; null when it cannot tell. The provider never reports false.
    /// </summary>
    public bool? HadConflicts { get; init; }
}

public sealed record RepositorySnapshot(string Root, string? SelectedPath, IReadOnlyList<FileChange> Files)
{
    public RepositoryOperationState Operation { get; init; } = RepositoryOperationState.None;
    public bool MergeInProgress => Operation.Kind == RepositoryOperationKind.Merge;
}
public sealed record DiffLine(DiffLineKind Kind, int? OldLine, int? NewLine, string Text);
public sealed record DiffHunk(string Header, IReadOnlyList<DiffLine> Lines);
public sealed record FileDiff(string Path, Comparison Comparison, string Patch, bool IsBinary,
    IReadOnlyList<DiffHunk> Hunks, string ContentTrust = "untrusted", DiffOptions? Options = null, RevisionEndpoints? Revisions = null);

public sealed class InspectionException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}
