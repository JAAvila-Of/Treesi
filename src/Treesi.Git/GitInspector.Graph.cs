using System.Globalization;
using Treesi.Application;
using Treesi.Domain;

namespace Treesi.Git;

public sealed partial class GitInspector : IGraphReader
{
    public Task<CommitGraphPage> ReadGraphAsync(string repository, GraphQuery query, CancellationToken cancellationToken = default) =>
        Task.Run(() => ReadGraphCoreAsync(repository, query, cancellationToken), cancellationToken);

    private async Task<CommitGraphPage> ReadGraphCoreAsync(string repository, GraphQuery query, CancellationToken cancellationToken)
    {
        query.Validate(repository);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(commandTimeout ?? TimeSpan.FromSeconds(15));
        try
        {
            var token = deadline.Token;
            var root = await FindRevisionRootAsync(repository, token);
            var initialHead = query.Scope is null && query.Reference == "HEAD";
            var scope = query.Scope ?? (initialHead
                ? await ReadHeadScopeAsync(root, token)
                : await ReadGraphScopeAsync(root, query.Reference, token));
            var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            if (!comparer.Equals(root, scope.Root)) throw new InspectionException("invalid_graph", "The pinned graph belongs to another working tree.");
            var shallow = (await RunHistoricalAsync(root, ["rev-parse", "--is-shallow-repository"], token)).Output.Trim() == "true";
            if (scope.Tips.Count == 0)
            {
                if (initialHead && !query.DeferReferences) scope = await EnrichHeadScopeAsync(scope, deadline.Token, cancellationToken);
                return new(scope, [], query.Limit, false, shallow);
            }
            var args = new List<string> { "log", "--topo-order", "--no-decorate", "--no-notes", "--no-show-signature", "--no-use-mailmap", "--encoding=UTF-8",
                "--no-patch", "--max-count=" + (query.Limit + 1).ToString(CultureInfo.InvariantCulture) };
            // Raw commit headers retain the true parents at shallow boundaries.
            if (shallow) args.Add("--format=raw");
            else args.AddRange(["--format=format:%H%x00%P%x00%an%x00%at%x00%s", "-z"]);
            args.AddRange(scope.Tips); args.Add("--");
            var output = (await RunHistoricalAsync(root, args, token)).Output;
            var commits = shallow ? ParseRawGraph(output) : ParseCompactGraph(output);
            if (initialHead && !query.DeferReferences) scope = await EnrichHeadScopeAsync(scope, deadline.Token, cancellationToken);
            return new(scope, commits.Take(query.Limit).ToArray(), query.Limit, commits.Count > query.Limit, shallow);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new InspectionException("timeout", query.Reference == "HEAD"
                ? "Reading the current branch took too long. Refresh the graph to try again."
                : "Reading this graph scope took too long. Refresh or choose a narrower reference.");
        }
    }

    public async Task<GraphScope?> ReadGraphReferencesAsync(GraphScope seed, CancellationToken cancellationToken = default)
    {
        var root = await FindRevisionRootAsync(seed.Root, cancellationToken).ConfigureAwait(false);
        if (root != seed.Root) throw new InspectionException("invalid_graph", "References belong to a different working tree.");
        try
        {
            // Deferred catalogs enrich badges and navigation for the same pinned history.
            var scope = await ReadGraphScopeAsync(root, "HEAD", cancellationToken, seed).ConfigureAwait(false);
            return scope with { Reference = seed.Reference };
        }
        catch (InspectionException error) when (error.Code is "timeout" or "output_limit" or "invalid_git_output" or "revision_unavailable")
        {
            // Keep local branch navigation even when object metadata for tags or remotes is too slow.
            var refs = await ReferencesAsync(root, cancellationToken).ConfigureAwait(false);
            var branches = refs.Items.Where(item => item.Kind == "branch").Select(item => new GraphReference(item.Name, item.ObjectId, item.Kind));
            return seed with
            {
                References = seed.References.Concat(branches).DistinctBy(item => item.Name, StringComparer.Ordinal)
                    .Take(GraphQuery.MaximumReferences).ToArray(),
                ReferencesLimited = true,
            };
        }
    }

    private async Task<GraphScope> ReadHeadScopeAsync(string root, CancellationToken token)
    {
        var head = await ReadHeadAsync(root, token);
        if (head.CommitId is not { } id) return new(root, [], [], "HEAD");
        IReadOnlyList<GraphReference> refs = head.Branch is { } branch
            ? [new("HEAD", id, "head"), new(branch, id, "branch", true)] : [new("HEAD", id, "head")];
        return new(root, [id], refs, "HEAD");
    }

    /// <summary>Reads the checked-out commit and local branch without changing the repository.</summary>
    private async Task<CheckedOutRevision> ReadHeadAsync(string root, CancellationToken token)
    {
        var head = await _git.RunAsync(root, ["--no-replace-objects", "rev-parse", "--verify", "--end-of-options", "HEAD^{commit}"], token);
        var symbolic = await _git.RunAsync(root, ["--no-replace-objects", "symbolic-ref", "-q", "HEAD"], token);
        if (head.ExitCode != 0 && symbolic.ExitCode != 0)
            throw new InspectionException("revision_not_found", "HEAD does not resolve to an available local commit.");
        var branch = symbolic.Output.TrimEnd('\r', '\n');
        var local = symbolic.ExitCode == 0 && branch.StartsWith("refs/heads/", StringComparison.Ordinal)
            && branch.Length <= 1024 && !branch.Any(char.IsControl) ? branch : null;
        return new(local, head.ExitCode == 0 ? ParseCommitId(head.Output) : null);
    }

    private async Task<GraphScope> EnrichHeadScopeAsync(GraphScope head, CancellationToken deadline, CancellationToken cancellationToken)
    {
        using var references = CancellationTokenSource.CreateLinkedTokenSource(deadline);
        references.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            return await ReadGraphScopeAsync(head.Root, head.Reference, references.Token, head);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
        catch (InspectionException error) when (error.Code is "timeout" or "output_limit" or "revision_unavailable" or "invalid_git_output") { }
        cancellationToken.ThrowIfCancellationRequested();
        return head with { ReferencesLimited = true };
    }

    private async Task<GraphScope> ReadGraphScopeAsync(string root, string? reference, CancellationToken token, GraphScope? startingHead = null)
    {
        const string format = "--format=%(refname)%00%(objectname)%00%(objecttype)%00%(*objectname)%00%(*objecttype)%00%(HEAD)%00";
        var output = (await RunHistoricalAsync(root, ["for-each-ref", "--count=201", "--sort=refname", format, "refs/heads/", "refs/remotes/", "refs/tags/"], token)).Output;
        var (candidates, limited) = ParseGraphReferences(output, GraphQuery.MaximumReferences);
        var recentTags = limited ? await ReadSupplementalTagsAsync(root, format, token) : [];
        var head = startingHead ?? await ReadHeadScopeAsync(root, token);
        var refs = head.References.ToList();
        var included = refs.Select(item => item.Name).ToHashSet(StringComparer.Ordinal);
        var pools = new[]
        {
            candidates.Where(item => item.Kind == "branch").Select(item => item with { IsCurrent = false }).ToArray(),
            recentTags.Concat(candidates.Where(item => item.Kind == "tag")).DistinctBy(item => item.Name, StringComparer.Ordinal).ToArray(),
            candidates.Where(item => item.Kind == "remote").ToArray()
        };
        for (var index = 0; index < pools.Max(pool => pool.Length); index++)
            foreach (var pool in pools)
            {
                if (index >= pool.Length) continue;
                if (!included.Add(pool[index].Name)) continue;
                if (refs.Count == GraphQuery.MaximumReferences) { limited = true; continue; }
                refs.Add(pool[index]);
            }
        var tips = reference is null ? refs.Select(item => item.CommitId).Distinct(StringComparer.Ordinal).ToArray()
            : reference == "HEAD" ? head.Tips : [await ResolveCommitAsync(root, reference, token)];
        return new(root, tips, refs.ToArray(), reference, limited);
    }

    private async Task<IReadOnlyList<GraphReference>> ReadSupplementalTagsAsync(string root, string format, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            var result = await RunHistoricalAsync(root, ["for-each-ref", "--count=33", "--sort=-creatordate", format, "refs/tags/"], deadline.Token);
            return ParseGraphReferences(result.Output, 32).References;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return [];
        }
        catch (InspectionException error) when (error.Code is "timeout" or "output_limit" or "invalid_git_output" or "revision_unavailable")
        {
            return [];
        }
    }

    private static (IReadOnlyList<GraphReference> References, bool Limited) ParseGraphReferences(string output, int maximum)
    {
        var refs = new List<GraphReference>(); var limited = false;
        var fields = output.Split('\0');
        if (fields.Length % 6 != 1 || fields[^1] is not ("" or "\n")) throw GraphOutput();
        for (var i = 0; i + 5 < fields.Length; i += 6)
        {
            var name = fields[i].TrimStart('\n');
            var kind = name.StartsWith("refs/heads/", StringComparison.Ordinal) ? "branch" : name.StartsWith("refs/remotes/", StringComparison.Ordinal) ? "remote" : name.StartsWith("refs/tags/", StringComparison.Ordinal) ? "tag" : throw GraphOutput();
            var id = fields[i + 2] == "commit" ? fields[i + 1] : fields[i + 2] == "tag" && fields[i + 4] == "commit" ? fields[i + 3] : null;
            if (id is null) { limited = true; continue; }
            if (!RevisionEndpoints.IsCommitId(id) || name.Length > 1024 || name.Any(char.IsControl) || fields[i + 5] is not ("*" or " ")) throw GraphOutput();
            if (refs.Count == maximum) { limited = true; continue; }
            refs.Add(new(name, id, kind, fields[i + 5] == "*"));
        }
        return (refs, limited);
    }

    private static IReadOnlyList<GraphCommit> ParseCompactGraph(string output)
    {
        if (output.Length == 0) return [];
        var fields = output.Split('\0');
        if (fields.Length % 5 != 0) throw GraphOutput();
        var commits = new GraphCommit[fields.Length / 5];
        for (var index = 0; index < commits.Length; index++)
        {
            var offset = index * 5;
            var id = fields[offset];
            var parents = fields[offset + 1].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (!RevisionEndpoints.IsCommitId(id) || parents.Length > GraphQuery.MaximumParents ||
                parents.Any(parent => !RevisionEndpoints.IsCommitId(parent))) throw GraphOutput();
            commits[index] = new(id, parents, fields[offset + 4], fields[offset + 2], GraphDate(fields[offset + 3]));
        }
        return commits;
    }

    private static string GraphDate(ReadOnlySpan<char> timestamp)
    {
        if (!long.TryParse(timestamp, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds)) throw GraphOutput();
        try { return DateTimeOffset.FromUnixTimeSeconds(seconds).ToString("O", CultureInfo.InvariantCulture); }
        catch (ArgumentOutOfRangeException) { throw GraphOutput(); }
    }

    private static IReadOnlyList<GraphCommit> ParseRawGraph(string output)
    {
        if (output.Contains('\0')) throw GraphOutput();
        var lines = output.Split('\n'); var commits = new List<GraphCommit>(); var index = 0;
        while (index < lines.Length)
        {
            while (index < lines.Length && lines[index].Length == 0) index++;
            if (index == lines.Length) break;
            if (!lines[index].StartsWith("commit ", StringComparison.Ordinal)) throw GraphOutput();
            var id = lines[index++][7..]; if (!RevisionEndpoints.IsCommitId(id)) throw GraphOutput();
            var parents = new List<string>(); string? author = null;
            while (index < lines.Length && lines[index].Length != 0)
            {
                var line = lines[index++];
                if (line.StartsWith("parent ", StringComparison.Ordinal)) parents.Add(line[7..]);
                if (line.StartsWith("author ", StringComparison.Ordinal)) author = line[7..];
            }
            if (author is null || parents.Count > GraphQuery.MaximumParents || parents.Any(parent => !RevisionEndpoints.IsCommitId(parent))) throw GraphOutput();
            var lastSpace = author.LastIndexOf(' '); var timeSpace = lastSpace > 0 ? author.LastIndexOf(' ', lastSpace - 1) : -1;
            if (timeSpace < 0) throw GraphOutput();
            var date = GraphDate(author.AsSpan(timeSpace + 1, lastSpace - timeSpace - 1));
            var identity = author[..timeSpace]; var email = identity.LastIndexOf(" <", StringComparison.Ordinal);
            var name = email >= 0 ? identity[..email] : identity;
            var subject = "";
            while (index < lines.Length && !lines[index].StartsWith("commit ", StringComparison.Ordinal))
            {
                var line = lines[index++];
                if (line.Length == 0) continue;
                if (!line.StartsWith("    ", StringComparison.Ordinal)) throw GraphOutput();
                if (subject.Length == 0 && !string.IsNullOrWhiteSpace(line[4..])) subject = line[4..].Trim();
            }
            commits.Add(new(id, parents.ToArray(), subject, name, date));
        }
        return commits;
    }

    private static InspectionException GraphOutput() => new("invalid_git_output", "Git returned unsupported or incomplete graph metadata.");
}
