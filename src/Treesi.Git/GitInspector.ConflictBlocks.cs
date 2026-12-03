using System.Buffers;
using Treesi.Domain;

namespace Treesi.Git;

public sealed partial class GitInspector
{
    /// <summary>The largest working file read to count its conflict blocks; a larger one reports 0 (unknown).</summary>
    internal const int ConflictCountByteLimit = 2 * 1024 * 1024;

    /// <summary>The most bytes one refresh reads to count conflict blocks; once a file does not fit, the rest report 0.</summary>
    internal const long ConflictCountByteBudget = 32L * 1024 * 1024;

    // Bounds the reading on a refresh when a merge leaves very many files in conflict; the rest report 0 (unknown).
    private const int ConflictCountFileLimit = 256;

    private const int ConflictCountChunk = 64 * 1024;

    /// <summary>The byte budget of one refresh, lowered by tests.</summary>
    internal long ConflictCountBudget { get; set; } = ConflictCountByteBudget;

    /// <summary>Called with each path just before it is read, on the thread that reads it; a test seam.</summary>
    internal Action<string>? ConflictCountObserver { get; set; }

    /// <summary>
    /// Fills <see cref="FileChange.ConflictBlocks"/> for each conflicted file from its working file. Only regular files
    /// inside the worktree up to <see cref="ConflictCountByteLimit"/> are read, without following links, within
    /// <see cref="ConflictCountBudget"/> bytes per call; any other file keeps 0. Git's conflict-marker-size attribute is
    /// not read, so blocks with a custom marker size are not counted.
    /// </summary>
    /// <remarks>
    /// Callers await this from the UI thread. The link checks, the opening and the scanning block, so all of it runs on
    /// the thread pool and the caller only resumes with the result.
    /// </remarks>
    private Task<IReadOnlyList<FileChange>> CountConflictBlocksAsync(string root, IReadOnlyList<FileChange> files, CancellationToken token)
    {
        if (!files.Any(file => file.IsConflicted)) return Task.FromResult(files);
        var budget = ConflictCountBudget;
        var observer = ConflictCountObserver;
        return Task.Run(() => CountConflictBlocks(root, files, budget, observer, token), token);
    }

    private static IReadOnlyList<FileChange> CountConflictBlocks(string root, IReadOnlyList<FileChange> files, long budget,
        Action<string>? observer, CancellationToken token)
    {
        var counted = new FileChange[files.Count];
        var read = 0;
        var buffer = ArrayPool<byte>.Shared.Rent(ConflictCountChunk);
        try
        {
            for (var index = 0; index < files.Count; index++)
            {
                var file = files[index];
                if (!file.IsConflicted || read++ >= ConflictCountFileLimit || budget <= 0) { counted[index] = file; continue; }
                token.ThrowIfCancellationRequested();
                observer?.Invoke(file.Path);
                var (blocks, used) = CountConflictBlocks(root, file.Path, budget, buffer);
                // A file larger than what is left of the budget ends the counting for this refresh.
                budget = used < 0 ? 0 : budget - used;
                counted[index] = file with { ConflictBlocks = blocks };
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
        return counted;
    }

    /// <summary>The blocks of one working file and the bytes read, or -1 bytes when the file did not fit in the budget.</summary>
    private static (int Blocks, long Read) CountConflictBlocks(string root, string path, long budget, byte[] buffer)
    {
        try
        {
            if (!ValidRecentPath(path)) return (0, 0);
            var fullRoot = Path.GetFullPath(root);
            var fullPath = Path.GetFullPath(Path.Combine(fullRoot, path));
            RejectLinks(fullRoot, fullPath);
            if (!File.Exists(fullPath)) return (0, 0);
            using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
            if (stream.Length > ConflictCountByteLimit) return (0, 0);
            if (stream.Length > budget) return (0, -1);
            // The file can grow while it is read: reading stops at the smaller limit and the count is then unknown.
            var limit = Math.Min(ConflictCountByteLimit, budget);
            var counter = new ConflictStartCounter();
            long total = 0;
            int size;
            while ((size = stream.Read(buffer, 0, ConflictCountChunk)) > 0)
            {
                total += size;
                if (total > limit) return (0, total);
                counter.Add(buffer.AsSpan(0, size));
            }
            return (counter.Complete(), total);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InspectionException or ArgumentException or NotSupportedException)
        {
            return (0, 0);
        }
    }

    /// <summary>Counts the lines that open a conflict: exactly seven '&lt;' followed by a space or the end of the line.</summary>
    internal static int CountConflictStarts(ReadOnlySpan<byte> text)
    {
        var counter = new ConflictStartCounter();
        counter.Add(text);
        return counter.Complete();
    }

    /// <summary>
    /// Counts conflict starts over text given in pieces of any size, so a file is scanned through one small buffer.
    /// A line counts when it is exactly seven '&lt;' followed by a space, a line break (LF or CRLF) or the end of the text.
    /// </summary>
    internal struct ConflictStartCounter
    {
        private const int Skip = -1, Seven = 7, SevenReturn = 8;
        // 0-6: the '<' seen so far at the start of the line; Seven: exactly seven; SevenReturn: seven then CR; Skip: no match.
        private int _state;
        private int _count;

        public void Add(ReadOnlySpan<byte> text)
        {
            foreach (var value in text)
            {
                if (value == (byte)'\n')
                {
                    if (_state is Seven or SevenReturn) _count++;
                    _state = 0;
                }
                else if (_state == Skip) { }
                else if (_state < Seven) _state = value == (byte)'<' ? _state + 1 : Skip;
                else if (_state == Seven && value == (byte)' ') { _count++; _state = Skip; }
                else _state = _state == Seven && value == (byte)'\r' ? SevenReturn : Skip;
            }
        }

        /// <summary>The count, with a marker on the last line that has no line break.</summary>
        public int Complete() => _count + (_state is Seven or SevenReturn ? 1 : 0);
    }
}
