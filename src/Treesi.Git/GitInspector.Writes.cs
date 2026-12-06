using System.Security.Cryptography;
using System.Text;
using Treesi.Application;
using Treesi.Domain;

namespace Treesi.Git;

public sealed partial class GitInspector : IRepositoryWriter
{
    private readonly SemaphoreSlim _writeGate = new(1);
    private static readonly string[] IndexHooks = ["post-index-change"];
    private static readonly string[] CommitHooks =
        ["pre-commit", "prepare-commit-msg", "commit-msg", "post-commit", "post-index-change", "reference-transaction"];
    private static readonly string[] BranchCreateHooks = ["reference-transaction"];
    private static readonly string[] BranchSwitchHooks = ["post-checkout", "post-index-change", "reference-transaction"];

    public IndexActions DescribeIndexActions(FileChange file) => IsUnmerged(file) ? default : new(
        file.IsUntracked || file.WorkingTreeStatus != ".", !file.IsUntracked && file.IndexStatus != ".");

    public Task ChangeIndexAsync(RepositoryWriteTarget target, string path, IndexChange change, CancellationToken token) =>
        WithWriteScopeAsync(target, IndexHooks, token, async root =>
        {
            path = ValidateWritePath(root, path);
            var files = await ReadWorkingStatusAsync(root, token);
            var file = files.FirstOrDefault(item => item.Path == path);
            var actions = file is null ? default : DescribeIndexActions(file);
            if (file is not null && IsUnmerged(file))
                throw new InspectionException("unmerged_file", "Resolve this file in your configured Git client.");
            if (file is null || !(change == IndexChange.Stage ? actions.CanStage : actions.CanUnstage))
                throw new InspectionException("change_unavailable", "The selected file no longer has that change. Refresh and try again.");
            if (change == IndexChange.Stage)
                await WriteAsync(root, ["add", "-A", "--", path], "Git could not stage the selected file.", token);
            else
            {
                string[] paths = file.OriginalPath is { } original ? [path, ValidateWritePath(root, original)] : [path];
                string[] args = target.Revision is null ? ["update-index", "--force-remove", "--", .. paths] :
                    ["restore", "--staged", "--source=HEAD", "--", .. paths];
                await WriteAsync(root, args, "Git could not unstage the selected file.", token);
            }
            return true;
        });

    public Task<CommitDraft> ReadCommitDraftAsync(RepositoryWriteTarget target, CancellationToken token) =>
        WithWriteScopeAsync(target, CommitHooks, token, root => ReadStagedIndexAsync(root, token));

    public Task CommitAsync(RepositoryWriteTarget target, CommitDraft draft, string message, CommitAuthor? author, CancellationToken token) =>
        WithWriteScopeAsync(target, CommitHooks, token, async root =>
        {
            if (target.Branch is null) throw new InspectionException("detached_head", "Switch to a local branch before committing.");
            var current = await ReadStagedIndexAsync(root, token);
            if (current != draft)
                throw new InspectionException("index_changed", "The staging area changed. Review the staged files and reopen Commit.");
            var signing = await _git.RunAsync(root, ["config", "--type=bool", "--get", "commit.gpgSign"], token);
            if (signing.ExitCode == 0 && signing.Output.Trim() == "true")
                throw new InspectionException("signing_required", "This repository requires commit signing. Use your configured Git client.");
            var args = new List<string> { "-c", "user.useConfigOnly=true" };
            if (author is not null)
            {
                args.AddRange(["-c", "user.name=" + author.Name, "-c", "user.email=" + author.Email,
                    "-c", "author.name=" + author.Name, "-c", "author.email=" + author.Email,
                    "-c", "committer.name=" + author.Name, "-c", "committer.email=" + author.Email]);
            }
            args.AddRange(["commit", "--no-gpg-sign", "--no-status", "--cleanup=verbatim", "--file=-"]);
            await WriteAsync(root, args, "Git could not create the commit. Verify the author and email, then refresh before retrying.", token, message + "\n");
            return true;
        });

    public Task ChangeBranchAsync(RepositoryWriteTarget target, string name, BranchChange change, CancellationToken token) =>
        WithWriteScopeAsync(target, change == BranchChange.Create ? BranchCreateHooks : BranchSwitchHooks, token, async root =>
        {
            if (name.StartsWith('-') || name == "HEAD" ||
                (await _git.RunAsync(root, ["check-ref-format", "refs/heads/" + name], token)).ExitCode != 0)
                throw new InspectionException("invalid_branch", "Enter a valid local branch name.");
            if (change == BranchChange.Create)
            {
                if (target.Revision is null)
                    throw new InspectionException("unborn_head", "Create the first commit before creating another branch.");
                await WriteAsync(root, ["branch", "--no-track", "--", name, target.Revision],
                    "Git could not create this branch. Check whether it already exists.", token);
            }
            else
            {
                if ((await _git.RunAsync(root, ["show-ref", "--verify", "--quiet", "refs/heads/" + name], token)).ExitCode != 0)
                    throw new InspectionException("branch_unavailable", "This local branch is no longer available.");
                await WriteAsync(root, ["switch", "--no-guess", "--no-overwrite-ignore", "--no-recurse-submodules", "--", name],
                    "Git refused the branch switch. Check local changes and linked worktrees.", token);
            }
            return true;
        });

    // Which Git operation may be in progress during a write: none, a merge (Treesi's merge flow) or any merge, rebase,
    // cherry-pick or revert (resolving one of their conflicted files).
    private enum WriteOperationScope { None, Merge, Resolution }

    private Task<T> WithWriteScopeAsync<T>(RepositoryWriteTarget target, string[] relevantHooks, CancellationToken token, Func<string, Task<T>> action,
        WriteOperationScope scope = WriteOperationScope.None) =>
        WithWriteScopeAsync(target, relevantHooks, token, (root, _) => action(root), scope);

    // The action also receives the repository's Git directory, which the scope has already read.
    private async Task<T> WithWriteScopeAsync<T>(RepositoryWriteTarget target, string[] relevantHooks, CancellationToken token,
        Func<string, string, Task<T>> action, WriteOperationScope scope = WriteOperationScope.None)
    {
        await _writeGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var snapshot = await OpenForHistoryAsync(target.Root, token).ConfigureAwait(false);
            var root = VerifyWriteRoot(snapshot.Root, target);
            // These reads do not depend on one another, so Git answers them side by side; the checks below still run in the
            // same order and raise the same first error.
            var gitDirectoryRead = RunAsync(root, ["rev-parse", "--absolute-git-dir"], token);
            var hooksRead = RunAsync(root, ["rev-parse", "--path-format=absolute", "--git-path", "hooks"], token);
            var branchRead = _git.RunBytesAsync(root, ["symbolic-ref", "--quiet", "HEAD"], token);
            var revisionRead = _git.RunAsync(root, ["rev-parse", "--verify", "HEAD"], token);
            await Settled(gitDirectoryRead, hooksRead, branchRead, revisionRead).ConfigureAwait(false);
            var gitDirectory = (await gitDirectoryRead).Output.TrimEnd('\r', '\n');
            if (scope != WriteOperationScope.Resolution)
            {
                // Every marker counts on its own; Treesi's merge flow may ignore MERGE_HEAD and nothing else.
                var markers = await ReadOperationMarkersAsync(root, gitDirectory, every: true, token).ConfigureAwait(false);
                if (scope == WriteOperationScope.Merge) markers &= ~OperationMarkers.Merge;
                if (markers != OperationMarkers.None)
                    throw new InspectionException("operation_in_progress", "Finish or abort the Git operation before making changes here.");
            }

            var hooks = (await hooksRead).Output.TrimEnd('\r', '\n');
            if (relevantHooks.Any(name => Path.Exists(Path.Combine(hooks, name))))
                throw new InspectionException("hooks_configured", "This repository has Git hooks for write operations. Use your configured Git client.");

            VerifyWriteHead(await branchRead, await revisionRead, target);
            return await action(root, gitDirectory);
        }
        finally { _writeGate.Release(); }
    }

    private async Task VerifyWriteHeadAsync(string root, RepositoryWriteTarget target, CancellationToken token)
    {
        var branch = _git.RunBytesAsync(root, ["symbolic-ref", "--quiet", "HEAD"], token);
        var revision = _git.RunAsync(root, ["rev-parse", "--verify", "HEAD"], token);
        await Settled(branch, revision).ConfigureAwait(false);
        VerifyWriteHead(await branch, await revision, target);
    }

    // The checks a write scope makes before a read, without taking the write gate: the working tree, its configuration and
    // the checked-out branch and commit. One Git process names the root, the Git directory, HEAD's commit and its branch.
    private async Task<(string Root, string GitDirectory)> OpenReadScopeAsync(RepositoryWriteTarget target, CancellationToken token)
    {
        var directory = Path.GetFullPath(target.Root);
        if (!Directory.Exists(directory)) throw new InspectionException("path_not_found", "The selected path does not exist.");
        // The final `--` keeps a working file called HEAD from making the revision ambiguous; Git echoes it back.
        // The branch's name stays as Git's bytes, which need not be UTF-8; the rest must be.
        var (exitCode, output) = await _git.RunBytesAsync(directory,
            ["rev-parse", "--show-toplevel", "--absolute-git-dir", "HEAD", "--symbolic-full-name", "HEAD", "--"], token).ConfigureAwait(false);
        var lines = SplitBytes(output.AsSpan().TrimEnd("\r\n"u8).ToArray(), (byte)'\n').Select(line => line.AsSpan().TrimEnd((byte)'\r').ToArray()).ToArray();
        if (exitCode != 0 || lines.Length != 5 || lines[0].Length == 0 || !lines[4].AsSpan().SequenceEqual("--"u8))
        {
            // The full open names what is wrong with the folder; a folder that opens has an unborn or unreadable HEAD.
            await OpenForHistoryAsync(target.Root, token).ConfigureAwait(false);
            throw HeadChanged();
        }
        var root = VerifyWriteRoot(GitProcess.Decode(lines[0]), target);
        await CheckConfigurationAsync(root, token).ConfigureAwait(false);
        // A detached HEAD has no symbolic name and reads back as HEAD itself.
        VerifyWriteHead(lines[3].AsSpan().SequenceEqual("HEAD"u8) ? null : lines[3], GitProcess.Decode(lines[2]), target);
        return (root, GitProcess.Decode(lines[1]));
    }

    private static string VerifyWriteRoot(string discovered, RepositoryWriteTarget target)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(discovered));
        if (!string.Equals(root, Path.TrimEndingDirectorySeparator(Path.GetFullPath(target.Root)),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new InspectionException("repository_changed", "The selected working folder changed. Reopen it before writing.");
        return root;
    }

    private static void VerifyWriteHead((int ExitCode, byte[] Output) branch, GitResult revision, RepositoryWriteTarget target) =>
        VerifyWriteHead(branch.ExitCode == 0 ? branch.Output.AsSpan().TrimEnd("\r\n"u8).ToArray() : null,
            revision.ExitCode == 0 ? revision.Output.TrimEnd('\r', '\n') : null, target);

    // The branch is compared as the bytes Git printed, so two names that differ only in bytes that are not UTF-8 stay two
    // branches.
    private static void VerifyWriteHead(byte[]? branch, string? revision, RepositoryWriteTarget target)
    {
        var sameBranch = branch is null ? target.Branch is null : target.Branch is not null && GitRefName.Names(branch, target.Branch);
        if (!sameBranch || revision != target.Revision) throw HeadChanged();
    }

    private static InspectionException HeadChanged() =>
        new("repository_changed", "The checked-out revision changed. Refresh before trying again.");

    private async Task<CommitDraft> ReadStagedIndexAsync(string root, CancellationToken token)
    {
        var index = await RunAsync(root, ["--no-replace-objects", "diff", "--cached", "--raw", "--no-abbrev",
            "--no-renames", "--no-ext-diff", "--no-textconv", "-z"], token);
        return new CommitDraft(index.Output.Count(c => c == '\0') / 2, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(index.Output))));
    }

    private async Task WriteAsync(string root, IEnumerable<string> args, string failure, CancellationToken token, string? input = null)
    {
        var result = await _git.RunAsync(root, ["--no-replace-objects", "-c", "core.hooksPath=/dev/null",
            "-c", "submodule.recurse=false", .. args], token, input);
        if (result.ExitCode != 0) throw new InspectionException("git_write_failed", failure);
    }

    // A directory is refused unless the caller asks to tell one apart itself, as the conflict count does for a submodule.
    private static string ValidateWritePath(string root, string path, bool allowDirectory = false)
    {
        path = RevisionPath.Normalize(root, path);
        if (path.Split('/').Any(part => part.Equals(".git", StringComparison.OrdinalIgnoreCase) ||
            part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new InspectionException("invalid_path", "Choose a changed repository file.");
        var full = Path.GetFullPath(Path.Combine(root, path));
        RejectLinks(root, full);
        if (!allowDirectory && Directory.Exists(full)) throw new InspectionException("invalid_path", "Choose a file instead of a directory.");
        return path;
    }

    private static bool IsUnmerged(FileChange file) => file.IsConflicted || file.IndexStatus == "U" || file.WorkingTreeStatus == "U" ||
        (file.IndexStatus == file.WorkingTreeStatus && file.IndexStatus is "A" or "D");
}
