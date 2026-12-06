using System.Globalization;
using Treesi.Application;
using Treesi.Domain;

namespace Treesi.Git;

public sealed partial class GitInspector : IRecentChangesReader
{
    public async Task<RecentChangesCatalog> CatalogAsync(string repository, CancellationToken cancellationToken = default)
    {
        var worktrees = await ReadWorktreesAsync(repository, cancellationToken);
        // Branch names read as bytes: Git accepts a name that is not UTF-8, which must still read as the worktree's branch.
        var branchesRead = _git.RunBytesAsync(worktrees.Root, ["--no-replace-objects", "for-each-ref", "--count=501", "--sort=refname", "--format=%(refname)%00%(objectname)%00%(committerdate:iso-strict)%00", "refs/heads/"], cancellationToken);
        var trees = worktrees.Items.Where(tree => !tree.IsBare).OrderBy(tree => tree.Root == worktrees.Root ? 0 : 1).ToArray();
        var metadata = new (string? GitDirectory, string? CommonDirectory, bool Unavailable)[trees.Length];
        var worktreesRead = Parallel.ForEachAsync(Enumerable.Range(0, trees.Length), new ParallelOptions
        {
            MaxDegreeOfParallelism = 3,
            CancellationToken = cancellationToken,
        }, async (index, token) =>
        {
            var tree = trees[index];
            var unavailable = tree.IsPrunable || !Directory.Exists(tree.Root);
            if (!unavailable && index < 8)
            {
                try
                {
                    var paths = await RunAsync(tree.Root, ["rev-parse", "--path-format=absolute", "--git-dir", "--git-common-dir"], token);
                    var lines = paths.Output.TrimEnd('\r', '\n').Split('\n').Select(line => line.TrimEnd('\r')).ToArray();
                    if (lines.Length != 2 || lines.Any(line => !Path.IsPathFullyQualified(line))) throw InvalidRecentOutput();
                    metadata[index] = (lines[0], lines[1], false);
                    return;
                }
                catch (InspectionException) { unavailable = true; }
            }
            metadata[index] = (null, null, unavailable);
        });
        await Task.WhenAll(branchesRead, worktreesRead);
        var (exitCode, output) = await branchesRead;
        if (exitCode != 0) throw HistoricalReadFailed();
        var branches = new Dictionary<string, (string Id, DateTimeOffset? Time)>(StringComparer.Ordinal);
        var fields = SplitBytes(output, 0);
        if (fields.Count % 3 != 1) throw InvalidRecentOutput();
        for (var i = 0; i + 2 < fields.Count; i += 3)
        {
            var name = GitRefName.Read(fields[i].AsSpan().TrimStart((byte)'\n'));
            var id = GitProcess.Decode(fields[i + 1]);
            var date = GitProcess.Decode(fields[i + 2]);
            if (!name.StartsWith("refs/heads/", StringComparison.Ordinal) || name.Any(char.IsControl) || !RevisionEndpoints.IsCommitId(id)) throw InvalidRecentOutput();
            branches.Add(name, (id, DateTimeOffset.TryParse(date, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ? time : null));
        }
        var targets = new List<RecentChangeTarget>();
        for (var index = 0; index < trees.Length; index++)
        {
            var tree = trees[index];
            var (gitDirectory, commonDirectory, unavailable) = metadata[index];
            var time = tree.Branch is not null && branches.TryGetValue(tree.Branch, out var branch) ? branch.Time : null;
            targets.Add(new(tree.Root, tree.Branch, tree.Root, tree.CommitId, time, gitDirectory, commonDirectory, unavailable));
        }
        foreach (var pair in branches.Take(500).Where(pair => !targets.Any(target => target.Branch == pair.Key)))
            targets.Add(new(pair.Key, pair.Key, null, pair.Value.Id, pair.Value.Time));
        return new(worktrees.Root, targets, branches.Count > 500);
    }

    public async Task<RepositorySnapshot> ChangesAsync(RecentChangeTarget target, RepositorySnapshot? previous,
        RepositoryActivity? activity, CancellationToken cancellationToken = default)
    {
        if (target.WorktreeRoot is null || target.IsUnavailable) throw new InspectionException("worktree_unavailable", "This branch has no available working tree.");
        var root = await FindRevisionRootAsync(target.WorktreeRoot, cancellationToken);
        if (!string.Equals(Path.GetFullPath(root), Path.GetFullPath(target.WorktreeRoot), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new InspectionException("repository_changed", "The registered worktree changed location. Refresh the worktree list.");
        var paths = activity is { Metadata: false, Resync: false, Paths.Count: > 0 and <= 256 } && previous?.Root == root
            ? activity.Paths.Where(path => ValidRecentPath(path)).Distinct(StringComparer.Ordinal).Take(256).ToArray() : [];
        if (paths.Sum(path => path.Length + 1) > 16000 || paths.Any(path => Path.GetFileName(path) == ".gitignore")) paths = [];
        var args = new List<string> { "status", "--porcelain=v2", "-z", "--untracked-files=all", "--ignore-submodules=all" };
        if (paths.Length > 0) { args.Add("--"); args.AddRange(paths); }
        var output = await RunAsync(root, args, cancellationToken);
        // Only the files Git reported now are read again; retained files keep the counts they had.
        var changed = await CountConflictBlocksAsync(root, StatusParser.Parse(output.Output), cancellationToken);
        var kind = target.GitDirectory is { } directory ? await ReadOperationKindAsync(root, directory, cancellationToken) : RepositoryOperationKind.None;
        if (paths.Length == 0) return new(root, null, changed) { Operation = await OperationStateAsync(root, kind, changed.Count(file => file.IsConflicted), cancellationToken) };
        var retained = previous!.Files.Where(file => !paths.Any(path => Affects(path, file.Path) || file.OriginalPath is { } old && Affects(path, old)));
        var files = retained.Concat(changed).DistinctBy(file => file.Path, StringComparer.Ordinal).ToArray();
        return new(root, null, files) { Operation = await OperationStateAsync(root, kind, files.Count(file => file.IsConflicted), cancellationToken) };
    }
    private static bool ValidRecentPath(string path) => path.Length is > 0 and <= 4096 && !Path.IsPathRooted(path) && !path.Contains('\0') && !path.Split('/').Any(part => part is "." or ".." or ".git");
    private static bool Affects(string parent, string path) => path == parent || path.StartsWith(parent.TrimEnd('/') + "/", StringComparison.Ordinal);
    private static InspectionException InvalidRecentOutput() => new("invalid_git_output", "Git returned unsupported activity metadata.");
}
