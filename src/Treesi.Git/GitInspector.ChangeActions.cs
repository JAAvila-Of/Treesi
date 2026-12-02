using Treesi.Application;
using Treesi.Domain;

namespace Treesi.Git;

public sealed partial class GitInspector : IRepositoryChangeActions
{
    private static readonly string[] StashHooks = ["post-index-change", "reference-transaction"];

    public Task ChangeBlockAsync(RepositoryWriteTarget target, FileDiff diff, int block, CancellationToken token) =>
        WithWriteScopeAsync(target, IndexHooks, token, async root =>
        {
            var path = ValidateWritePath(root, diff.Path);
            var changes = await ReadWorkingStatusAsync(root, token, path);
            var change = changes.SingleOrDefault(file => file.Path == path);
            if (change is null || IsUnmerged(change) || !File.Exists(Path.Combine(root, path)) ||
                change.IndexStatus is not ("." or "M") || change.WorkingTreeStatus is not ("." or "M"))
                throw new InspectionException("block_unavailable", "Stage or unstage this file as a whole.");
            var current = await DiffSnapshotCoreAsync(new(root, null, changes), path, diff.Comparison, diff.Options!, token);
            if (current.Patch != diff.Patch)
                throw new InspectionException("diff_changed", "The diff changed. Refresh and review the file before trying again.");

            var patch = ExtractTextBlock(current.Patch, block);
            string[] args = ["-c", "apply.ignoreWhitespace=no", "apply", "--cached", "--whitespace=nowarn"];
            if (diff.Comparison == Comparison.Staged) args = [.. args, "--reverse"];
            await WriteAsync(root, [.. args, "-"], "Git refused to update this block. Review the latest diff and try again.", token, patch);
            return true;
        });

    private static string ExtractTextBlock(string patch, int block)
    {
        // Keep Git's original line endings, quoted paths and end-of-file markers.
        var first = patch.IndexOf("\n@@ ", StringComparison.Ordinal);
        if (first < 0) throw new InspectionException("block_unavailable", "This diff has no editable text blocks.");
        var header = patch[..(first + 1)];
        var lines = header.Split('\n');
        if (lines.Length != 5 || !lines[0].StartsWith("diff --git ", StringComparison.Ordinal) ||
            !lines[1].StartsWith("index ", StringComparison.Ordinal) ||
            !(lines[1].EndsWith(" 100644", StringComparison.Ordinal) || lines[1].EndsWith(" 100755", StringComparison.Ordinal)) ||
            !lines[2].StartsWith("--- ", StringComparison.Ordinal) || !lines[3].StartsWith("+++ ", StringComparison.Ordinal))
            throw new InspectionException("block_unavailable", "Stage or unstage file mode changes and special files as a whole.");
        var start = first;
        for (var index = 0; index < block && start >= 0; index++)
            start = patch.IndexOf("\n@@ ", start + 1, StringComparison.Ordinal);
        if (start < 0) throw new InspectionException("block_unavailable", "This change block is no longer available.");
        var end = patch.IndexOf("\n@@ ", start + 1, StringComparison.Ordinal);
        return header + patch[(start + 1)..(end < 0 ? patch.Length : end + 1)];
    }

    public Task<IReadOnlyList<StashedChanges>> ReadStashesAsync(RepositoryWriteTarget target, CancellationToken token) =>
        WithWriteScopeAsync(target, [], token, root => ReadStashListAsync(root, token));

    public Task SaveStashAsync(RepositoryWriteTarget target, string message, CancellationToken token) =>
        WithWriteScopeAsync(target, StashHooks, token, async root =>
        {
            if (target.Revision is null) throw new InspectionException("unborn_head", "Create the first commit before saving a stash.");
            var files = await ReadWorkingStatusAsync(root, token, includeSubmodulePointerChanges: true);
            var tracked = files.Where(file => !file.IsUntracked).ToArray();
            if (tracked.Length == 0) throw new InspectionException("nothing_to_stash", "There are no tracked changes to stash.");
            foreach (var file in tracked)
            {
                if (IsUnmerged(file)) throw new InspectionException("unmerged_file", "Resolve conflicting files before saving a stash.");
                ValidateWritePath(root, file.Path);
                if (file.OriginalPath is { } original) ValidateWritePath(root, original);
            }
            string[] args = ["-c", "user.useConfigOnly=true", "stash", "push", "--no-include-untracked", "--no-keep-index"];
            if (message.Length > 0) args = [.. args, "--message", message];
            await WriteAsync(root, args, "Git could not save the stash. Check the worktree and Git identity.", token);
            return true;
        });

    public Task ApplyStashAsync(RepositoryWriteTarget target, string entryId, CancellationToken token) =>
        WithWriteScopeAsync(target, StashHooks, token, async root =>
        {
            var entries = await ReadStashListAsync(root, token);
            var entry = entries.FirstOrDefault(item => item.Id == entryId) ??
                throw new InspectionException("stash_unavailable", "This stash is no longer in the list. Reopen Stash.");
            if (entry.IncludesUntracked)
                throw new InspectionException("unsupported_stash", "This stash includes untracked files. Apply it in your configured Git client.");
            if (entry.BaseRevision != target.Revision)
                throw new InspectionException("stash_base_changed", "Check out the stash’s original commit before applying.");
            if ((await ReadWorkingStatusAsync(root, token, includeSubmodulePointerChanges: true)).Count != 0)
                throw new InspectionException("working_tree_dirty", "Save or move your local changes before applying the stash.");
            var drivers = await _git.RunAsync(root, ["config", "--get-regexp", "^merge\\..*\\.driver$"], token);
            if (drivers.ExitCode != 1)
                throw new InspectionException("unsafe_configuration", "This repository configures executable merge drivers. Apply in your configured Git client.");

            // Check both snapshots for paths that applying with --index could restore.
            foreach (var revision in new[] { entry.Id, entry.Id + "^2" })
            {
                var changed = await RunAsync(root, ["--no-replace-objects", "diff-tree", "-r", "--no-commit-id", "--no-renames",
                    "--name-status", "-z", entry.BaseRevision, revision], token);
                var fields = changed.Output.Split('\0');
                if (fields.Length % 2 != 1) throw new InspectionException("invalid_git_output", "Git returned an unsupported stash.");
                for (var index = 0; index + 1 < fields.Length; index += 2)
                {
                    var path = ValidateWritePath(root, fields[index + 1]);
                    if (fields[index] == "A" && Path.Exists(Path.Combine(root, path)))
                        throw new InspectionException("stash_path_exists", "A local file would overlap the stash. Move it before applying.");
                }
            }
            await VerifyWriteHeadAsync(root, target, token);
            await WriteAsync(root, ["stash", "apply", "--index", entry.Id],
                "Git could not apply the stash completely. The saved entry is still available. Review the working changes before retrying.", token);
            return true;
        });

    private async Task<IReadOnlyList<StashedChanges>> ReadStashListAsync(string root, CancellationToken token)
    {
        var result = await RunAsync(root, ["--no-replace-objects", "stash", "list", "-n", "100", "--format=%H%x00%P%x00%gs%x00"], token);
        var fields = result.Output.Split('\0');
        if (fields.Length % 3 != 1) throw new InspectionException("invalid_git_output", "Git returned an unsupported stash list.");
        var entries = new List<StashedChanges>();
        for (var index = 0; index + 2 < fields.Length; index += 3)
        {
            var id = fields[index].TrimStart('\n');
            var parents = fields[index + 1].Split(' ');
            if (!RevisionEndpoints.IsCommitId(id) || parents.Length is < 2 or > 3 || !parents.All(RevisionEndpoints.IsCommitId))
                continue;
            entries.Add(new(id, parents[0], new string(fields[index + 2].Where(character => !char.IsControl(character)).Take(240).ToArray()), parents.Length == 3));
        }
        return entries;
    }
}
