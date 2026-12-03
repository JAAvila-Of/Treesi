using Treesi.Domain;

namespace Treesi.Application;

public interface IWorktreeReader
{
    Task<RepositoryWorktrees> ReadWorktreesAsync(string repository, CancellationToken cancellationToken = default);
}
public interface IWorktreeService
{
    Task<RepositoryWorktrees> ListAsync(string repository, CancellationToken cancellationToken = default);
}
public sealed class WorktreeService(IWorktreeReader reader) : IWorktreeService
{
    public async Task<RepositoryWorktrees> ListAsync(string repository, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(repository) || repository.Contains('\0')) throw new InspectionException("invalid_path", "Choose a local repository path.");
        var result = await reader.ReadWorktreesAsync(repository, cancellationToken);
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        if (result.ContentTrust != "untrusted" || !ValidPath(result.Root) || result.Items.Count is < 1 or > RepositoryWorktrees.MaximumEntries
            || result.Items.Any(item => !ValidPath(item.Root) || item.CommitId is not null && !RevisionEndpoints.IsCommitId(item.CommitId)
                || item.IsBare && (item.CommitId is not null || item.Branch is not null || item.IsDetached)
                || !item.IsBare && (item.IsDetached ? item.Branch is not null || item.CommitId is null : item.Branch is null)
                || item.Branch is not null && (!item.Branch.StartsWith("refs/heads/", StringComparison.Ordinal) || item.Branch.Length is <= 11 or > 1024 || item.Branch.Any(char.IsControl))
                || !item.IsLocked && item.LockReason is not null || !item.IsPrunable && item.PruneReason is not null
                || item.LockReason?.Length > 4096 || item.PruneReason?.Length > 4096)
            || result.Items.Select(item => Path.GetFullPath(item.Root)).Distinct(comparer).Count() != result.Items.Count
            || !result.Items.Any(item => !item.IsBare && comparer.Equals(Path.GetFullPath(item.Root), Path.GetFullPath(result.Root))))
            throw new InspectionException("invalid_worktrees", "The provider returned unsupported or inconsistent worktree metadata.");
        return result;
    }

    private static bool ValidPath(string path) => path.Length <= RepositoryWorktrees.MaximumPathLength && !path.Contains('\0') && Path.IsPathFullyQualified(path);
}
public sealed class InstrumentedWorktreeService(IWorktreeService inner) : IWorktreeService
{
    public Task<RepositoryWorktrees> ListAsync(string repository, CancellationToken cancellationToken = default) =>
        InstrumentedInspectionService.MeasureAsync("worktrees", () => inner.ListAsync(repository, cancellationToken));
}

/// <summary>A new worktree: a folder that does not exist yet, or is empty, and the local branch it checks out.</summary>
public sealed record WorktreeAddition(string Path, string Branch, bool CreateBranch);

/// <summary>
/// Changes the set of worktrees registered with a repository. Adding writes only into the new folder; removing deletes
/// a clean worktree's folder and keeps its branch and commits. Neither touches the folder the request comes from.
/// </summary>
public interface IWorktreeWriter
{
    /// <summary>Checks <see cref="WorktreeAddition.Branch"/> out into a new folder; a new branch starts at the repository's current commit.</summary>
    Task AddWorktreeAsync(string repository, WorktreeAddition addition, CancellationToken cancellationToken = default);

    /// <summary>Deletes a linked worktree's folder and its registration. Git refuses one with changes, untracked files or a lock.</summary>
    Task RemoveWorktreeAsync(string repository, string worktree, CancellationToken cancellationToken = default);

    Task SetWorktreeLockAsync(string repository, string worktree, bool locked, CancellationToken cancellationToken = default);

    /// <summary>Drops the registrations of worktrees whose folders no longer exist.</summary>
    Task PruneWorktreesAsync(string repository, CancellationToken cancellationToken = default);
}

/// <summary>Validates worktree changes before they reach the provider.</summary>
public sealed class WorktreeWriteService(IWorktreeWriter writer)
{
    public Task AddAsync(string repository, WorktreeAddition addition, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(addition);
        ValidateRepository(repository);
        if (!ValidPath(addition.Path))
            throw new InspectionException("invalid_worktree_path", "Choose a full folder path for the new worktree.");
        if (string.IsNullOrWhiteSpace(addition.Branch) || addition.Branch.Length > 256 || addition.Branch.Any(char.IsControl) || addition.Branch.Any(char.IsWhiteSpace))
            throw new InspectionException("invalid_branch", "Choose a valid local branch name.");
        return writer.AddWorktreeAsync(repository, addition with { Branch = addition.Branch.Trim() }, cancellationToken);
    }

    public Task RemoveAsync(string repository, string worktree, CancellationToken cancellationToken = default)
    {
        ValidateRepository(repository);
        ValidateWorktree(worktree);
        return writer.RemoveWorktreeAsync(repository, worktree, cancellationToken);
    }

    public Task SetLockAsync(string repository, string worktree, bool locked, CancellationToken cancellationToken = default)
    {
        ValidateRepository(repository);
        ValidateWorktree(worktree);
        return writer.SetWorktreeLockAsync(repository, worktree, locked, cancellationToken);
    }

    public Task PruneAsync(string repository, CancellationToken cancellationToken = default)
    {
        ValidateRepository(repository);
        return writer.PruneWorktreesAsync(repository, cancellationToken);
    }

    private static void ValidateRepository(string repository)
    {
        if (!ValidPath(repository)) throw new InspectionException("invalid_path", "Choose an open repository for this action.");
    }

    private static void ValidateWorktree(string worktree)
    {
        if (!ValidPath(worktree)) throw new InspectionException("invalid_worktree_path", "Choose a registered worktree.");
    }

    private static bool ValidPath(string? path) =>
        !string.IsNullOrWhiteSpace(path) && path.Length <= RepositoryWorktrees.MaximumPathLength && !path.Contains('\0') && Path.IsPathFullyQualified(path);
}
