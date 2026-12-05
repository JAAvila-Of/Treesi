using Treesi.Domain;

namespace Treesi.Application;

public sealed record RepositoryWriteTarget(string Root, string? Branch, string? Revision);
public sealed record CommitDraft(int StagedFileCount, string IndexFingerprint);
public sealed record CommitAuthor(string Name, string Email);
public readonly record struct IndexActions(bool CanStage, bool CanUnstage);
public enum IndexChange { Stage, Unstage }
public enum BranchChange { Create, Switch }

public interface IRepositoryWriter
{
    IndexActions DescribeIndexActions(FileChange file);
    Task ChangeIndexAsync(RepositoryWriteTarget target, string path, IndexChange change, CancellationToken token);
    Task<CommitDraft> ReadCommitDraftAsync(RepositoryWriteTarget target, CancellationToken token);
    Task CommitAsync(RepositoryWriteTarget target, CommitDraft draft, string message, CommitAuthor? author, CancellationToken token);
    Task ChangeBranchAsync(RepositoryWriteTarget target, string name, BranchChange change, CancellationToken token);
}

public sealed class RepositoryWriteService(IRepositoryWriter writer, IRepositoryChangeActions? changes = null)
{
    public bool SupportsChangeActions => changes is not null;

    public Task ChangeBlockAsync(RepositoryWriteTarget target, FileDiff diff, int hunk, int change, CancellationToken token = default)
    {
        Validate(target);
        if (diff.Revisions is not null || diff.Comparison is not (Comparison.WorkingTree or Comparison.Staged) ||
            diff.Options is not { FullContext: false, Whitespace: WhitespaceMode.Exact, ContextLines: > 0 } || diff.IsBinary ||
            hunk < 0 || hunk >= diff.Hunks.Count || diff.Patch.Length > TextPreview.CharacterLimit ||
            change < 0 || change >= ChangeRuns(diff.Hunks[hunk]))
            throw new InspectionException("invalid_block", "Select a block in an exact Unstaged or Staged diff.");
        diff.Options.Validate();
        return ChangeActions.ChangeBlockAsync(target, diff, hunk, change, token);
    }

    // A change run is a maximal sequence of consecutive added or removed lines; a missing-newline marker stays with its line.
    private static int ChangeRuns(DiffHunk hunk)
    {
        var runs = 0;
        var changing = false;
        foreach (var line in hunk.Lines)
        {
            if (line.Kind is DiffLineKind.Added or DiffLineKind.Removed)
            {
                if (!changing) runs++;
                changing = true;
            }
            else if (line.Kind == DiffLineKind.Context) changing = false;
        }
        return runs;
    }

    public Task<IReadOnlyList<StashedChanges>> ReadStashesAsync(RepositoryWriteTarget target, CancellationToken token = default)
    {
        Validate(target);
        return ChangeActions.ReadStashesAsync(target, token);
    }

    public Task SaveStashAsync(RepositoryWriteTarget target, string message, CancellationToken token = default)
    {
        Validate(target);
        if (message.Length > 240 || message.Any(char.IsControl))
            throw new InspectionException("invalid_stash_message", "Use a single-line stash name of up to 240 characters.");
        return ChangeActions.SaveStashAsync(target, message.Trim(), token);
    }

    public Task ApplyStashAsync(RepositoryWriteTarget target, string entryId, CancellationToken token = default)
    {
        Validate(target);
        if (!RevisionEndpoints.IsCommitId(entryId))
            throw new InspectionException("invalid_stash", "Select a saved stash.");
        return ChangeActions.ApplyStashAsync(target, entryId, token);
    }

    private IRepositoryChangeActions ChangeActions => changes ??
        throw new InspectionException("actions_unavailable", "These repository actions are unavailable.");

    public IndexActions DescribeIndexActions(FileChange file) => writer.DescribeIndexActions(file);

    public Task ChangeIndexAsync(RepositoryWriteTarget target, string path, IndexChange change, CancellationToken token = default)
    {
        Validate(target);
        if (!Enum.IsDefined(change) || string.IsNullOrWhiteSpace(path) || path.Length > 4096 || path.Contains('\0'))
            throw new InspectionException("invalid_index_change", "Choose one changed file and an index action.");
        return writer.ChangeIndexAsync(target, path, change, token);
    }

    public Task<CommitDraft> ReadCommitDraftAsync(RepositoryWriteTarget target, CancellationToken token = default)
    {
        Validate(target);
        return writer.ReadCommitDraftAsync(target, token);
    }

    public Task CommitAsync(RepositoryWriteTarget target, CommitDraft draft, string message, CommitAuthor? author = null, CancellationToken token = default)
    {
        Validate(target);
        if (draft.StagedFileCount < 1) throw new InspectionException("nothing_staged", "Stage at least one file before committing.");
        if (string.IsNullOrWhiteSpace(message) || message.Length > 4096 || message.Contains('\0'))
            throw new InspectionException("invalid_commit_message", "Enter a commit message of up to 4,096 characters.");
        if (author is not null && (!ValidIdentity(author.Name) || !ValidIdentity(author.Email) ||
            !author.Email.Contains('@') || author.Email.Any(char.IsWhiteSpace)))
            throw new InspectionException("invalid_commit_author", "Enter a name and email for this commit.");
        return writer.CommitAsync(target, draft, message.Trim(), author, token);
    }

    public Task ChangeBranchAsync(RepositoryWriteTarget target, string name, BranchChange change, CancellationToken token = default)
    {
        Validate(target);
        if (!Enum.IsDefined(change) || string.IsNullOrWhiteSpace(name) || name.Length > 256 || name.Any(char.IsControl))
            throw new InspectionException("invalid_branch", "Choose a valid local branch name.");
        return writer.ChangeBranchAsync(target, name, change, token);
    }

    private static bool ValidIdentity(string value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 254 && value.All(c => !char.IsControl(c) && c is not ('<' or '>'));

    private static void Validate(RepositoryWriteTarget target)
    {
        if (string.IsNullOrWhiteSpace(target.Root) || target.Root.Contains('\0') || !Path.IsPathFullyQualified(target.Root))
            throw new InspectionException("invalid_path", "Choose an open working folder for this action.");
    }
}
