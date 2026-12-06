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
            // A device path skips Windows' own path handling, so it would not mean what the checks below see.
            if (OperatingSystem.IsWindows() && (path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal)))
                throw new InspectionException("invalid_worktree_path", "Choose a folder path without a device prefix.");
            // Links above the folder are fine once resolved, as /var is on macOS: the checks and Git then see the same folder.
            var real = Reachable(() => RealPath(path));
            // Git would write through the link into its target, wherever that is. A dangling link counts too.
            if (Reachable(() => ReadLink(path)) is not null) throw new InspectionException("unsupported_link", "Choose a folder that is not itself a link.");
            path = real;
            if (worktrees.Items.Any(item => Inside(path, Registered(item.Root))))
                throw new InspectionException("invalid_worktree_path", "Choose a folder outside every worktree of this repository.");
            if (Reachable(() => File.Exists(path) || Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any()))
                throw new InspectionException("worktree_path_exists", "Choose a new or empty folder for the worktree.");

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
        // The request names a registered worktree, so it is resolved as leniently as Git's own records.
        var path = Registered(worktree);
        var index = worktrees.Items.ToList().FindIndex(item => Same(Registered(item.Root), path));
        if (index < 0) throw new InspectionException("worktree_unavailable", "This worktree is no longer registered. Refresh the list.");
        if (index == 0 || worktrees.Items[index].IsBare) throw new InspectionException("main_worktree", "The main worktree holds the repository and cannot be changed here.");
        if (!allowCurrent && Same(path, Registered(root))) throw new InspectionException("current_worktree", "Open another worktree of this repository to change this one.");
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

    // Both sides are already resolved, so a folder named through a link matches the path Git lists for it.
    private static bool Same(string left, string right) => string.Equals(left, right, PathComparison);

    // Whether path is folder itself or somewhere below it. Both sides are already resolved.
    private static bool Inside(string path, string folder) =>
        (path + Path.DirectorySeparatorChar).StartsWith(folder + Path.DirectorySeparatorChar, PathComparison);

    // A worktree Git has registered may live on a share that is offline or a drive that is not there now. Git already
    // spelled it canonically, so the unreachable part is kept as written and the other worktrees stay usable.
    private static string Registered(string root) => RealPath(root, tolerant: true);

    // The chosen folder must be reachable before Git is asked to write into it.
    private static T Reachable<T>(Func<T> read)
    {
        try { return read(); }
        catch (IOException)
        {
            throw new InspectionException("invalid_worktree_path", "This folder cannot be reached. Check that its drive or network share is available, or choose another folder.");
        }
    }

    // As many links in a row as Linux follows before it reports a loop.
    private const int MaxLinkHops = 40;

    // The full path with every link along it resolved from the root down, as Git prints it. A relative target counts from
    // the folder holding the link. The parts that do not exist yet, such as a new or a pruned worktree's folder, are kept
    // as written. Tolerant treats a part the system cannot reach, and everything after it, the same way; otherwise that
    // raises the system's IOException.
    internal static string RealPath(string path, bool tolerant = false)
    {
        var full = Path.GetFullPath(path);
        var real = Path.GetPathRoot(full)!;
        var pending = new Stack<string>();
        PushParts(pending, full[real.Length..]);
        var missing = false;
        for (var hops = 0; pending.TryPop(out var part);)
        {
            if (part == ".") continue;
            if (part == "..")
            {
                // Stepping back out of a missing folder can land on one that exists again, whose links still count.
                real = Path.GetDirectoryName(real) ?? real;
                missing = !Path.Exists(real);
                continue;
            }
            var next = Path.Join(real, part);
            string? target = null;
            if (!missing)
            {
                try
                {
                    target = LinkTarget(next);
                    if (target is null) missing = !Exists(next);
                }
                catch (IOException) when (tolerant) { missing = true; }
            }
            if (target is null)
            {
                real = next;
                continue;
            }
            if (++hops > MaxLinkHops) throw new InspectionException("unsupported_link", "A folder path goes through a loop of links.");
            // Windows joins a relative target to the link's folder as text, so a '..' in it never goes back through a link.
            if (OperatingSystem.IsWindows() || Path.IsPathRooted(target))
            {
                var absolute = OperatingSystem.IsWindows() ? Path.GetFullPath(target, real) : target;
                real = Path.GetPathRoot(absolute)!;
                target = absolute[real.Length..];
            }
            PushParts(pending, target);
        }
        return Path.TrimEndingDirectorySeparator(real);
    }

    // Whether a part that is not a link is there. Not being there, or sitting in a folder that may not be searched, is an
    // answer. Any other failure to look raises the system's IOException on every system: a name longer than the file system
    // allows, a share that is offline or a drive that is not ready. Unix reads no link for such a part and Path.Exists hides
    // the error, so only this read reports it there.
    private static bool Exists(string path)
    {
        try
        {
            File.GetAttributes(path);
            return true;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException) { return false; }
    }

    private static void PushParts(Stack<string> pending, string relative)
    {
        var parts = relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        for (var index = parts.Length - 1; index >= 0; index--) pending.Push(parts[index]);
    }

    // The target to follow, or null where there is none. On Windows a volume mounted in a folder has no drive path Git
    // would print, so that folder is kept as written.
    private static string? LinkTarget(string path)
    {
        var target = ReadLink(path);
        if (target is null || !OperatingSystem.IsWindows() || !target.StartsWith(@"\\?\", StringComparison.Ordinal)) return target;
        var device = target[4..];
        if (device.StartsWith(@"UNC\", StringComparison.OrdinalIgnoreCase)) return @"\\" + device[4..];
        return device.Length >= 3 && char.IsAsciiLetter(device[0]) && device[1] == ':' && device[2] == '\\' ? device : null;
    }

    // The target of a symbolic link or junction, even a gone one; null for anything else. Other reparse points, such as
    // cloud files, are plain folders. A link that cannot be read is refused: the system may still follow it.
    private static string? ReadLink(string path)
    {
        var info = new DirectoryInfo(path);
        try
        {
            if (info.LinkTarget is { } target) return target;
            // Windows answers null rather than an error for a link it may not read; resolving it raises the error.
            if (OperatingSystem.IsWindows() && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                info.ResolveLinkTarget(returnFinalTarget: false);
            return null;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return null; }
        catch (UnauthorizedAccessException) when (MayBeLink(path))
        {
            throw new InspectionException("unsupported_link", "A folder path goes through a link that cannot be read.");
        }
        catch (UnauthorizedAccessException) { return null; }
    }

    // Whether path is a reparse point, or might be one because even its attributes cannot be read.
    private static bool MayBeLink(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return true; }
    }
}
