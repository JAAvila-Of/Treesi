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
        var operation = OperationState(ReadOperationKind(rootLines[1]), files.Count(file => file.IsConflicted));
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
        return OperationState(ReadOperationKind(paths[1]), conflicts);
    }

    // Rebase, cherry-pick and revert go on in Git once their conflicts are resolved; a merge is completed from Treesi.
    private static RepositoryOperationState OperationState(RepositoryOperationKind kind, int conflicts) => new(kind, conflicts)
    {
        ContinueCommand = kind switch
        {
            RepositoryOperationKind.Rebase => "git rebase --continue",
            RepositoryOperationKind.CherryPick => "git cherry-pick --continue",
            RepositoryOperationKind.Revert => "git revert --continue",
            _ => null
        }
    };

    private static RepositoryOperationKind ReadOperationKind(string gitDirectory) =>
        Directory.Exists(Path.Combine(gitDirectory, "rebase-merge")) || Directory.Exists(Path.Combine(gitDirectory, "rebase-apply")) ? RepositoryOperationKind.Rebase
        : File.Exists(Path.Combine(gitDirectory, "MERGE_HEAD")) ? RepositoryOperationKind.Merge
        : File.Exists(Path.Combine(gitDirectory, "CHERRY_PICK_HEAD")) ? RepositoryOperationKind.CherryPick
        : File.Exists(Path.Combine(gitDirectory, "REVERT_HEAD")) ? RepositoryOperationKind.Revert
        : RepositoryOperationKind.None;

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

    /// <summary>The largest working file read to count its conflict blocks; a larger one reports 0 (unknown).</summary>
    internal const int ConflictCountByteLimit = 2 * 1024 * 1024;

    // Bounds the reading on a refresh when a merge leaves very many files in conflict; the rest report 0 (unknown).
    private const int ConflictCountFileLimit = 256;

    /// <summary>
    /// Fills <see cref="FileChange.ConflictBlocks"/> for each conflicted file from its working file. Only regular files
    /// inside the worktree up to <see cref="ConflictCountByteLimit"/> are read, without following links; any other file
    /// keeps 0. Git's conflict-marker-size attribute is not read, so blocks with a custom marker size are not counted.
    /// </summary>
    private static async Task<IReadOnlyList<FileChange>> CountConflictBlocksAsync(string root, IReadOnlyList<FileChange> files, CancellationToken token)
    {
        if (!files.Any(file => file.IsConflicted)) return files;
        var counted = new FileChange[files.Count];
        var read = 0;
        for (var index = 0; index < files.Count; index++)
        {
            var file = files[index];
            counted[index] = file.IsConflicted && read++ < ConflictCountFileLimit
                ? file with { ConflictBlocks = await CountConflictBlocksAsync(root, file.Path, token) } : file;
        }
        return counted;
    }

    private static async Task<int> CountConflictBlocksAsync(string root, string path, CancellationToken token)
    {
        try
        {
            if (!ValidRecentPath(path)) return 0;
            var fullRoot = Path.GetFullPath(root);
            var fullPath = Path.GetFullPath(Path.Combine(fullRoot, path));
            RejectLinks(fullRoot, fullPath);
            if (!File.Exists(fullPath)) return 0;
            await using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (stream.Length > ConflictCountByteLimit) return 0;
            // One byte past the limit tells a file that grew while it was read from one that fits.
            var buffer = new byte[(int)stream.Length + 1];
            var size = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, token);
            return size > ConflictCountByteLimit ? 0 : CountConflictStarts(buffer.AsSpan(0, size));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InspectionException or ArgumentException or NotSupportedException)
        {
            return 0;
        }
    }

    /// <summary>Counts the lines that open a conflict: exactly seven '&lt;' followed by a space or the end of the line.</summary>
    internal static int CountConflictStarts(ReadOnlySpan<byte> text)
    {
        var count = 0;
        while (!text.IsEmpty)
        {
            var end = text.IndexOf((byte)'\n');
            var line = end < 0 ? text : text[..end];
            if (line.Length >= 7 && !line[..7].ContainsAnyExcept((byte)'<') &&
                (line.Length == 7 || line[7] == (byte)' ' || line.Length == 8 && line[7] == (byte)'\r')) count++;
            text = end < 0 ? [] : text[(end + 1)..];
        }
        return count;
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
