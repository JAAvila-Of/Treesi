using System.Globalization;
using Treesi.Application;
using Treesi.Domain;

namespace Treesi.Git;

public sealed partial class GitInspector : IRepositoryFilesReader
{
    public Task<RepositoryTree> ResolveTreeAsync(string repository, string revision, CancellationToken token = default) =>
        Task.Run(async () =>
        {
            new RevisionSelection(revision, revision).Validate();
            var root = await FindRevisionRootAsync(repository, token);
            return new RepositoryTree(root, revision, await ResolveCommitAsync(root, revision, token));
        }, token);

    public Task<CheckedOutRevision> ReadCheckedOutAsync(string repository, CancellationToken token = default) =>
        Task.Run(async () => await ReadHeadAsync(await FindRevisionRootAsync(repository, token), token), token);

    public Task<IReadOnlyList<RepositoryEntry>> ListDirectoryAsync(RepositoryTree tree, string? path, CancellationToken token = default) =>
        Task.Run<IReadOnlyList<RepositoryEntry>>(async () =>
        {
            var spec = FileObject(tree, path);
            var result = await RunHistoricalAsync(tree.Root, ["ls-tree", "-z", spec, "--"], token);
            var entries = new List<RepositoryEntry>();
            var records = result.Output.Split('\0');
            if (records[^1] != "") throw InvalidFileOutput();
            foreach (var record in records.AsSpan(0, records.Length - 1))
            {
                var tab = record.IndexOf('\t');
                if (tab < 0) throw InvalidFileOutput();
                var header = record[..tab].Split(' ');
                var name = record[(tab + 1)..];
                if (header.Length != 3 || !RevisionEndpoints.IsCommitId(header[2]) || name.Length == 0 || name.Contains('/'))
                    throw InvalidFileOutput();
                var kind = (header[0], header[1]) switch
                {
                    ("040000", "tree") => RepositoryEntryKind.Directory,
                    ("120000", "blob") => RepositoryEntryKind.SymbolicLink,
                    ("160000", "commit") => RepositoryEntryKind.Submodule,
                    ("100644" or "100755", "blob") => RepositoryEntryKind.File,
                    _ => throw InvalidFileOutput()
                };
                entries.Add(new(path is null ? name : path + "/" + name, name, kind));
            }
            return entries.OrderBy(entry => entry.Kind != RepositoryEntryKind.Directory)
                .ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase).ThenBy(entry => entry.Name, StringComparer.Ordinal).ToArray();
        }, token);

    public Task<IReadOnlyList<RepositoryEntry>> ListFilesAsync(RepositoryTree tree, CancellationToken token = default) =>
        Task.Run<IReadOnlyList<RepositoryEntry>>(async () =>
        {
            // One recursive listing of the pinned commit; Git lists blobs and submodules, never directories.
            var result = await RunHistoricalAsync(tree.Root, ["ls-tree", "-r", "-z", "--full-tree", FileObject(tree, null), "--"], token);
            var records = result.Output.Split('\0');
            if (records[^1] != "") throw InvalidFileOutput();
            var entries = new List<RepositoryEntry>(records.Length - 1);
            foreach (var record in records.AsSpan(0, records.Length - 1))
            {
                var tab = record.IndexOf('\t');
                if (tab < 0) throw InvalidFileOutput();
                var header = record[..tab].Split(' ');
                var path = record[(tab + 1)..];
                if (header.Length != 3 || !RevisionEndpoints.IsCommitId(header[2]) || path.Length == 0 || path.EndsWith('/')) throw InvalidFileOutput();
                var kind = (header[0], header[1]) switch
                {
                    ("120000", "blob") => RepositoryEntryKind.SymbolicLink,
                    ("160000", "commit") => RepositoryEntryKind.Submodule,
                    ("100644" or "100755", "blob") => RepositoryEntryKind.File,
                    _ => throw InvalidFileOutput()
                };
                entries.Add(new(path, path[(path.LastIndexOf('/') + 1)..], kind));
            }
            return entries;
        }, token);

    public Task<RepositoryFileContent> ReadFileAsync(RepositoryTree tree, string path, CancellationToken token = default) =>
        Task.Run(async () =>
        {
            var spec = FileObject(tree, path);
            var size = await RunHistoricalAsync(tree.Root, ["cat-file", "-s", spec], token);
            if (!int.TryParse(size.Output.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var bytes) || bytes > TextPreview.ByteLimit)
                throw new InspectionException("output_limit", "This file exceeds the " + TextPreview.ByteLimitText + " text preview limit.");
            string text;
            try { text = (await RunHistoricalAsync(tree.Root, ["cat-file", "blob", spec], token)).Output; }
            catch (InspectionException error) when (error.Code == "unsupported_encoding") { return new RepositoryFileContent(null, 0); }
            if (text.Contains('\0')) return new RepositoryFileContent(null, 0);
            var lines = text.Count(character => character == '\n') + (text.Length > 0 && text[^1] != '\n' ? 1 : 0);
            return new RepositoryFileContent(text, lines);
        }, token);

    public Task<IReadOnlyList<BlameLine>> BlameAsync(RepositoryTree tree, string path, int first, int count, CancellationToken token = default) =>
        Task.Run<IReadOnlyList<BlameLine>>(async () =>
        {
            FileObject(tree, path);
            if (first is < 1 or > TextPreview.ByteLimit || count is < 1 or > 100)
                throw new InspectionException("invalid_blame_range", "Request 1 to 100 lines within the text preview limit.");
            var range = FormattableString.Invariant($"{first},{first + count - 1}");
            var result = await RunHistoricalAsync(tree.Root, ["-c", "mailmap.file=", "-c", "mailmap.blob=", "blame",
                "--line-porcelain", "--encoding=UTF-8", "--no-textconv", "--ignore-revs-file=", "-L", range, tree.CommitId, "--", path], token);
            var lines = new List<BlameLine>();
            using var reader = new StringReader(result.Output);
            while (reader.ReadLine() is { } line)
            {
                var fields = line.Split(' ');
                if (fields.Length is not (3 or 4) || !RevisionEndpoints.IsCommitId(fields[0]) ||
                    !int.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out var number) ||
                    number != first + lines.Count || lines.Count >= count)
                    throw InvalidFileOutput();
                string author = "", date = "", summary = "";
                while (reader.ReadLine() is { } metadata)
                {
                    if (metadata.StartsWith("author ", StringComparison.Ordinal)) author = metadata[7..];
                    else if (metadata.StartsWith("summary ", StringComparison.Ordinal)) summary = metadata[8..];
                    else if (metadata.StartsWith("author-time ", StringComparison.Ordinal) &&
                        long.TryParse(metadata.AsSpan(12), NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds) &&
                        seconds is >= -62135596800 and <= 253402300799)
                        date = DateTimeOffset.FromUnixTimeSeconds(seconds).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    else if (metadata.StartsWith('\t'))
                    {
                        lines.Add(new(number, fields[0], author, date, summary, metadata[1..]));
                        break;
                    }
                }
                if (lines.Count != number - first + 1) throw InvalidFileOutput();
            }
            return lines;
        }, token);

    private static string FileObject(RepositoryTree tree, string? path)
    {
        if (!Path.IsPathFullyQualified(tree.Root) || !RevisionEndpoints.IsCommitId(tree.CommitId)) throw InvalidFileOutput();
        return path is null ? tree.CommitId : tree.CommitId + ":" + RevisionPath.Normalize(tree.Root, path);
    }

    private static InspectionException InvalidFileOutput() => new("invalid_git_output", "Git returned unsupported repository file data.");
}
