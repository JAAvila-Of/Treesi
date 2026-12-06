using System.Text;
using Treesi.Application;
using Treesi.Domain;

namespace Treesi.Git;

public sealed partial class GitInspector(string gitExecutable = "git", TimeSpan? commandTimeout = null, GitLineEndings? lineEndings = null) : IRepositoryReader, IRevisionReader
{
    private readonly GitProcess _git = new(gitExecutable, commandTimeout ?? TimeSpan.FromSeconds(15), lineEndings?.WriteBaseline());
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public Task<RepositorySnapshot> InspectAsync(string path, CancellationToken cancellationToken = default) =>
        Task.Run(() => InspectCoreAsync(path, readWorkingStatus: true, cancellationToken), cancellationToken);

    public Task<RepositorySnapshot> OpenForHistoryAsync(string path, CancellationToken cancellationToken = default) =>
        Task.Run(() => InspectCoreAsync(path, readWorkingStatus: false, cancellationToken), cancellationToken);

    private async Task<RepositorySnapshot> InspectCoreAsync(string path, bool readWorkingStatus, CancellationToken cancellationToken)
    {
        var fullPath = Path.GetFullPath(path);
        var isFile = File.Exists(fullPath);
        var directory = isFile ? Path.GetDirectoryName(fullPath)! : fullPath;
        if (!Directory.Exists(directory)) throw new InspectionException("path_not_found", "The selected path does not exist.");
        var rootResult = await RunAsync(directory, ["rev-parse", "--show-toplevel", "--absolute-git-dir"], cancellationToken);
        var rootLines = rootResult.Output.TrimEnd('\r', '\n').Split('\n').Select(line => line.TrimEnd('\r')).ToArray();
        var root = rootLines[0];
        if (root.Length == 0 || rootLines.Length < 2) throw new InspectionException("not_repository", "Open a Git working tree or a file inside one.");
        await CheckConfigurationAsync(root, cancellationToken);
        string? selectedPath = null;
        if (isFile)
        {
            // Git resolves aliases such as macOS /var -> /private/var when discovering the working tree.
            // Ask Git for the prefix in the original directory rather than mixing physical and logical paths.
            var prefix = await RunAsync(directory, ["rev-parse", "--show-prefix"], cancellationToken);
            selectedPath = prefix.Output.TrimEnd('\r', '\n') + Path.GetFileName(fullPath);
        }
        var files = readWorkingStatus ? await CountConflictBlocksAsync(root, await ReadWorkingStatusAsync(root, cancellationToken), cancellationToken) : [];
        var kind = await ReadOperationKindAsync(root, rootLines[1], cancellationToken);
        var operation = await OperationStateAsync(root, kind, files.Count(file => file.IsConflicted), cancellationToken);
        return new RepositorySnapshot(root, selectedPath, files) { Operation = operation };
    }

    public async Task<RepositoryOperationState> ReadOperationAsync(string root, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(root) || root.Contains('\0')) throw new InspectionException("invalid_path", "A non-empty path without NUL characters is required.");
        var directory = Path.GetFullPath(root);
        if (!Directory.Exists(directory)) throw new InspectionException("path_not_found", "The selected path does not exist.");
        var paths = (await RunAsync(directory, ["rev-parse", "--show-toplevel", "--absolute-git-dir"], cancellationToken)).Output
            .TrimEnd('\r', '\n').Split('\n').Select(line => line.TrimEnd('\r')).ToArray();
        if (paths.Length != 2 || paths[0].Length == 0) throw new InspectionException("not_repository", "Open a Git working tree or a file inside one.");
        // Index-only read, run from the top level so the count is repository-wide. Unlike a worktree diff it cannot run configured
        // content filters. Records are "<mode> <object> <stage>\t<path>".
        var unmerged = await RunAsync(paths[0], ["ls-files", "-u", "-z"], cancellationToken);
        var conflicts = unmerged.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries).Select(record =>
        {
            var tab = record.IndexOf('\t');
            return tab < 0 ? throw new InspectionException("invalid_git_output", "Git returned unsupported conflict metadata.") : record[(tab + 1)..];
        }).Distinct(StringComparer.Ordinal).Count();
        return await OperationStateAsync(paths[0], await ReadOperationKindAsync(paths[0], paths[1], cancellationToken), conflicts, cancellationToken);
    }

    // Rebase, cherry-pick and revert go on in Git once their conflicts are resolved; a merge is completed from Treesi. Whether
    // the operation stopped on conflicts comes from the hint Git leaves in MERGE_MSG, which outlives the conflicts themselves.
    private async Task<RepositoryOperationState> OperationStateAsync(string root, RepositoryOperationKind kind, int conflicts, CancellationToken token) =>
        new(kind, conflicts)
        {
            ContinueCommand = kind switch
            {
                RepositoryOperationKind.Rebase => "git rebase --continue",
                RepositoryOperationKind.CherryPick => "git cherry-pick --continue",
                RepositoryOperationKind.Revert => "git revert --continue",
                _ => null
            },
            HadConflicts = kind == RepositoryOperationKind.None ? null : OperationMessages.HadConflicts(await ReadMergeMessageAsync(root, token))
        };

    // MERGE_MSG as text, or null when it is absent, a link or unreadable. Only its first 64 KiB are read.
    private async Task<string?> ReadMergeMessageAsync(string root, CancellationToken token)
    {
        var path = await MergeMessagePathAsync(root, token);
        try
        {
            if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return null;
            await using var stream = File.OpenRead(path);
            var buffer = new byte[64 * 1024];
            var size = await stream.ReadAtLeastAsync(buffer, buffer.Length, false, token);
            // Only searched for Git's hint, never shown, so invalid bytes need not reject the whole message.
            return Encoding.UTF8.GetString(buffer, 0, size);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    // Where MERGE_MSG sits: in the working tree's own Git directory, a linked worktree's included. Git's absolute --git-path
    // resolves links all the way, the file's own included, which would hide a link in its place, so only the directory comes
    // from Git.
    private async Task<string> MergeMessagePathAsync(string root, CancellationToken token) =>
        Path.Combine((await RunAsync(root, ["rev-parse", "--absolute-git-dir"], token)).Output.TrimEnd('\r', '\n'), "MERGE_MSG");

    // Each operation's own marker in a working tree's Git directory. REBASE_HEAD is not one: Git leaves it behind once a
    // rebase has finished.
    [Flags]
    private enum OperationMarkers { None = 0, Rebase = 1, Merge = 2, CherryPick = 4, Revert = 8, Sequencer = 16 }

    // The operation in progress in a working tree, from the first marker in this order.
    private async Task<RepositoryOperationKind> ReadOperationKindAsync(string root, string gitDirectory, CancellationToken token) =>
        await ReadOperationMarkersAsync(root, gitDirectory, every: false, token) switch
        {
            var markers when markers.HasFlag(OperationMarkers.Rebase) => RepositoryOperationKind.Rebase,
            var markers when markers.HasFlag(OperationMarkers.Merge) => RepositoryOperationKind.Merge,
            var markers when markers.HasFlag(OperationMarkers.CherryPick) => RepositoryOperationKind.CherryPick,
            var markers when markers.HasFlag(OperationMarkers.Revert) => RepositoryOperationKind.Revert,
            _ => RepositoryOperationKind.None
        };

    // MERGE_HEAD is always a file, but in a reftable repository (Git 2.45 and later) CHERRY_PICK_HEAD, REVERT_HEAD and
    // REBASE_HEAD live in the ref store. A linked worktree keeps its own refs in its Git directory's reftable folder, so that
    // folder tells for both. The kind needs only the first marker found; a write guard asks for every one.
    private async Task<OperationMarkers> ReadOperationMarkersAsync(string root, string gitDirectory, bool every, CancellationToken token)
    {
        var markers = OperationMarkers.None;
        if (Path.Exists(Path.Combine(gitDirectory, "rebase-merge")) || Path.Exists(Path.Combine(gitDirectory, "rebase-apply"))) markers |= OperationMarkers.Rebase;
        if (Path.Exists(Path.Combine(gitDirectory, "MERGE_HEAD"))) markers |= OperationMarkers.Merge;
        if (Path.Exists(Path.Combine(gitDirectory, "CHERRY_PICK_HEAD"))) markers |= OperationMarkers.CherryPick;
        if (Path.Exists(Path.Combine(gitDirectory, "REVERT_HEAD"))) markers |= OperationMarkers.Revert;
        if (Path.Exists(Path.Combine(gitDirectory, "sequencer"))) markers |= OperationMarkers.Sequencer;
        if (!UsesRefStore(gitDirectory) || (!every && (markers & (OperationMarkers.Rebase | OperationMarkers.Merge)) != 0)) return markers;
        var cherryPick = HasRefStoreHeadAsync(root, "CHERRY_PICK_HEAD", token);
        var revert = HasRefStoreHeadAsync(root, "REVERT_HEAD", token);
        await Settled(cherryPick, revert);
        if (await cherryPick) markers |= OperationMarkers.CherryPick;
        if (await revert) markers |= OperationMarkers.Revert;
        return markers;
    }

    private static bool UsesRefStore(string gitDirectory) => Directory.Exists(Path.Combine(gitDirectory, "reftable"));

    // Whether the ref store holds exactly this root ref. show-ref --verify takes the full name only, so a branch or tag that
    // happens to be called CHERRY_PICK_HEAD is never mistaken for the operation's head, as rev-parse's name lookup would.
    // Root refs such as CHERRY_PICK_HEAD are accepted since Git 2.44.0 ("git show-ref --verify" did not show things like
    // "CHERRY_PICK_HEAD", which has been corrected: Documentation/RelNotes/2.44.0.txt, commit 1dbe401563 "show-ref
    // --verify: accept pseudorefs"), and a reftable repository needs Git 2.45 or later, so every Git that writes one has it.
    // Quiet, it exits 0 when the ref exists, 1 when it does not, and with any other code when Git fails.
    private async Task<bool> HasRefStoreHeadAsync(string root, string name, CancellationToken token) =>
        (await _git.RunAsync(root, ["show-ref", "--verify", "--quiet", name], token)).ExitCode switch
        {
            0 => true,
            1 => false,
            _ => throw OperationUnreadable()
        };

    // The object an operation head in the ref store names, or null when it is absent. One read prints the id; it fails alike
    // (exit 128) for a missing ref and a Git failure, so only a failed read is followed by the quiet check that tells them apart.
    private async Task<string?> ReadRefStoreHeadAsync(string root, string name, CancellationToken token)
    {
        var result = await _git.RunAsync(root, ["show-ref", "--verify", "--hash", name], token);
        if (result.ExitCode == 0) return result.Output.Trim();
        // A ref that exists although it could not be read is a failure, not an absence.
        return await HasRefStoreHeadAsync(root, name, token) ? throw OperationUnreadable() : null;
    }

    private static InspectionException OperationUnreadable() =>
        new("git_failed", "Git could not read the operation in progress. Check that the repository is accessible.");

    public async Task<FileDiff> DiffAsync(string repository, string path, Comparison comparison,
        CancellationToken cancellationToken = default, DiffOptions? options = null)
    {
        if (comparison is not (Comparison.WorkingTree or Comparison.Staged or Comparison.Head)) throw new InspectionException("invalid_comparison", "Use the revision port to compare commits.");
        options ??= DiffOptions.Default;
        options.Validate();
        var snapshot = await OpenForHistoryAsync(repository, cancellationToken).ConfigureAwait(false);
        return await DiffSnapshotCoreAsync(snapshot, path, comparison, options, cancellationToken, refreshSelectedPath: true);
    }

    public Task<FileDiff> DiffAsync(RepositorySnapshot snapshot, string path, Comparison comparison, DiffOptions options, CancellationToken cancellationToken = default) =>
        Task.Run(() => DiffVerifiedSnapshotAsync(snapshot, path, comparison, options, cancellationToken), cancellationToken);

    private async Task<FileDiff> DiffVerifiedSnapshotAsync(RepositorySnapshot snapshot, string path, Comparison comparison, DiffOptions options, CancellationToken cancellationToken)
    {
        options.Validate();
        if (comparison is not (Comparison.WorkingTree or Comparison.Staged or Comparison.Head)) throw new InspectionException("invalid_comparison", "Choose a working-tree comparison.");
        var verified = await FindRevisionRootAsync(snapshot.Root, cancellationToken);
        if (!string.Equals(Path.GetFullPath(verified), Path.GetFullPath(snapshot.Root), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new InspectionException("repository_changed", "The working tree changed location. Refresh before inspecting it.");
        return await DiffSnapshotCoreAsync(snapshot, path, comparison, options, cancellationToken);
    }

    private async Task<FileDiff> DiffSnapshotCoreAsync(RepositorySnapshot snapshot, string path, Comparison comparison, DiffOptions options,
        CancellationToken cancellationToken, bool refreshSelectedPath = false)
    {
        var root = Path.GetFullPath(snapshot.Root);
        if (Path.IsPathRooted(path) || string.IsNullOrEmpty(path))
            throw new InspectionException("invalid_path", "Select a repository-relative file path.");
        var fullPath = Path.GetFullPath(Path.Combine(root, path));
        var relative = Path.GetRelativePath(root, fullPath);
        if (relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) || Path.IsPathRooted(relative))
            throw new InspectionException("invalid_path", "The file must be inside the repository.");
        var gitPath = relative.Replace('\\', '/');
        RejectLinks(root, fullPath);
        if (Directory.Exists(fullPath))
            throw new InspectionException("invalid_path", "Select a file rather than a directory for this comparison.");
        var changes = refreshSelectedPath ? await ReadWorkingStatusAsync(root, cancellationToken, gitPath) : snapshot.Files;
        var change = changes.FirstOrDefault(file => file.Path == gitPath);
        if (!File.Exists(fullPath) && change is null)
            throw new InspectionException("path_not_found", "The selected file does not exist and has no recorded change.");
        if (comparison == Comparison.Head)
        {
            var head = await _git.RunAsync(root, ["rev-parse", "--verify", "HEAD"], cancellationToken);
            if (head.ExitCode != 0) throw new InspectionException("unborn_head", "There is no HEAD commit yet. Use working or staged comparison.");
        }
        if (change?.IsUntracked == true)
        {
            if (comparison == Comparison.Staged) return new FileDiff(gitPath, comparison, "", false, [], Options: options);
            return (await ReadUntrackedAsync(fullPath, gitPath, comparison, cancellationToken)) with { Options = options };
        }
        var args = CreateDiffArguments(options);
        if (comparison == Comparison.Staged) args.Add("--cached");
        if (comparison == Comparison.Head)
        {
            args.Add("HEAD");
        }
        args.Add("--");
        args.Add(gitPath);
        var result = await RunAsync(root, args, cancellationToken);
        var binary = result.Output.Contains("\nBinary files ", StringComparison.Ordinal);
        return new FileDiff(gitPath, comparison, result.Output, binary, PatchParser.Parse(result.Output), Options: options);
    }

    private async Task<IReadOnlyList<FileChange>> ReadWorkingStatusAsync(string root, CancellationToken token, string? path = null,
        bool includeSubmodulePointerChanges = false)
    {
        string[] args = ["status", "--porcelain=v2", "-z", "--untracked-files=all",
            includeSubmodulePointerChanges ? "--ignore-submodules=dirty" : "--ignore-submodules=all"];
        var result = await RunAsync(root, path is null ? args : [.. args, "--", path], token);
        return StatusParser.Parse(result.Output);
    }

    private static List<string> CreateDiffArguments(DiffOptions options)
    {
        var args = new List<string> { "diff", "--no-ext-diff", "--no-textconv", "--no-color", "--no-renames", "--ignore-submodules=all",
            "--src-prefix=a/", "--dst-prefix=b/",
            "--inter-hunk-context=0", "--output-indicator-new=+", "--output-indicator-old=-", "--output-indicator-context= ",
            // More lines than any patch can return within the byte limit, without overflowing Git's hunk arithmetic.
            "--unified=" + (options.FullContext ? GitProcess.OutputLimit : options.ContextLines).ToString(System.Globalization.CultureInfo.InvariantCulture) };
        var flag = options.Whitespace switch
        {
            WhitespaceMode.IgnoreTrailingSpace => "--ignore-space-at-eol",
            WhitespaceMode.IgnoreSpaceChange => "--ignore-space-change",
            WhitespaceMode.IgnoreAllSpace => "--ignore-all-space",
            _ => null
        };
        if (flag is not null) args.Add(flag);
        return args;
    }

    private async Task CheckConfigurationAsync(string root, CancellationToken token)
    {
        var config = await RunAsync(root, ["config", "--includes", "--null", "--list"], token);
        foreach (var item in config.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = item.IndexOf('\n');
            var key = separator < 0 ? item : item[..separator];
            var value = separator < 0 ? "" : item[(separator + 1)..];
            if (key.StartsWith("filter.", StringComparison.OrdinalIgnoreCase) && value.Length > 0 &&
                (key.EndsWith(".clean", StringComparison.OrdinalIgnoreCase) || key.EndsWith(".smudge", StringComparison.OrdinalIgnoreCase) || key.EndsWith(".process", StringComparison.OrdinalIgnoreCase)))
                throw new InspectionException("unsafe_configuration", "This repository configures executable content filters. Restricted inspection does not run them.");
        }
    }

    private async Task<GitResult> RunAsync(string root, IEnumerable<string> args, CancellationToken token)
    {
        var result = await _git.RunAsync(root, args, token);
        if (result.ExitCode != 0)
            throw new InspectionException("git_failed", "Git could not complete this inspection. Check that the path is a trusted, accessible Git working tree.");
        return result;
    }

    private static void RejectLinks(string root, string path)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        for (var current = path; current is not null; current = Path.GetDirectoryName(current))
        {
            if (string.Equals(current, root, comparison)) return;
            if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new InspectionException("unsupported_link", "Link traversal is not supported by restricted file inspection.");
        }
        throw new InspectionException("invalid_path", "The file must be inside the repository.");
    }

    private static async Task<FileDiff> ReadUntrackedAsync(string fullPath, string path, Comparison comparison, CancellationToken token)
    {
        await using var input = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 8192, true);
        if (input.Length > TextPreview.ByteLimit)
            throw new InspectionException("output_limit", "This new file exceeds the " + TextPreview.ByteLimitText + " preview limit.");
        using var output = new MemoryStream();
        var buffer = new byte[8192];
        int count;
        while ((count = await input.ReadAsync(buffer, token)) > 0)
        {
            if (output.Length + count > TextPreview.ByteLimit)
                throw new InspectionException("output_limit", "This new file exceeds the " + TextPreview.ByteLimitText + " preview limit.");
            output.Write(buffer, 0, count);
        }
        var bytes = output.ToArray();
        if (bytes.Contains((byte)0)) return new FileDiff(path, comparison, "Binary file (untracked)", true, []);
        string text;
        try { text = StrictUtf8.GetString(bytes); }
        catch (DecoderFallbackException) { throw new InspectionException("unsupported_encoding", "This file is not valid UTF-8. Alternate encodings are not supported yet."); }
        var lines = text.Split('\n');
        var lineCount = text.Length == 0 ? 0 : lines.Length - (text.EndsWith('\n') ? 1 : 0);
        var patch = new StringBuilder("--- /dev/null\n+++ new file\n");
        if (lineCount > 0) patch.Append($"@@ -0,0 +1,{lineCount} @@\n");
        for (var i = 0; i < lineCount; i++) patch.Append('+').Append(lines[i]).Append('\n');
        if (text.Length > 0 && !text.EndsWith('\n')) patch.Append("\\ No newline at end of file\n");
        return new FileDiff(path, comparison, patch.ToString(), false, PatchParser.Parse(patch.ToString()));
    }

}
