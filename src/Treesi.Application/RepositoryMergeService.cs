using Treesi.Domain;

namespace Treesi.Application;

public sealed record MergeSource(string Name, string Revision);
public sealed record MergeDraft(string IncomingRevision, CommitDraft Index, int ConflictCount, string ConflictFingerprint);
/// <summary>What a conflict was read against: the operation's incoming commit, the file's unmerged index entries and its working bytes.</summary>
public sealed record ConflictFingerprint(string OperationHead, string Index, string Working)
{
    /// <summary>
    /// The state of a conflict whose working file could not be read this time, because another program holds it open. It
    /// matches no model, and a later read may give the real state.
    /// </summary>
    public static ConflictFingerprint Unreadable { get; } = new("", "", "");
}
public sealed record ConflictReview(FileDiff Diff, ConflictFingerprint Fingerprint);
/// <summary>How many conflicts a conflicted file's merge model has, and the state that count was read from.</summary>
public sealed record ConflictTally(string Path, ConflictFingerprint Fingerprint, int Conflicts);
public enum ConflictSide { Current, Incoming }

/// <summary>One side of a conflicted operation: a display label, the reference it came from (when known) and its commit.</summary>
public sealed record MergeSideInfo(string Label, string? Reference, string CommitId, string Subject, string Author, string AuthoredAt);

/// <summary>A conflicted file's three-way model, the sides it merges and the state it was read from.</summary>
public sealed record ConflictModel(string Path, RepositoryOperationKind Operation, MergeModel Model, MergeSideInfo Current,
    MergeSideInfo Incoming, ConflictFingerprint Fingerprint);

public interface IRepositoryMerge
{
    Task<MergeDraft?> ReadMergeAsync(RepositoryWriteTarget target, CancellationToken token);
    Task StartMergeAsync(RepositoryWriteTarget target, MergeSource source, CancellationToken token);
    Task<ConflictReview> ReadConflictAsync(RepositoryWriteTarget target, string path, DiffOptions options, CancellationToken token);
    Task ResolveConflictAsync(RepositoryWriteTarget target, string path, ConflictFingerprint fingerprint, ConflictSide side, CancellationToken token);

    /// <summary>Reads a conflicted file's merge model; null when the file is unsupported (a missing or special side, binary or non-UTF-8 text).</summary>
    Task<ConflictModel?> ReadConflictModelAsync(RepositoryWriteTarget target, string path, CancellationToken token);

    /// <summary>
    /// Reads only the state a conflicted file's model would carry, or null when a side is missing or not a regular file. Much
    /// cheaper than <see cref="ReadConflictModelAsync"/>, so a refresh can tell whether the model it shows is still current.
    /// A provider may return <see cref="ConflictFingerprint.Unreadable"/> when the working file cannot be read this time,
    /// such as while another program holds it open; that state matches no model, and a later read may give the real one.
    /// </summary>
    async Task<ConflictFingerprint?> ReadConflictFingerprintAsync(RepositoryWriteTarget target, string path, CancellationToken token) =>
        (await ReadConflictModelAsync(target, path, token))?.Fingerprint;

    /// <summary>
    /// Counts each file's conflicts as its merge model would. Files without a model (unsupported, binary, a missing side) are
    /// left out. This default reads the models one by one; a provider can count the whole list in one pass.
    /// </summary>
    async Task<IReadOnlyList<ConflictTally>> CountConflictsAsync(RepositoryWriteTarget target, IReadOnlyList<string> paths, CancellationToken token)
    {
        var tallies = new List<ConflictTally>();
        foreach (var path in paths)
            if (await ReadConflictModelAsync(target, path, token) is { } conflict)
                tallies.Add(new(conflict.Path, conflict.Fingerprint, conflict.Model.ConflictCount));
        return tallies;
    }

    /// <summary>Writes <paramref name="result"/> to the conflicted file read as <paramref name="model"/> and marks it resolved.</summary>
    Task ApplyResolutionAsync(RepositoryWriteTarget target, ConflictModel model, string result, CancellationToken token);
    Task CommitMergeAsync(RepositoryWriteTarget target, MergeDraft draft, CancellationToken token);
    Task AbortMergeAsync(RepositoryWriteTarget target, MergeDraft draft, CancellationToken token);
}

public sealed class RepositoryMergeService(IRepositoryMerge repository)
{
    // A changed-file list can be long, but one count request must stay bounded.
    public const int MaxTallyPaths = 2000;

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
        ArgumentNullException.ThrowIfNull(review);
        return ResolveAsync(target, review.Diff.Path, review.Fingerprint, side, token);
    }

    /// <summary>Takes one side of a conflicted file read with <paramref name="fingerprint"/>, during any operation that stops in a conflict.</summary>
    public Task ResolveAsync(RepositoryWriteTarget target, string path, ConflictFingerprint fingerprint, ConflictSide side, CancellationToken token = default)
    {
        ValidateResolution(target);
        ArgumentNullException.ThrowIfNull(fingerprint);
        if (string.IsNullOrWhiteSpace(path) || path.Contains('\0'))
            throw new InspectionException("invalid_path", "Choose a conflicted repository file.");
        if (!Enum.IsDefined(side)) throw new InspectionException("invalid_conflict_side", "Choose a side to resolve this file.");
        return repository.ResolveConflictAsync(target, path, fingerprint, side, token);
    }

    public Task<ConflictModel?> ReadConflictModelAsync(RepositoryWriteTarget target, string path, CancellationToken token = default)
    {
        ValidateResolution(target);
        if (string.IsNullOrWhiteSpace(path) || path.Contains('\0'))
            throw new InspectionException("invalid_path", "Choose a conflicted repository file.");
        return repository.ReadConflictModelAsync(target, path, token);
    }

    /// <summary>The fingerprint a fresh <see cref="ReadConflictModelAsync"/> would carry, read without building the model.</summary>
    public Task<ConflictFingerprint?> ReadConflictFingerprintAsync(RepositoryWriteTarget target, string path, CancellationToken token = default)
    {
        ValidateResolution(target);
        if (string.IsNullOrWhiteSpace(path) || path.Contains('\0'))
            throw new InspectionException("invalid_path", "Choose a conflicted repository file.");
        return repository.ReadConflictFingerprintAsync(target, path, token);
    }

    /// <summary>The conflict count each file's merge model would show, for a whole changed-file list at once.</summary>
    public Task<IReadOnlyList<ConflictTally>> CountConflictsAsync(RepositoryWriteTarget target, IReadOnlyList<string> paths, CancellationToken token = default)
    {
        ValidateResolution(target);
        ArgumentNullException.ThrowIfNull(paths);
        if (paths.Any(string.IsNullOrWhiteSpace)) throw new InspectionException("invalid_path", "A path is required.");
        if (paths.Count > MaxTallyPaths || paths.Any(path => path.Length > 4096 || path.Contains('\0')))
            throw new InspectionException("invalid_path", "Choose up to 2,000 conflicted repository files.");
        return repository.CountConflictsAsync(target, paths, token);
    }

    public Task ApplyAsync(RepositoryWriteTarget target, ConflictModel model, string result, CancellationToken token = default)
    {
        ValidateResolution(target);
        ArgumentNullException.ThrowIfNull(model);
        // A cheap pre-check against the model's own texts. The provider repeats it against the versions it verifies, because a
        // markers-only model can carry a broken block's marker lines as ordinary text.
        if (result is null || result.Contains('\0') ||
            ConflictMarkers.HasUnknownMarker(result, model.Model.Regions.SelectMany(region => new[] { region.Base, region.Current, region.Incoming })))
            throw InvalidResolution();
        return repository.ApplyResolutionAsync(target, model, result, token);
    }

    private static InspectionException InvalidResolution() =>
        new("invalid_resolution", "The result still contains conflict markers. Resolve every block before applying it.");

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

    // A rebase, and a cherry-pick or revert on a detached HEAD, resolve conflicts without a branch checked out.
    private static void ValidateResolution(RepositoryWriteTarget target)
    {
        if (string.IsNullOrWhiteSpace(target.Root) || !Path.IsPathFullyQualified(target.Root) || target.Root.Contains('\0') ||
            (target.Branch is not null && string.IsNullOrWhiteSpace(target.Branch)) || !RevisionEndpoints.IsCommitId(target.Revision))
            throw new InspectionException("merge_unavailable", "Check out a commit before resolving conflicts.");
    }
}
