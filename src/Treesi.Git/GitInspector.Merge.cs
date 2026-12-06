using System.Security.Cryptography;
using System.Text;
using Treesi.Application;
using Treesi.Domain;

namespace Treesi.Git;

public sealed partial class GitInspector : IRepositoryMerge
{
    private static readonly string[] MergeHooks = ["post-merge", "post-index-change", "reference-transaction"];
    private sealed record ConflictVersion(string Mode, string Blob);
    private sealed record ConflictState(ConflictFingerprint Fingerprint, RepositoryOperationKind Operation, ConflictVersion? Base,
        ConflictVersion Current, ConflictVersion Incoming);

    public Task<MergeDraft?> ReadMergeAsync(RepositoryWriteTarget target, CancellationToken token) =>
        WithWriteScopeAsync(target, [], token, root => ReadMergeDraftAsync(root, token), WriteOperationScope.Merge);

    public Task StartMergeAsync(RepositoryWriteTarget target, MergeSource source, CancellationToken token) =>
        WithWriteScopeAsync(target, MergeHooks, token, async root =>
        {
            var branch = "refs/heads/" + source.Name;
            if (branch == target.Branch || !await ValidRefAsync(root, branch, token))
                throw new InspectionException("invalid_merge_source", "Choose a different local branch.");
            if (await ResolveCommitAsync(root, branch, token) != source.Revision)
                throw new InspectionException("merge_source_changed", "The source branch changed. Refresh branches and review it again.");
            await EnsureSafeMergeAsync(root, token);
            if ((await ReadWorkingStatusAsync(root, token, includeSubmodulePointerChanges: true)).Count != 0)
                throw new InspectionException("working_tree_dirty", "Commit or stash your local changes before preparing a merge.");
            var result = await _git.RunAsync(root, ["--no-replace-objects", "-c", "core.hooksPath=/dev/null", "-c", "submodule.recurse=false",
                "-c", "rerere.enabled=false", "-c", "user.useConfigOnly=true", "merge", "--no-ff", "--no-commit",
                "--no-edit", "--no-autostash", "--no-overwrite-ignore", "--no-gpg-sign", "-m", $"Merge branch '{source.Name}'", "--", source.Revision], token);
            var incoming = await ReadMergeHeadAsync(root, token);
            if (incoming != source.Revision)
                throw result.ExitCode == 0
                    ? new InspectionException("already_integrated", "This branch is already included in the current branch.")
                    : new InspectionException("merge_failed", "Git could not prepare the merge. Check the branches, worktree and Git identity.");
            return true;
        });

    public Task<ConflictReview> ReadConflictAsync(RepositoryWriteTarget target, string path, DiffOptions options, CancellationToken token) =>
        WithWriteScopeAsync(target, [], token, async root =>
        {
            path = ValidateWritePath(root, path);
            var state = await ReadConflictStateAsync(root, path, token);
            var args = CreateDiffArguments(options);
            var patch = (await RunAsync(root, ["--no-replace-objects", .. args, state.Current.Blob, state.Incoming.Blob], token)).Output;
            var binary = patch.Contains("\nBinary files ", StringComparison.Ordinal);
            var diff = new FileDiff(path, Comparison.WorkingTree, patch, binary, PatchParser.Parse(patch), Options: options);
            return new ConflictReview(diff, state.Fingerprint);
        }, WriteOperationScope.Merge);

    public Task ResolveConflictAsync(RepositoryWriteTarget target, string path, ConflictFingerprint fingerprint, ConflictSide side, CancellationToken token) =>
        WithWriteScopeAsync(target, IndexHooks, token, async root =>
        {
            path = ValidateWritePath(root, path);
            var state = await ReadConflictStateAsync(root, path, token);
            if (state.Fingerprint != fingerprint) throw ConflictChanged();
            await WriteAsync(root, ["restore", side == ConflictSide.Current ? "--ours" : "--theirs", "--worktree", "--", path],
                "Git could not write the chosen version of the file.", token);
            var chosen = side == ConflictSide.Current ? state.Current : state.Incoming;
            await WriteAsync(root, ["update-index", "--add", "--cacheinfo", $"{chosen.Mode},{chosen.Blob},{path}"],
                "The version was written, but Git could not mark it resolved. Review the file before trying again.", token);
            return true;
        }, WriteOperationScope.Resolution);

    public Task CommitMergeAsync(RepositoryWriteTarget target, MergeDraft draft, CancellationToken token) =>
        WithWriteScopeAsync(target, CommitHooks, token, async root =>
        {
            var current = await VerifyMergeDraftAsync(root, draft, token);
            if (current.ConflictCount > 0) throw new InspectionException("unresolved_conflicts", "Resolve every conflict before creating the merge commit.");
            var signing = await _git.RunAsync(root, ["config", "--type=bool", "--get", "commit.gpgSign"], token);
            if (signing.ExitCode == 0 && signing.Output.Trim() == "true")
                throw new InspectionException("signing_required", "This repository requires commit signing. Finish the merge in your configured Git client.");
            await WriteAsync(root, ["-c", "user.useConfigOnly=true", "commit", "--no-edit", "--no-gpg-sign"],
                "Git could not create the merge commit. Verify the Git identity and review the staged changes.", token);
            return true;
        }, WriteOperationScope.Merge);

    public Task AbortMergeAsync(RepositoryWriteTarget target, MergeDraft draft, CancellationToken token) =>
        WithWriteScopeAsync(target, MergeHooks, token, async root =>
        {
            await VerifyMergeDraftAsync(root, draft, token);
            await EnsureSafeMergeAsync(root, token);
            var autostash = await _git.RunAsync(root, ["rev-parse", "--verify", "--quiet", "MERGE_AUTOSTASH"], token);
            if (autostash.ExitCode != 1)
                throw new InspectionException("merge_autostash", "This merge uses an autostash. Abort it in your configured Git client.");
            if ((await ReadWorkingStatusAsync(root, token, includeSubmodulePointerChanges: true))
                .Any(file => !IsUnmerged(file) && !file.IsUntracked && file.WorkingTreeStatus != "."))
                throw new InspectionException("working_tree_dirty", "Move unstaged edits outside of conflicted files before aborting this merge.");
            await WriteAsync(root, ["-c", "rerere.enabled=false", "merge", "--abort"],
                "Git could not abort the merge. Review the current files before retrying.", token);
            return true;
        }, WriteOperationScope.Merge);

    private async Task<MergeDraft> VerifyMergeDraftAsync(string root, MergeDraft draft, CancellationToken token)
    {
        var current = await ReadMergeDraftAsync(root, token);
        if (current != draft)
            throw new InspectionException("merge_changed", "The merge or staging area changed. Reopen Merge to review the current state.");
        return current;
    }

    private async Task<MergeDraft?> ReadMergeDraftAsync(string root, CancellationToken token)
    {
        var incoming = await ReadMergeHeadAsync(root, token);
        if (incoming is null) return null;
        var index = await ReadStagedIndexAsync(root, token);
        var conflicts = await RunAsync(root, ["ls-files", "-u", "-z"], token);
        var paths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in conflicts.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var tab = entry.IndexOf('\t');
            if (tab < 0) throw new InspectionException("invalid_git_output", "Git returned an unsupported conflict entry.");
            paths.Add(entry[(tab + 1)..]);
        }
        return new(incoming, index, paths.Count, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(conflicts.Output))));
    }

    private Task<string?> ReadMergeHeadAsync(string root, CancellationToken token) => ReadOperationHeadAsync(root, "MERGE_HEAD", token);

    // The commit an operation's head names (MERGE_HEAD, REBASE_HEAD, CHERRY_PICK_HEAD or REVERT_HEAD), or null when it is
    // absent. A file naming several commits or anything else is unsupported. Except for MERGE_HEAD, a reftable repository
    // keeps the head in its ref store rather than in a file.
    private async Task<string?> ReadOperationHeadAsync(string root, string name, CancellationToken token, string? gitDirectory = null)
    {
        gitDirectory ??= (await RunAsync(root, ["rev-parse", "--absolute-git-dir"], token)).Output.TrimEnd('\r', '\n');
        if (name != "MERGE_HEAD" && UsesRefStore(gitDirectory))
            return await ReadRefStoreHeadAsync(root, name, token) is not { } stored ? null
                : RevisionEndpoints.IsCommitId(stored) ? stored
                : throw new InspectionException("unsupported_merge", "This operation has unsupported metadata. Use your configured Git client.");
        // The head sits in the working tree's own Git directory. Git's absolute --git-path resolves links, which would
        // leave the check below looking at the link's target instead of the link.
        var path = Path.Combine(gitDirectory, name);
        if (!File.Exists(path)) return null;
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InspectionException("unsupported_merge", "This merge has unsupported metadata. Use your configured Git client.");
        using var stream = File.OpenRead(path);
        var buffer = new byte[67];
        var size = await stream.ReadAtLeastAsync(buffer, buffer.Length, false, token);
        if (size == buffer.Length)
            throw new InspectionException("unsupported_merge", "This merge has multiple parents or unsupported metadata. Use your configured Git client.");
        var head = Encoding.ASCII.GetString(buffer, 0, size).Trim();
        if (!RevisionEndpoints.IsCommitId(head))
            throw new InspectionException("unsupported_merge", "This merge has unsupported metadata. Use your configured Git client.");
        return head;
    }

    private async Task<ConflictState> ReadConflictStateAsync(string root, string path, CancellationToken token) =>
        await ReadConflictEntriesAsync(root, path, token) ??
            throw new InspectionException("unsupported_conflict", "This conflict has a missing side or special file type. Resolve it in your configured Git client.");

    // The file's unmerged entries and working bytes, or null when a side is missing or not a regular file, or when the
    // operation does not name its incoming commit. The base keeps whatever mode it has; it is absent when both sides added
    // the file.
    private async Task<ConflictState?> ReadConflictEntriesAsync(string root, string path, CancellationToken token, string? gitDirectory = null)
    {
        gitDirectory ??= (await RunAsync(root, ["rev-parse", "--absolute-git-dir"], token)).Output.TrimEnd('\r', '\n');
        var operation = await ReadConflictOperationAsync(root, gitDirectory, token);
        // The operation's head, the index entries and the working file's hash are independent reads, so Git answers them
        // side by side; they are still judged in this order.
        var headRead = ReadIncomingHeadAsync(root, operation, gitDirectory, token);
        var entriesRead = RunAsync(root, ["ls-files", "-u", "-z", "--", path], token);
        // A link in the working tree is only hashed once the entries are known to be regular files: it may point at a
        // device or a pipe that would keep Git reading.
        var full = Path.Combine(root, path);
        var workingRead = File.Exists(full) && !IsLink(full) ? RunAsync(root, ["hash-object", "--no-filters", "--", path], token) : null;
        await Settled(workingRead is null ? [headRead, entriesRead] : [headRead, entriesRead, workingRead]);
        if (await headRead is not { } head) return null;
        var entries = await entriesRead;
        var (@base, current, incoming) = ParseConflictVersions(path, entries.Output);
        if (current is null || incoming is null || !File.Exists(full)) return null;
        var working = (await (workingRead ?? RunAsync(root, ["hash-object", "--no-filters", "--", path], token))).Output.Trim();
        return new(new ConflictFingerprint(head, entries.Output, working), operation, @base, current, incoming);
    }

    // The operation whose conflicts are being resolved.
    private async Task<RepositoryOperationKind> ReadConflictOperationAsync(string root, string gitDirectory, CancellationToken token) =>
        await ReadOperationKindAsync(root, gitDirectory, token) switch
        {
            RepositoryOperationKind.None => throw new InspectionException("merge_changed", "There is no active merge, rebase, cherry-pick or revert to resolve."),
            var kind => kind
        };

    // The commit the operation brings in, or null when a rebase, cherry-pick or revert does not name one usable.
    private async Task<string?> ReadIncomingHeadAsync(string root, RepositoryOperationKind operation, string gitDirectory, CancellationToken token)
    {
        var name = operation switch
        {
            RepositoryOperationKind.Merge => "MERGE_HEAD",
            RepositoryOperationKind.Rebase => "REBASE_HEAD",
            RepositoryOperationKind.CherryPick => "CHERRY_PICK_HEAD",
            _ => "REVERT_HEAD"
        };
        string? head;
        try { head = await ReadOperationHeadAsync(root, name, token, gitDirectory); }
        catch (InspectionException error) when (error.Code == "unsupported_merge" && operation != RepositoryOperationKind.Merge) { head = null; }
        if (head is null && operation == RepositoryOperationKind.Merge) throw new InspectionException("merge_changed", "There is no active merge to resolve.");
        // An am-based rebase can stop without REBASE_HEAD; without an incoming commit there is nothing to fingerprint.
        return head;
    }

    // A file's versions among `ls-files -u -z` records. The base keeps whatever mode it has; the current and incoming sides
    // count only as regular files.
    private static (ConflictVersion? Base, ConflictVersion? Current, ConflictVersion? Incoming) ParseConflictVersions(string path, string entries)
    {
        ConflictVersion? @base = null, current = null, incoming = null;
        foreach (var entry in entries.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var tab = entry.IndexOf('\t');
            if (tab < 0 || entry[(tab + 1)..] != path) continue;
            var fields = entry[..tab].Split(' ');
            if (fields.Length != 3 || !RevisionEndpoints.IsCommitId(fields[1])) continue;
            if (fields[2] == "1") @base = new(fields[0], fields[1]);
            if (!IsRegularFile(fields[0])) continue;
            if (fields[2] == "2") current = new(fields[0], fields[1]);
            if (fields[2] == "3") incoming = new(fields[0], fields[1]);
        }
        return (@base, current, incoming);
    }

    private static bool IsRegularFile(string mode) => mode is "100644" or "100755";

    private static bool IsLink(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return true; }
    }

    /// <summary>
    /// Waits until every task has finished, whatever its outcome. Reads started side by side are then judged one by one,
    /// awaiting each again, so the first error in the original order is the one raised and no failure goes unobserved.
    /// </summary>
    private static async Task Settled(params Task[] tasks)
    {
        try { await Task.WhenAll(tasks).ConfigureAwait(false); }
#pragma warning disable CA1031 // Each task's own outcome is raised by the caller when it awaits that task.
        catch (Exception) { }
#pragma warning restore CA1031
    }

    private static InspectionException ConflictChanged() =>
        new("conflict_changed", "The conflict or working file changed. Refresh and review the file before resolving it.");

    private async Task EnsureSafeMergeAsync(string root, CancellationToken token)
    {
        var settings = await _git.RunAsync(root, ["config", "--get-regexp", "^branch\\..*\\.mergeoptions$|^merge\\..*\\.driver$"], token);
        var signing = await _git.RunAsync(root, ["config", "--type=bool", "--get", "merge.verifySignatures"], token);
        if (settings.ExitCode != 1 || (signing.ExitCode != 1 && (signing.ExitCode != 0 || signing.Output.Trim() != "false")))
            throw new InspectionException("custom_merge_configuration", "This repository uses custom merge settings or signature verification. Use your configured Git client.");
    }
}
