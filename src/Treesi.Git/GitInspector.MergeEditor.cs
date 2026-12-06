using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Treesi.Application;
using Treesi.Domain;

namespace Treesi.Git;

public sealed partial class GitInspector
{
    // Wide enough that no file line can pass for one of the model's markers; the labels are per-read random nonces.
    private const int ModelMarkerSize = 32;
    private static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];

    internal GitInspector(Func<IReadOnlyList<string>, GitResult?> substitute) : this() => _git.Substitute = substitute;

    /// <summary>Test seam: told the id of every Git process this inspector starts.</summary>
    internal Action<int>? ProcessStarted { get => _git.Started; set => _git.Started = value; }

    public Task<ConflictModel?> ReadConflictModelAsync(RepositoryWriteTarget target, string path, CancellationToken token) =>
        WithWriteScopeAsync(target, [], token, (root, gitDirectory) => ReadConflictModelCoreAsync(root, path, token, gitDirectory, target),
            WriteOperationScope.Resolution);

    // A working file another program holds open cannot be hashed, as when the model is read; its state reads as unreadable
    // instead of failing, so a refresh keeps what it shows and tries again on the next change.
    public Task<ConflictFingerprint?> ReadConflictFingerprintAsync(RepositoryWriteTarget target, string path, CancellationToken token) =>
        WithWriteScopeAsync(target, [], token, async (root, gitDirectory) =>
        {
            path = ValidateWritePath(root, path);
            try { return (await ReadConflictEntriesAsync(root, path, token, gitDirectory))?.Fingerprint; }
            catch (InspectionException error) when (error.Code == "git_failed" && !CanOpenForReading(Path.Combine(root, path)))
            {
                return ConflictFingerprint.Unreadable;
            }
        }, WriteOperationScope.Resolution);

    public async Task<ConflictModel?> ReadConflictModelAsync(string root, string path, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(root) || root.Contains('\0')) throw new InspectionException("invalid_path", "A non-empty path without NUL characters is required.");
        var snapshot = await OpenForHistoryAsync(root, cancellationToken);
        return await ReadConflictModelCoreAsync(Path.TrimEndingDirectorySeparator(Path.GetFullPath(snapshot.Root)), path, cancellationToken);
    }

    public Task ApplyResolutionAsync(RepositoryWriteTarget target, ConflictModel model, string result, CancellationToken token) =>
        WithWriteScopeAsync(target, IndexHooks, token, async root =>
        {
            ArgumentNullException.ThrowIfNull(result);
            var path = ValidateWritePath(root, model.Path);
            var state = await ReadConflictEntriesAsync(root, path, token);
            if (state is null || state.Fingerprint != model.Fingerprint) throw ConflictChanged();
            // One read of the working bytes, checked against the fingerprint, decides the encoding and line breaks.
            var full = Path.Combine(root, path);
            var working = await ReadWorkingBytesAsync(full, token);
            if (!string.Equals(BlobId(working, state.Fingerprint.Working.Length), state.Fingerprint.Working, StringComparison.OrdinalIgnoreCase))
                throw ConflictChanged();

            // Marker lines are checked against the verified versions, not the caller's model: a markers-only model can carry
            // a broken block's markers as ordinary text.
            var versions = new List<string>();
            var readable = new[] { state.Base, state.Current, state.Incoming }.OfType<ConflictVersion>().Where(version => IsRegularFile(version.Mode)).ToList();
            foreach (var bytes in await ReadBlobsAsync(root, [.. readable.Select(version => version.Blob)], token))
                if (DecodeText(bytes) is { } text) versions.Add(text);
            if (result.Contains('\0') || ConflictMarkers.HasUnknownMarker(result, versions))
                throw new InspectionException("invalid_resolution", "The result still contains conflict markers. Resolve every block before applying it.");

            var resultBytes = EncodeResult(result, working);
            await ReplaceFileAsync(full, resultBytes, token);
            // Hash the written bytes through the path's filters, then stage that blob with the merge's mode: update-index on
            // the path would take the mode from the file system, which loses the executable bit where core.filemode is off.
            var hashed = await _git.RunAsync(root, ["--no-replace-objects", "hash-object", "-w", "--path=" + path, "--stdin"], token,
                StrictUtf8.GetString(resultBytes));
            var blob = hashed.Output.Trim();
            if (hashed.ExitCode != 0 || !RevisionEndpoints.IsCommitId(blob))
                throw new InspectionException("git_write_failed", "The result was written, but Git could not store it. Review the file before trying again.");
            var mode = state.Base?.Mode == state.Current.Mode ? state.Incoming.Mode : state.Current.Mode;
            await WriteAsync(root, ["update-index", "--add", "--cacheinfo", $"{mode},{blob},{path}"],
                "The result was written, but Git could not mark it resolved. Review the file before trying again.", token);
            return true;
        }, WriteOperationScope.Resolution);

    // The blob id `git hash-object --no-filters` gives these bytes, in the object format of an id that long.
    internal static string? BlobId(byte[] bytes, int idLength)
    {
        var header = Encoding.ASCII.GetBytes("blob " + bytes.Length.ToString(CultureInfo.InvariantCulture) + "\0");
        byte[] content = [.. header, .. bytes];
        return idLength switch
        {
            40 => Convert.ToHexStringLower(SHA1.HashData(content)),
            64 => Convert.ToHexStringLower(SHA256.HashData(content)),
            _ => null
        };
    }

    // A caller that already read the conflict's state (a validated path) passes it as `known`, so it is not read again.
    private async Task<ConflictModel?> ReadConflictModelCoreAsync(string root, string path, CancellationToken token, string? gitDirectory = null,
        RepositoryWriteTarget? target = null, ConflictState? known = null) =>
        (await ReadConflictModelOutcomeAsync(root, path, token, gitDirectory, target, known)).Model;

    // A model read's result, and whether it follows from the conflict's state alone. A result that does (a binary or
    // non-UTF-8 version, a special side, a version too large) holds while the fingerprint does; one that came from a file
    // held open, a Git failure or a working file too large may change on the next read. Working holds the working file's
    // bytes the result was read from, when it was: the file is hashed for the fingerprint before it is read, so it may
    // have changed between. A working file too large is never read, so nothing ties its size to the bytes hashed.
    private sealed record ConflictModelOutcome(ConflictModel? Model, bool Lasting, byte[]? Working = null)
    {
        // Whether the result follows from the bytes the fingerprint names; only then does it hold while the fingerprint
        // does. Checked only where a result is kept, so the editor's own reads do not hash the file again.
        public bool LastsFor(ConflictFingerprint fingerprint) => Lasting &&
            (Working is null || string.Equals(BlobId(Working, fingerprint.Working.Length), fingerprint.Working, StringComparison.OrdinalIgnoreCase));
    }

    private async Task<ConflictModelOutcome> ReadConflictModelOutcomeAsync(string root, string path, CancellationToken token, string? gitDirectory,
        RepositoryWriteTarget? target, ConflictState? known)
    {
        var state = known;
        if (state is null)
        {
            path = ValidateWritePath(root, path);
            // Fingerprinting hashes the working file through Git, which fails while another program holds the file open.
            try { state = await ReadConflictEntriesAsync(root, path, token, gitDirectory); }
            catch (InspectionException error) when (error.Code == "git_failed" && !CanOpenForReading(Path.Combine(root, path))) { return new(null, false); }
        }
        if (state is null || state.Base is { Mode: var mode } && !IsRegularFile(mode)) return new(null, true);
        // A working file too large for the editor goes back to the previous comparison before any merge work starts.
        var full = Path.Combine(root, path);
        try { if (new FileInfo(full).Length > GitProcess.OutputLimit) return new(null, false); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }

        // Everything below depends only on the conflict's entries, so the Git processes run side by side instead of one
        // after another. The outcomes are then judged in the order the reads used to run, so the same error wins. The
        // first version that cannot be used stops the rest: the file goes back to the previous comparison anyway.
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var work = stop.Token;
        var workingRead = ReadWorkingBytesAsync(full, work);
        var versionsRead = ReadVersionTextsAsync(root, state, work);
        var baseRead = Pick(versionsRead, 0);
        var currentRead = Pick(versionsRead, 1);
        var incomingRead = Pick(versionsRead, 2);
        StopOnUnusable(workingRead, stop);
        foreach (var read in new[] { currentRead, incomingRead, baseRead }) StopOnUnusable(read, stop);
        var markerSizeRead = ReadMarkerSizeAsync(root, path, work);
        var exactRead = ReadExactModelAsync(root, state, baseRead, currentRead, incomingRead, workingRead, markerSizeRead, work);
        var sidesRead = ReadSidesCachedAsync(root, state, target, work);
        await Settled(workingRead, currentRead, incomingRead, baseRead, markerSizeRead, exactRead, sidesRead);
        var stopped = stop.IsCancellationRequested && !token.IsCancellationRequested;

        string? working, current, incoming, baseText;
        byte[] workingBytes;
        // A file too large for the editor, or a version Git cannot read, leaves the file to the previous comparison instead
        // of an error; cancellation still propagates.
        try
        {
            workingBytes = await workingRead;
            working = DecodeText(workingBytes);
            current = await currentRead;
            incoming = await incomingRead;
            baseText = await baseRead;
        }
        catch (InspectionException error) when (error.Code is "output_limit" or "git_failed" or "path_not_found")
        {
            return new(null, error.Code == "output_limit" && !workingRead.IsFaulted);
        }
        catch (OperationCanceledException) when (stopped) { return new(null, !FailedTransiently(workingRead, versionsRead)); }
        if (working is null || current is null || incoming is null || baseText is null) return new(null, true, workingBytes);

        var workingMarkerSize = await markerSizeRead;
        MergeModel? exact;
        var lasting = true;
        // Any Git failure while rebuilding the merge (an older Git, a timeout, an output limit) leaves the markers to read.
        // The next read may rebuild it, so that model does not last.
        try { exact = await exactRead; }
        catch (InspectionException) { exact = null; lasting = false; }
        var model = exact ?? MergeModelBuilder.FromMarkers(working, workingMarkerSize);
        var (currentSide, incomingSide) = await sidesRead;
        return new(new ConflictModel(path, state.Operation, model, currentSide, incomingSide, state.Fingerprint), lasting, workingBytes);
    }

    // Whether the reads stopped on a failure that may pass (a file held open, a Git failure, a working file grown too
    // large) rather than on a version the editor cannot use. Only a version over the size limit fails for good.
    private static bool FailedTransiently(Task workingRead, Task versionsRead) => workingRead.IsFaulted ||
        versionsRead.IsFaulted && versionsRead.Exception?.InnerException is not InspectionException { Code: "output_limit" };

    // The base (empty when the file was added on both sides), current and incoming texts from one Git process; a version that
    // is binary or not UTF-8 reads as null.
    private async Task<string?[]> ReadVersionTextsAsync(string root, ConflictState state, CancellationToken token)
    {
        var ids = new List<string>(3);
        if (state.Base is not null) ids.Add(state.Base.Blob);
        ids.Add(state.Current.Blob);
        ids.Add(state.Incoming.Blob);
        var blobs = await ReadBlobsAsync(root, ids, token);
        var offset = state.Base is null ? 0 : 1;
        return [state.Base is null ? "" : DecodeText(blobs[0]), DecodeText(blobs[offset]), DecodeText(blobs[offset + 1])];
    }

    private static async Task<string?> Pick(Task<string?[]> versions, int index) => (await versions)[index];

    // Stops the other reads once this one fails or reads a version the editor cannot open (binary or not UTF-8).
    private static void StopOnUnusable<T>(Task<T> read, CancellationTokenSource stop) =>
        _ = read.ContinueWith(done =>
        {
            if (!done.IsFaulted && !(done.IsCompletedSuccessfully && done.Result is null)) return;
            try { stop.Cancel(); }
            catch (ObjectDisposedException) { }
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

    // The sides' commit details do not change while the operation waits, so a write target's reads keep them per working
    // tree, operation, incoming commit and checked-out commit; the next conflicted file of the same operation reuses them.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string Root, RepositoryOperationKind Operation, string Head, string? Branch, string? Revision),
        (MergeSideInfo Current, MergeSideInfo Incoming)> _conflictSides = new();

    private async Task<(MergeSideInfo Current, MergeSideInfo Incoming)> ReadSidesCachedAsync(string root, ConflictState state, RepositoryWriteTarget? target,
        CancellationToken token)
    {
        if (target is null) return await ReadSidesAsync(root, state, token);
        var key = (root, state.Operation, state.Fingerprint.OperationHead, target.Branch, target.Revision);
        // A reference is only kept while it still points at its commit, which a fetch or another worktree can change, so a
        // kept one is checked again; the commit details themselves cannot change.
        if (_conflictSides.TryGetValue(key, out var sides) && (sides.Incoming.Reference is not { } reference ||
            (await _git.RunAsync(root, ["rev-parse", "--verify", "--quiet", reference + "^{commit}"], token)) is { ExitCode: 0 } resolved &&
            resolved.Output.Trim() == sides.Incoming.CommitId))
            return sides;
        sides = await ReadSidesAsync(root, state, token);
        // Only a handful of operations are ever live at once; a long session must not keep every one it saw.
        if (_conflictSides.Count >= 16) _conflictSides.Clear();
        _conflictSides[key] = sides;
        return sides;
    }

    // The two sides as the operation names them. A merge, cherry-pick or revert lands on the checked-out branch; a rebase
    // replays the branch it names in head-name onto its onto commit. During a rebase the current side's content is HEAD (the
    // onto commit plus whatever was already replayed), so HEAD describes it and the onto commit only names it.
    private async Task<(MergeSideInfo Current, MergeSideInfo Incoming)> ReadSidesAsync(string root, ConflictState state, CancellationToken token)
    {
        var incoming = state.Fingerprint.OperationHead;
        if (state.Operation == RepositoryOperationKind.Rebase)
        {
            var gitDirectory = (await RunAsync(root, ["rev-parse", "--absolute-git-dir"], token)).Output.TrimEnd('\r', '\n');
            var rebase = Path.Combine(gitDirectory, Directory.Exists(Path.Combine(gitDirectory, "rebase-merge")) ? "rebase-merge" : "rebase-apply");
            var onto = await ReadStateLineAsync(Path.Combine(rebase, "onto"), token);
            var currentSide = onto is not null && RevisionEndpoints.IsCommitId(onto)
                ? await ReadSideAsync(root, "HEAD", null, await NameCommitAsync(root, onto, token) ?? await ShortIdAsync(root, onto, token), token)
                : await ReadHeadSideAsync(root, token);
            var headName = await ReadStateLineAsync(Path.Combine(rebase, "head-name"), token);
            var branch = headName is not null && headName.StartsWith("refs/heads/", StringComparison.Ordinal) && headName.Length > "refs/heads/".Length &&
                OperationMessages.IsDisplaySafe(headName) ? headName["refs/heads/".Length..] : null;
            return (currentSide, await ReadSideAsync(root, incoming, branch, branch, token));
        }

        var current = await ReadHeadSideAsync(root, token);
        var (label, reference) = state.Operation switch
        {
            RepositoryOperationKind.Merge => await ReadMergeSourceAsync(root, incoming, token),
            RepositoryOperationKind.Revert => ("Revert of " + incoming[..7], null),
            _ => ((string?)null, (string?)null)
        };
        return (current, await ReadSideAsync(root, incoming, reference, label, token));
    }

    // The checked-out commit, labelled with its local branch or, when detached, its short id.
    private async Task<MergeSideInfo> ReadHeadSideAsync(string root, CancellationToken token)
    {
        // A branch name that does not read safely as text, or not as UTF-8 at all, is shown by its commit's short id instead,
        // like the other labels.
        var (exitCode, output) = await _git.RunBytesAsync(root, ["symbolic-ref", "--quiet", "HEAD"], token);
        var branch = exitCode == 0 ? DecodeText(output.AsSpan().TrimEnd("\r\n"u8).ToArray()) : null;
        if (branch is not null && !OperationMessages.IsDisplaySafe(branch)) branch = null;
        return await ReadSideAsync(root, "HEAD", branch, branch?.StartsWith("refs/heads/", StringComparison.Ordinal) == true ? branch["refs/heads/".Length..] : null, token);
    }

    // Git's abbreviated id for a commit, or its first seven characters when Git cannot abbreviate it.
    private async Task<string> ShortIdAsync(string root, string commit, CancellationToken token)
    {
        var result = await _git.RunAsync(root, ["rev-parse", "--short", commit], token);
        var id = result.Output.Trim();
        return result.ExitCode == 0 && id.Length is >= 4 and <= 64 && commit.StartsWith(id, StringComparison.OrdinalIgnoreCase) ? id : commit[..7];
    }

    // A readable name for a commit (`main`, `main~2`, `tags/v1.0`), or null when Git finds none and the short id is shown.
    private async Task<string?> NameCommitAsync(string root, string commit, CancellationToken token)
    {
        GitResult result;
        try { result = await _git.RunAsync(root, ["name-rev", "--name-only", "--no-undefined", commit], token); }
        catch (InspectionException) { return null; }
        var name = result.Output.Trim();
        return result.ExitCode == 0 && name.Length is > 0 and <= 255 && OperationMessages.IsDisplaySafe(name) ? name : null;
    }

    // Git's own merge of the three blobs, attributed side by side. It counts as exact only when the working file is still
    // that merge's output in one of Git's conflict styles; any failure (an older Git, an edited file) returns null.
    // The texts arrive as reads still running, so Git's merge, diffs and configured style are asked for at the same time.
    private async Task<MergeModel?> ReadExactModelAsync(string root, ConflictState state, Task<string?> baseRead, Task<string?> currentRead,
        Task<string?> incomingRead, Task<byte[]> workingRead, Task<int> markerSizeRead, CancellationToken token)
    {
        var markers = NewMarkers();
        var baseObject = state.Base?.Blob ?? EmptyBlobId(state.Current.Blob.Length);
        if (baseObject is null) return null;
        var diff3Read = MergeFileAsync(root, "diff3", markers, state.Current.Blob, baseObject, state.Incoming.Blob, token);
        // Git's default style is the likeliest match for the working file, so its output is asked for alongside.
        var mergeStyleRead = MergeFileAsync(root, "merge", markers, state.Current.Blob, baseObject, state.Incoming.Blob, token);
        var stylesRead = ConflictStylesAsync(root, token);
        var currentHunksRead = state.Base is null ? null : BlobHunksAsync(root, state.Base.Blob, state.Current.Blob, token);
        var incomingHunksRead = state.Base is null ? null : BlobHunksAsync(root, state.Base.Blob, state.Incoming.Blob, token);
        await Settled(new Task?[] { diff3Read, mergeStyleRead, stylesRead, currentHunksRead, incomingHunksRead, baseRead, currentRead, incomingRead,
            workingRead, markerSizeRead }.OfType<Task>().ToArray());

        var diff3 = await diff3Read;
        if (diff3 is null) return null;
        var current = await currentRead;
        var incoming = await incomingRead;
        var baseText = await baseRead;
        var working = DecodeText(await workingRead);
        if (current is null || incoming is null || baseText is null || working is null) return null;
        var currentHunks = currentHunksRead is null ? AddedHunks(current) : await currentHunksRead;
        var incomingHunks = incomingHunksRead is null ? AddedHunks(incoming) : await incomingHunksRead;
        if (currentHunks is null || incomingHunks is null) return null;
        var model = MergeModelBuilder.FromGit(diff3, markers, currentHunks, incomingHunks, baseText);
        if (model is null) return null;

        // The merge may have run with a style Treesi cannot see (user-level config, `git -c`), so after the repository's own
        // style every other one is tried; the first output the working file still matches makes the model exact.
        var workingMarkerSize = await markerSizeRead;
        foreach (var style in await stylesRead)
        {
            var styled = style switch
            {
                "diff3" => diff3,
                "merge" => await mergeStyleRead,
                _ => await MergeFileAsync(root, style, markers, state.Current.Blob, baseObject, state.Incoming.Blob, token)
            };
            if (styled is not null && MergeModelBuilder.MatchesWorkingFile(styled, markers, working, workingMarkerSize)) return model;
        }
        return null;
    }

    private static readonly string[] ConflictStyles = ["merge", "diff3", "zdiff3"];

    // Git's conflict styles, the repository's configured one first (absent means "merge").
    private async Task<IEnumerable<string>> ConflictStylesAsync(string root, CancellationToken token)
    {
        var config = await _git.RunAsync(root, ["config", "--get", "merge.conflictStyle"], token);
        var configured = config.ExitCode switch
        {
            0 => config.Output.TrimEnd('\r', '\n'),
            1 => "merge",
            _ => null
        };
        return ConflictStyles.Contains(configured) ? ConflictStyles.OrderBy(style => style != configured) : ConflictStyles;
    }

    private async Task<string?> MergeFileAsync(string root, string style, MergeMarkers markers, string current, string @base, string incoming,
        CancellationToken token)
    {
        // The style is set explicitly, so the repository's merge.conflictStyle never decides it.
        var args = new List<string> { "--no-replace-objects", "-c", "merge.conflictStyle=" + style, "merge-file", "-p" };
        if (style != "merge") args.Add("--" + style);
        args.AddRange(["--diff-algorithm=histogram", "--marker-size=" + markers.Size.ToString(CultureInfo.InvariantCulture),
            "-L", markers.Current, "-L", markers.Base, "-L", markers.Incoming, "--object-id", current, @base, incoming]);
        // The exit code is the number of conflicts, capped at 127; 128 and above is a failure. Errors from running Git at all
        // are caught by the caller, which falls back to the working file's markers.
        var result = await _git.RunAsync(root, args, token);
        return result.ExitCode is >= 0 and <= 127 ? result.Output : null;
    }

    private async Task<IReadOnlyList<DiffHunk>?> BlobHunksAsync(string root, string from, string to, CancellationToken token)
    {
        if (from == to) return [];
        // Without the indent heuristic, as merge-file diffs; with it the hunks occasionally slide away from the merge's.
        var result = await _git.RunAsync(root, ["--no-replace-objects", "diff", "--no-ext-diff", "--no-textconv", "--no-color",
            "--histogram", "--no-indent-heuristic", "-U0", "--src-prefix=a/", "--dst-prefix=b/",
            "--output-indicator-new=+", "--output-indicator-old=-", "--output-indicator-context= ", from, to], token);
        if (result.ExitCode != 0 || result.Output.Contains("\nBinary files ", StringComparison.Ordinal)) return null;
        return PatchParser.Parse(result.Output);
    }

    // Both sides added the file: each side's change is one insertion of all its lines into the empty base.
    private static IReadOnlyList<DiffHunk> AddedHunks(string text)
    {
        if (text.Length == 0) return [];
        var lines = text.Split('\n');
        var count = lines.Length - (text.EndsWith('\n') ? 1 : 0);
        var patch = new StringBuilder("--- /dev/null\n+++ b/added\n").Append("@@ -0,0 +1,").Append(count.ToString(CultureInfo.InvariantCulture)).Append(" @@\n");
        for (var index = 0; index < count; index++) patch.Append('+').Append(lines[index]).Append('\n');
        if (!text.EndsWith('\n')) patch.Append("\\ No newline at end of file\n");
        return PatchParser.Parse(patch.ToString());
    }

    // The empty blob's id is a hash of its header alone, in the object format of the ids the conflict already uses.
    private static string? EmptyBlobId(int idLength) => BlobId([], idLength);

    private static bool CanOpenForReading(string path)
    {
        try { using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); return true; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    private static async Task<byte[]> ReadWorkingBytesAsync(string path, CancellationToken token)
    {
        try
        {
            if (new FileInfo(path).Length > GitProcess.OutputLimit)
                throw new InspectionException("output_limit", "This file exceeds the size the merge editor can open.");
            return await File.ReadAllBytesAsync(path, token);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new InspectionException("path_not_found", "The conflicted file could not be read. Refresh and try again.");
        }
    }

    private static string? DecodeText(byte[] bytes)
    {
        if (bytes.Contains((byte)0)) return null;
        try { return StrictUtf8.GetString(bytes); }
        catch (DecoderFallbackException) { return null; }
    }

    private async Task<int> ReadMarkerSizeAsync(string root, string path, CancellationToken token)
    {
        var result = await _git.RunAsync(root, ["check-attr", "-z", "conflict-marker-size", "--", path], token);
        var fields = result.Output.Split('\0');
        return result.ExitCode == 0 && fields.Length >= 3 &&
            int.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out var size) && size > 0
            ? size : MergeModelBuilder.DefaultWorkingMarkerSize;
    }

    private async Task<MergeSideInfo> ReadSideAsync(string root, string revision, string? reference, string? label, CancellationToken token)
    {
        var result = await RunAsync(root, ["log", "-1", "--no-show-signature", "--encoding=UTF-8",
            "--format=%H%x00%h%x00%an%x00%aI%x00%s", revision, "--"], token);
        var fields = result.Output.TrimEnd('\r', '\n').Split('\0');
        if (fields.Length != 5 || !RevisionEndpoints.IsCommitId(fields[0]) || (revision != "HEAD" && fields[0] != revision))
            throw new InspectionException("invalid_git_output", "Git returned unsupported commit metadata.");
        return new MergeSideInfo(label ?? fields[1], reference, fields[0], fields[4], fields[2], fields[3]);
    }

    // The branch a merge brings in, from the first line of MERGE_MSG ("Merge branch 'name'" or "Merge remote-tracking branch
    // 'name'"). The reference is kept only while it still points at the incoming commit.
    private async Task<(string? Label, string? Reference)> ReadMergeSourceAsync(string root, string commit, CancellationToken token)
    {
        if (await ReadStateLineAsync(await MergeMessagePathAsync(root, token), token) is not { } line) return (null, null);

        foreach (var (prefix, namespaceRoot) in new[] { ("Merge branch '", "refs/heads/"), ("Merge remote-tracking branch '", "refs/remotes/") })
        {
            if (!line.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var end = line.IndexOf('\'', prefix.Length);
            if (end <= prefix.Length) return (null, null);
            var name = line[prefix.Length..end];
            if (name.Length > 255 || !OperationMessages.IsDisplaySafe(name)) return (null, null);
            var reference = namespaceRoot + name;
            var resolved = await _git.RunAsync(root, ["rev-parse", "--verify", "--quiet", reference + "^{commit}"], token);
            return (name, resolved.ExitCode == 0 && resolved.Output.Trim() == commit ? reference : null);
        }
        return (null, null);
    }

    // The first line of a small operation state file, or null when it is absent, a link, unreadable or not valid UTF-8.
    private static async Task<string?> ReadStateLineAsync(string path, CancellationToken token)
    {
        try
        {
            if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return null;
            await using var stream = File.OpenRead(path);
            var buffer = new byte[1024];
            var size = await stream.ReadAtLeastAsync(buffer, buffer.Length, false, token);
            var end = Array.IndexOf(buffer, (byte)'\n', 0, size);
            var length = end < 0 ? size : end;
            // A line cut off by the read limit may end inside a character; every whole character must still be valid.
            var chars = new char[length];
            var count = StrictUtf8.GetDecoder().GetChars(buffer, 0, length, chars, 0, flush: end >= 0 || size < buffer.Length);
            return new string(chars, 0, count).TrimEnd('\r');
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or DecoderFallbackException) { return null; }
    }

    private static MergeMarkers NewMarkers()
    {
        var current = RandomNumberGenerator.GetHexString(16, lowercase: true);
        string @base, incoming;
        do @base = RandomNumberGenerator.GetHexString(16, lowercase: true); while (@base == current);
        do incoming = RandomNumberGenerator.GetHexString(16, lowercase: true); while (incoming == current || incoming == @base);
        return new MergeMarkers(current, @base, incoming, ModelMarkerSize);
    }

    // The result in the working file's encoding: its byte order mark, and CRLF line breaks when all of its breaks are CRLF.
    internal static byte[] EncodeResult(string result, byte[] working)
    {
        var text = result.StartsWith('﻿') ? result[1..] : result;
        if (IsConsistentlyCrlf(working)) text = ToCrlf(text);
        byte[] body;
        try { body = StrictUtf8.GetBytes(text); }
        catch (EncoderFallbackException) { throw new InspectionException("invalid_resolution", "The result contains text that cannot be saved as UTF-8."); }
        return working.AsSpan().StartsWith(Utf8Bom) ? [.. Utf8Bom, .. body] : body;
    }

    private static bool IsConsistentlyCrlf(byte[] bytes)
    {
        var breaks = 0;
        for (var index = 0; index < bytes.Length; index++)
        {
            if (bytes[index] != (byte)'\n') continue;
            if (index == 0 || bytes[index - 1] != (byte)'\r') return false;
            breaks++;
        }
        return breaks > 0;
    }

    private static string ToCrlf(string text)
    {
        var result = new StringBuilder(text.Length + text.Length / 32);
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] == '\n' && (index == 0 || text[index - 1] != '\r')) result.Append('\r');
            result.Append(text[index]);
        }
        return result.ToString();
    }

    // Writes beside the file and renames over it, so the file is never left half written. Keeps the Unix mode bits.
    private static async Task ReplaceFileAsync(string path, byte[] bytes, CancellationToken token)
    {
        var temporary = Path.Combine(Path.GetDirectoryName(path)!, "." + Path.GetFileName(path) + "." +
            RandomNumberGenerator.GetHexString(8, lowercase: true) + ".treesi-tmp");
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous))
            {
                await stream.WriteAsync(bytes, token);
                stream.Flush(flushToDisk: true);
            }
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temporary, File.GetUnixFileMode(path));
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new InspectionException("git_write_failed", "Treesi could not write the result. Check that the file is writable and not open elsewhere.");
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }
}
