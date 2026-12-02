using System.Globalization;
using System.Text;
using Treesi.Application;
using Treesi.Domain;

namespace Treesi.Git;

public sealed partial class GitInspector : ITextSearchReader
{
    /// <summary>
    /// Searches file contents with <c>git grep</c>: the working copy (tracked and untracked files that are not ignored) or
    /// the checked-out commit. Text is literal unless a regular expression is asked for; binary files are skipped.
    /// Reads only; never fetches, touches the index or changes files.
    /// </summary>
    public async Task<TextSearchResult> SearchTextAsync(string repository, TextSearchQuery query, CancellationToken cancellationToken = default)
    {
        query.Validate(repository);
        var root = await FindRevisionRootAsync(repository, cancellationToken);
        string? commit = null;
        if (query.Source == TextSearchSource.Committed)
        {
            var head = await _git.RunAsync(root, ["--no-replace-objects", "rev-parse", "--verify", "--quiet", "HEAD^{commit}"], cancellationToken);
            if (head.ExitCode != 0) throw new InspectionException("unborn_head", "There is no commit to search yet.");
            commit = ParseCommitId(head.Output);
        }
        var args = new List<string> { "--no-replace-objects", "grep", "-n", "--column", "-I", "--null", "--no-color", "--full-name",
            "--max-count=" + TextSearchQuery.MatchesPerFile.ToString(CultureInfo.InvariantCulture), query.Regex ? "-E" : "-F" };
        if (!query.MatchCase) args.Add("-i");
        if (query.WholeWord) args.Add("-w");
        if (commit is null) args.Add("--untracked");
        args.AddRange(["-e", query.Text]);
        if (commit is not null) args.Add(commit);
        args.Add("--");
        // Git runs with literal pathspecs for safety, so file patterns are matched here and the files passed literally.
        IReadOnlyList<string>? targets = null;
        if (query.FileMasks is { Count: > 0 } masks)
        {
            targets = (await ListSearchableFilesAsync(root, commit, cancellationToken)).Where(path => TextSearchQuery.MatchesMask(masks, path)).ToArray();
            if (targets.Count == 0) return new(root, query.Text, query.Source, commit, [], false);
        }
        // Git's output is read as it arrives and only a window around each match is kept, so lines of any length and
        // repositories of any size stay within a small, fixed amount of memory. Git stops once the limit is passed.
        var matches = new List<TextSearchMatch>();
        var more = false;
        foreach (var batch in Batches(targets))
        {
            var (exit, stopped) = await _git.RunStreamingAsync(root, [.. args, .. batch], (stream, token) =>
                GrepRecords.ReadAsync(stream, record =>
                {
                    if (matches.Count == query.Limit) { more = true; return false; }
                    matches.Add(record.ToMatch(commit));
                    return true;
                }, token), cancellationToken);
            if (stopped) break;
            if (exit is 0 or 1) continue;
            throw query.Regex
                ? new InspectionException("invalid_pattern", "Git could not use this regular expression. Check its brackets and escapes.")
                : new InspectionException("text_search_failed", "Git could not search the file contents.");
        }
        return new(root, query.Text, query.Source, commit, matches, more);
    }

    /// <summary>
    /// Reads <c>git grep -n --column --null</c> records (path, line, byte column and text, ending in a new line) byte by
    /// byte. Of each line it keeps only <see cref="Window"/> bytes centred on the match, whatever the line's length.
    /// </summary>
    private static class GrepRecords
    {
        internal const int Window = 1600, PathLimit = 4096;

        internal sealed record Record(byte[] Path, int Line, int Column, byte[] Text, int KeptFrom, bool ClippedEnd)
        {
            /// <summary>Turns byte positions into characters, trimming a character the window may have split.</summary>
            public TextSearchMatch ToMatch(string? commit)
            {
                string path;
                try { path = new UTF8Encoding(false, true).GetString(Path); }
                catch (DecoderFallbackException) { throw new InspectionException("unsupported_encoding", "Git returned a file path that is not valid UTF-8."); }
                if (commit is not null && path.StartsWith(commit + ":", StringComparison.Ordinal)) path = path[(commit.Length + 1)..];
                var relative = Math.Clamp(Column - 1 - KeptFrom, 0, Text.Length);
                var decoded = Encoding.UTF8.GetString(Text);
                var lead = decoded.Length - decoded.TrimStart('\uFFFD').Length;
                var text = decoded.TrimStart('\uFFFD');
                text = KeptFrom > 0 || ClippedEnd ? text.TrimEnd('\uFFFD') : text;
                text = text.TrimEnd('\r');
                // Before the window, the line is assumed to be one byte per character, which holds for the minified text
                // that produces such lines; within the window the count is exact.
                var offset = KeptFrom + lead;
                var column = offset + Math.Max(0, Encoding.UTF8.GetCharCount(Text, 0, relative) - lead) + 1;
                return new(path, Line, column, text, offset, ClippedEnd);
            }
        }

        public static async Task ReadAsync(Stream stream, Func<Record, bool> accept, CancellationToken token)
        {
            var buffer = new byte[64 * 1024];
            var path = new List<byte>(); var text = new List<byte>();
            int field = 0, line = 0, column = 0, position = 0, keepFrom = 0;
            bool clipped = false, invalid = false;
            void Reset() { path.Clear(); text.Clear(); field = line = column = position = keepFrom = 0; clipped = invalid = false; }
            while (await stream.ReadAsync(buffer, token).ConfigureAwait(false) is var count && count > 0)
                for (var index = 0; index < count; index++)
                {
                    var value = buffer[index];
                    if (value == (byte)'\n')
                    {
                        if (field != 3 || invalid || line < 1 || column < 1)
                            throw new InspectionException("invalid_git_output", "Git returned an incomplete text search record.");
                        if (!accept(new(path.ToArray(), line, column, text.ToArray(), keepFrom, clipped))) return;
                        Reset();
                        continue;
                    }
                    switch (field)
                    {
                        case 0 when value == 0: field = 1; break;
                        case 0: if (path.Count < PathLimit) path.Add(value); else invalid = true; break;
                        case 1 when value == 0: field = 2; break;
                        case 2 when value == 0:
                            field = 3;
                            keepFrom = Math.Max(0, column - 1 - Window / 2);
                            break;
                        case 1 or 2 when value is >= (byte)'0' and <= (byte)'9':
                            var digits = field == 1 ? line : column;
                            if (digits > 100_000_000) { invalid = true; break; }
                            if (field == 1) line = line * 10 + value - '0'; else column = column * 10 + value - '0';
                            break;
                        case 1 or 2: invalid = true; break;
                        default:
                            if (position >= keepFrom && position < keepFrom + Window) text.Add(value);
                            else if (position >= keepFrom + Window) clipped = true;
                            position++;
                            break;
                    }
                }
        }
    }

    /// <summary>Groups literal paths so each Git command line stays well under the platform limit; no paths means one run over everything.</summary>
    private static IEnumerable<IReadOnlyList<string>> Batches(IReadOnlyList<string>? paths)
    {
        if (paths is null) { yield return []; yield break; }
        var batch = new List<string>(); var length = 0;
        foreach (var path in paths)
        {
            if (batch.Count > 0 && length + path.Length + 3 > 16_000) { yield return batch; batch = []; length = 0; }
            batch.Add(path); length += path.Length + 3;
        }
        if (batch.Count > 0) yield return batch;
    }

    /// <summary>The files a text search can read: tracked and untracked, not ignored, in the working copy; or the commit's files.</summary>
    private async Task<IReadOnlyList<string>> ListSearchableFilesAsync(string root, string? commit, CancellationToken token)
    {
        var result = commit is null
            ? await _git.RunAsync(root, ["--no-replace-objects", "ls-files", "-z", "--cached", "--others", "--exclude-standard", "--full-name"], token)
            : await _git.RunAsync(root, ["--no-replace-objects", "ls-tree", "-r", "-z", "--name-only", "--full-tree", commit], token);
        if (result.ExitCode != 0) throw new InspectionException("text_search_failed", "Git could not list the files to search.");
        return result.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal).ToArray();
    }

    /// <summary>
    /// Reads a working file for preview. The path must stay inside the repository and must not pass through a link, so a
    /// link cannot reach a file outside it.
    /// </summary>
    public async Task<RepositoryFileContent> ReadWorkingFileAsync(string repository, string path, CancellationToken cancellationToken = default)
    {
        var root = await FindRevisionRootAsync(repository, cancellationToken);
        RevisionPath.Normalize(root, path);
        var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
        var full = Path.GetFullPath(Path.Combine(fullRoot, path));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!full.StartsWith(fullRoot + Path.DirectorySeparatorChar, comparison))
            throw new InspectionException("invalid_path", "The file is outside the repository.");
        for (var current = full; current.Length > fullRoot.Length; current = Path.GetDirectoryName(current)!)
            if (File.Exists(current) || Directory.Exists(current))
                if (File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                    throw new InspectionException("invalid_path", "Files reached through a link are not previewed.");
        if (!File.Exists(full)) throw new InspectionException("path_not_found", "The file is no longer in the working copy.");
        var info = new FileInfo(full);
        if (info.Length > TextPreview.ByteLimit) throw new InspectionException("output_limit", "This file exceeds the " + TextPreview.ByteLimitText + " text preview limit.");
        var bytes = await File.ReadAllBytesAsync(full, cancellationToken);
        string text;
        try { text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes); }
        catch (DecoderFallbackException) { return new(null, 0); }
        if (text.Contains('\0')) return new(null, 0);
        var lines = text.Count(character => character == '\n') + (text.Length > 0 && text[^1] != '\n' ? 1 : 0);
        return new(text, lines);
    }
}
