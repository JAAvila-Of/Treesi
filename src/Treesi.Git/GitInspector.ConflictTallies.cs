using System.Collections.Concurrent;
using System.Text;
using Treesi.Application;
using Treesi.Domain;

namespace Treesi.Git;

public sealed partial class GitInspector
{
    // Far more conflicted files than a session sees at once; past it the counts are simply read again.
    private const int ConflictTallyLimit = 4096;
    // Each model runs several Git processes of its own.
    private const int ConflictModelReadsAtOnce = 2;

    // The count each file's model gave, kept with the state it was read from: while that state holds, so does the count. A
    // null count is a file without a model (binary, unsupported), which would otherwise be read again on every call.
    private readonly ConcurrentDictionary<(string Root, string Path), (ConflictFingerprint Fingerprint, int? Conflicts)> _conflictTallies = new();

    public async Task<IReadOnlyList<ConflictTally>> CountConflictsAsync(RepositoryWriteTarget target, IReadOnlyList<string> paths, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (paths.Count == 0) return [];
        // Only reads happen here, so the write gate is not taken; the target is still checked the way a write scope checks a read.
        var (root, gitDirectory) = await OpenReadScopeAsync(target, token);
        var states = await ReadConflictStatesAsync(root, gitDirectory, paths, token);
        var tallies = new ConflictTally?[states.Count];
        var misses = new List<int>();
        for (var index = 0; index < states.Count; index++)
        {
            var (path, state) = states[index];
            if (!_conflictTallies.TryGetValue((root, path), out var kept) || kept.Fingerprint != state.Fingerprint) misses.Add(index);
            else if (kept.Conflicts is { } conflicts) tallies[index] = new(path, kept.Fingerprint, conflicts);
        }

        await Parallel.ForEachAsync(misses, new ParallelOptions { MaxDegreeOfParallelism = ConflictModelReadsAtOnce, CancellationToken = token },
            async (index, work) =>
            {
                var (path, state) = states[index];
                ConflictModelOutcome outcome;
                // One file Git cannot read leaves only that file uncounted. Its failure is not kept, so the next call tries again.
                try { outcome = await ReadConflictModelOutcomeAsync(root, path, work, gitDirectory, target, state); }
                catch (InspectionException) { return; }
                // Only what follows from the conflict itself is kept; a file held open, or one that changed between being hashed
                // and being read, is read again next time.
                if (outcome.LastsFor(state.Fingerprint)) Remember(root, path, state.Fingerprint, outcome.Model?.Model.ConflictCount);
                if (outcome.Model is { } conflict) tallies[index] = new(path, conflict.Fingerprint, conflict.Model.ConflictCount);
            });
        return [.. tallies.OfType<ConflictTally>()];
    }

    private void Remember(string root, string path, ConflictFingerprint fingerprint, int? conflicts)
    {
        if (_conflictTallies.Count >= ConflictTallyLimit) _conflictTallies.Clear();
        _conflictTallies[(root, path)] = (fingerprint, conflicts);
    }

    // Each listed file's conflict state exactly as ReadConflictEntriesAsync reads it alone, from one read of the operation's
    // head, one `ls-files` and one `hash-object` for the whole list. A file without regular current and incoming versions,
    // or whose working file is missing, a link or a directory, has no model and is left out.
    private async Task<List<(string Path, ConflictState State)>> ReadConflictStatesAsync(string root, string gitDirectory,
        IReadOnlyList<string> paths, CancellationToken token)
    {
        var wanted = new List<string>(paths.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in paths)
        {
            string valid;
            try { valid = ValidateWritePath(root, path, allowDirectory: true); }
            catch (InspectionException error) when (error.Code == "unsupported_link") { continue; }
            // A submodule's pointer conflicts like a file, but its path is a directory: like a link, only it has no count.
            if (Directory.Exists(Path.Combine(root, valid))) continue;
            if (seen.Add(valid)) wanted.Add(valid);
        }
        if (wanted.Count == 0) return [];

        var operation = await ReadConflictOperationAsync(root, gitDirectory, token);
        var headRead = ReadIncomingHeadAsync(root, operation, gitDirectory, token);
        var entriesRead = RunAsync(root, ["ls-files", "-u", "-z"], token);
        await Settled(headRead, entriesRead);
        if (await headRead is not { } head) return [];
        var entries = await SplitConflictEntriesAsync(root, wanted, (await entriesRead).Output, token);

        var candidates = new List<(string Path, ConflictVersion? Base, ConflictVersion Current, ConflictVersion Incoming)>();
        foreach (var path in wanted)
        {
            var (@base, current, incoming) = ParseConflictVersions(path, entries[path]);
            var full = Path.Combine(root, path);
            if (current is not null && incoming is not null && File.Exists(full) && !IsLink(full)) candidates.Add((path, @base, current, incoming));
        }
        var working = await HashWorkingFilesAsync(root, [.. candidates.Select(candidate => candidate.Path)], token);
        var states = new List<(string Path, ConflictState State)>(candidates.Count);
        foreach (var (path, @base, current, incoming) in candidates)
            if (working.TryGetValue(path, out var id))
                states.Add((path, new ConflictState(new ConflictFingerprint(head, entries[path], id), operation, @base, current, incoming)));
        return states;
    }

    // Each file's records as `ls-files -u -z -- <path>` would list them, taken from the records of the whole index. A plain
    // pathspec also matches whatever lies under a directory of that name; a path with wildcards or pathspec magic is left to
    // Git itself, since its matches cannot be told from the name alone.
    private async Task<Dictionary<string, string>> SplitConflictEntriesAsync(string root, List<string> paths, string output, CancellationToken token)
    {
        var records = paths.Where(path => !IsPathspecPattern(path)).ToDictionary(path => path, _ => new StringBuilder(), StringComparer.Ordinal);
        foreach (var record in output.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var tab = record.IndexOf('\t');
            if (tab < 0) continue;
            var path = record[(tab + 1)..];
            if (records.TryGetValue(path, out var own)) own.Append(record).Append('\0');
            for (var slash = path.IndexOf('/'); slash > 0; slash = path.IndexOf('/', slash + 1))
                if (records.TryGetValue(path[..slash], out var parent)) parent.Append(record).Append('\0');
        }
        var entries = records.ToDictionary(item => item.Key, item => item.Value.ToString(), StringComparer.Ordinal);
        foreach (var path in paths.Where(IsPathspecPattern))
            entries[path] = (await RunAsync(root, ["ls-files", "-u", "-z", "--", path], token)).Output;
        return entries;
    }

    private static bool IsPathspecPattern(string path) => path.StartsWith(':') || path.AsSpan().IndexOfAny("*?[\\") >= 0;

    // Each working file's blob id as `hash-object --no-filters -- <path>` gives it, from one process for the list. A file
    // that cannot be opened (held by another program, or gone) is left out, as the editor falls back for it.
    private async Task<Dictionary<string, string>> HashWorkingFilesAsync(string root, List<string> paths, CancellationToken token)
    {
        var ids = new Dictionary<string, string>(StringComparer.Ordinal);
        // --stdin-paths takes one path per line and unquotes a line that starts with a quote, so such paths go one by one.
        var listed = paths.Where(path => path.IndexOfAny(['\n', '\r']) < 0 && !path.StartsWith('"')).ToList();
        foreach (var path in paths.Except(listed, StringComparer.Ordinal))
        {
            try { ids[path] = (await RunAsync(root, ["hash-object", "--no-filters", "--", path], token)).Output.Trim(); }
            catch (InspectionException error) when (error.Code == "git_failed" && !CanOpenForReading(Path.Combine(root, path))) { }
        }

        for (var retried = false; listed.Count > 0; retried = true)
        {
            var result = await _git.RunAsync(root, ["hash-object", "--no-filters", "--stdin-paths"], token, string.Join('\n', listed) + "\n");
            var lines = result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Trim()).ToArray();
            if (result.ExitCode == 0 && lines.Length == listed.Count && lines.All(RevisionEndpoints.IsCommitId))
            {
                for (var index = 0; index < lines.Length; index++) ids[listed[index]] = lines[index];
                break;
            }
            // Git stops at the first file it cannot read, so the files that cannot be opened are dropped and the rest hashed again.
            var readable = listed.Where(path => CanOpenForReading(Path.Combine(root, path))).ToList();
            if (retried || readable.Count == listed.Count)
                throw new InspectionException("git_failed", "Git could not complete this inspection. Check that the path is a trusted, accessible Git working tree.");
            listed = readable;
        }
        return ids;
    }
}
