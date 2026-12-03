using Treesi.Application;
using Treesi.Domain;

namespace Treesi.Git;

public sealed partial class GitInspector : IWorktreeWriter
{
    // Adding checks a branch out into the new folder, and a new branch is a reference update.
    private static readonly string[] WorktreeAddHooks = ["post-checkout", "reference-transaction"];

    private static StringComparison PathComparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public Task AddWorktreeAsync(string repository, WorktreeAddition addition, CancellationToken cancellationToken = default) =>
        WithWorktreeScopeAsync(repository, WorktreeAddHooks, cancellationToken, async (root, worktrees) =>
        {
            var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(addition.Path));
            if (worktrees.Items.Any(item => Inside(path, item.Root)))
                throw new InspectionException("invalid_worktree_path", "Choose a folder outside every worktree of this repository.");
            if (File.Exists(path) || Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any())
                throw new InspectionException("worktree_path_exists", "Choose a new or empty folder for the worktree.");
            for (var parent = Path.GetDirectoryName(path); parent is not null; parent = Path.GetDirectoryName(parent))
                if (Directory.Exists(parent) && (File.GetAttributes(parent) & FileAttributes.ReparsePoint) != 0)
                    throw new InspectionException("unsupported_link", "Choose a folder that is not reached through a link.");

            var branch = addition.Branch;
            if (branch.StartsWith('-') || branch == "HEAD" ||
                (await _git.RunAsync(root, ["check-ref-format", "refs/heads/" + branch], cancellationToken)).ExitCode != 0)
                throw new InspectionException("invalid_branch", "Enter a valid local branch name.");
            var exists = (await _git.RunAsync(root, ["show-ref", "--verify", "--quiet", "refs/heads/" + branch], cancellationToken)).ExitCode == 0;
            if (addition.CreateBranch)
            {
                if (exists) throw new InspectionException("branch_exists", "A local branch with this name already exists. Choose it instead.");
                var head = await _git.RunAsync(root, ["rev-parse", "--verify", "--quiet", "HEAD^{commit}"], cancellationToken);
                if (head.ExitCode != 0) throw new InspectionException("unborn_head", "Create the first commit before adding a worktree with a new branch.");
                await WriteAsync(root, ["worktree", "add", "--no-track", "-b", branch, "--", path, head.Output.Trim()],
                    "Git could not add the worktree. Check the folder and the branch name.", cancellationToken);
            }
            else
            {
                if (!exists) throw new InspectionException("branch_unavailable", "This local branch is no longer available.");
                if (worktrees.Items.Any(item => item.Branch == "refs/heads/" + branch))
                    throw new InspectionException("branch_checked_out", "This branch is already checked out in another worktree.");
                await WriteAsync(root, ["worktree", "add", "--", path, branch],
                    "Git could not add the worktree. Check the folder and that the branch is not checked out elsewhere.", cancellationToken);
            }
            return true;
        });

    public Task RemoveWorktreeAsync(string repository, string worktree, CancellationToken cancellationToken = default) =>
        WithWorktreeScopeAsync(repository, [], cancellationToken, async (root, worktrees) =>
        {
            var item = Linked(worktrees, root, worktree, allowCurrent: false);
            if (item.IsLocked) throw new InspectionException("worktree_locked", "Unlock this worktree before removing it.");
            if (item.IsPrunable) throw new InspectionException("worktree_missing", "This worktree's folder is gone. Use Clean up to drop its record.");
            // Without --force, Git keeps a worktree with changes or untracked files and says so.
            await WriteAsync(root, ["worktree", "remove", "--", item.Root],
                "Git kept this worktree because it has changes or untracked files. Commit, stash or delete them first.", cancellationToken);
            return true;
        });

    public Task SetWorktreeLockAsync(string repository, string worktree, bool locked, CancellationToken cancellationToken = default) =>
        WithWorktreeScopeAsync(repository, [], cancellationToken, async (root, worktrees) =>
        {
            var item = Linked(worktrees, root, worktree, allowCurrent: true);
            if (item.IsLocked == locked) return true;
            await WriteAsync(root, ["worktree", locked ? "lock" : "unlock", "--", item.Root],
                locked ? "Git could not lock this worktree." : "Git could not unlock this worktree.", cancellationToken);
            return true;
        });

    public Task PruneWorktreesAsync(string repository, CancellationToken cancellationToken = default) =>
        WithWorktreeScopeAsync(repository, [], cancellationToken, async (root, _) =>
        {
            await WriteAsync(root, ["worktree", "prune"], "Git could not clean up the worktree records.", cancellationToken);
            return true;
        });

    // A linked worktree, never the main one, which holds the repository itself. Removal also refuses the worktree the
    // request comes from; locking it is fine.
    private static RepositoryWorktree Linked(RepositoryWorktrees worktrees, string root, string worktree, bool allowCurrent)
    {
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(worktree));
        var index = worktrees.Items.ToList().FindIndex(item => Same(item.Root, path));
        if (index < 0) throw new InspectionException("worktree_unavailable", "This worktree is no longer registered. Refresh the list.");
        if (index == 0 || worktrees.Items[index].IsBare) throw new InspectionException("main_worktree", "The main worktree holds the repository and cannot be changed here.");
        if (!allowCurrent && Same(worktrees.Items[index].Root, root)) throw new InspectionException("current_worktree", "Open another worktree of this repository to change this one.");
        return worktrees.Items[index];
    }

    private async Task<T> WithWorktreeScopeAsync<T>(string repository, string[] relevantHooks, CancellationToken token,
        Func<string, RepositoryWorktrees, Task<T>> action)
    {
        await _writeGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var snapshot = await OpenForHistoryAsync(repository, token).ConfigureAwait(false);
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(snapshot.Root));
            if (relevantHooks.Length > 0)
            {
                var hooks = (await RunAsync(root, ["rev-parse", "--path-format=absolute", "--git-path", "hooks"], token)).Output.TrimEnd('\r', '\n');
                if (relevantHooks.Any(name => Path.Exists(Path.Combine(hooks, name))))
                    throw new InspectionException("hooks_configured", "This repository has Git hooks for write operations. Use your configured Git client.");
            }
            return await action(root, await ReadWorktreesAsync(root, token).ConfigureAwait(false));
        }
        finally { _writeGate.Release(); }
    }

    private static bool Same(string left, string right) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)), PathComparison);

    // Whether path is folder itself or somewhere below it.
    private static bool Inside(string path, string folder) =>
        (Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)) + Path.DirectorySeparatorChar)
            .StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar, PathComparison);
}
