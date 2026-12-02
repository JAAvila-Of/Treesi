using Treesi.Domain;

namespace Treesi.Application;

public sealed record MergeSource(string Name, string Revision);
public sealed record MergeDraft(string IncomingRevision, CommitDraft Index, int ConflictCount, string ConflictFingerprint);
public sealed record ConflictReview(FileDiff Diff, string IncomingRevision, string IndexFingerprint, string WorkingFingerprint);
public enum ConflictSide { Current, Incoming }

public interface IRepositoryMerge
{
    Task<MergeDraft?> ReadMergeAsync(RepositoryWriteTarget target, CancellationToken token);
    Task StartMergeAsync(RepositoryWriteTarget target, MergeSource source, CancellationToken token);
    Task<ConflictReview> ReadConflictAsync(RepositoryWriteTarget target, string path, DiffOptions options, CancellationToken token);
    Task ResolveConflictAsync(RepositoryWriteTarget target, ConflictReview review, ConflictSide side, CancellationToken token);
    Task CommitMergeAsync(RepositoryWriteTarget target, MergeDraft draft, CancellationToken token);
    Task AbortMergeAsync(RepositoryWriteTarget target, MergeDraft draft, CancellationToken token);
}

public sealed class RepositoryMergeService(IRepositoryMerge repository)
{
    public Task<MergeDraft?> ReadAsync(RepositoryWriteTarget target, CancellationToken token = default)
    {
        Validate(target);
        return repository.ReadMergeAsync(target, token);
    }

    public Task StartAsync(RepositoryWriteTarget target, MergeSource source, CancellationToken token = default)
    {
        Validate(target);
        if (!RevisionEndpoints.IsCommitId(source.Revision) || string.IsNullOrWhiteSpace(source.Name) ||
            source.Name.Length > 1024 || source.Name.Any(char.IsControl))
            throw new InspectionException("invalid_merge_source", "Choose a local branch to merge.");
        return repository.StartMergeAsync(target, source, token);
    }

    public Task<ConflictReview> ReadConflictAsync(RepositoryWriteTarget target, string path, DiffOptions options, CancellationToken token = default)
    {
        Validate(target);
        options.Validate();
        return repository.ReadConflictAsync(target, path, options, token);
    }

    public Task ResolveAsync(RepositoryWriteTarget target, ConflictReview review, ConflictSide side, CancellationToken token = default)
    {
        Validate(target);
        if (!Enum.IsDefined(side)) throw new InspectionException("invalid_conflict_side", "Choose a side to resolve this file.");
        return repository.ResolveConflictAsync(target, review, side, token);
    }

    public Task CommitAsync(RepositoryWriteTarget target, MergeDraft draft, CancellationToken token = default)
    {
        Validate(target);
        return repository.CommitMergeAsync(target, draft, token);
    }

    public Task AbortAsync(RepositoryWriteTarget target, MergeDraft draft, CancellationToken token = default)
    {
        Validate(target);
        return repository.AbortMergeAsync(target, draft, token);
    }

    private static void Validate(RepositoryWriteTarget target)
    {
        if (string.IsNullOrWhiteSpace(target.Root) || !Path.IsPathFullyQualified(target.Root) || target.Root.Contains('\0') ||
            string.IsNullOrWhiteSpace(target.Branch) || !RevisionEndpoints.IsCommitId(target.Revision))
            throw new InspectionException("merge_unavailable", "Check out a local branch with a commit.");
    }
}
