using System.Globalization;
using Treesi.Application;
using Treesi.Domain;

namespace Treesi.Git;

public sealed partial class GitInspector : ICommitSearchReader
{
    private const string SummaryFormat = "--format=format:%H%x00%an%x00%aI%x00%s";

    /// <summary>
    /// Searches commit messages and authors as literal, case-insensitive text, and resolves the text as a commit ID when it
    /// looks like one. Reads only; never fetches, touches the index or the working tree.
    /// </summary>
    public async Task<CommitSearchResult> SearchCommitsAsync(string repository, CommitSearchQuery query, CancellationToken cancellationToken = default)
    {
        query.Validate(repository);
        var root = await FindRevisionRootAsync(repository, cancellationToken);
        var found = new List<(CommitSummary Commit, DateTimeOffset When)>();
        if (query.LooksLikeCommitId)
        {
            var id = await _git.RunAsync(root, ["--no-replace-objects", "rev-parse", "--verify", "--quiet", "--end-of-options", query.Text.Trim() + "^{commit}"], cancellationToken);
            if (id.ExitCode == 0 && RevisionEndpoints.IsCommitId(id.Output.Trim()))
                found.AddRange(await SearchLogAsync(root, ["--max-count=1", id.Output.Trim()], cancellationToken));
        }
        string[] scope = query.Scope == CommitSearchScope.CurrentBranch ? ["HEAD"] : ["--branches", "--tags", "--remotes"];
        if (query.Scope == CommitSearchScope.CurrentBranch && (await _git.RunAsync(root, ["--no-replace-objects", "rev-parse", "--verify", "--quiet", "HEAD^{commit}"], cancellationToken)).ExitCode != 0)
            scope = [];
        var more = false;
        if (scope.Length > 0)
            foreach (var filter in new[] { "--grep=" + query.Text, "--author=" + query.Text })
            {
                var matches = await SearchLogAsync(root, ["--fixed-strings", "--regexp-ignore-case", filter,
                    "--max-count=" + (query.Limit + 1).ToString(CultureInfo.InvariantCulture), .. scope], cancellationToken);
                more |= matches.Count > query.Limit;
                found.AddRange(matches);
            }
        var unique = found.DistinctBy(item => item.Commit.CommitId).ToList();
        // A commit found by ID stays first; the rest are newest first.
        var byId = query.LooksLikeCommitId && unique.Count > 0 && unique[0].Commit.CommitId.StartsWith(query.Text.Trim(), StringComparison.OrdinalIgnoreCase) ? unique[0] : default;
        var ordered = unique.Where(item => item != byId).OrderByDescending(item => item.When).ToList();
        if (byId.Commit is not null) ordered.Insert(0, byId);
        more |= ordered.Count > query.Limit;
        return new(root, query.Text, query.Scope, ordered.Take(query.Limit).Select(item => item.Commit).ToArray(), more);
    }

    private async Task<List<(CommitSummary Commit, DateTimeOffset When)>> SearchLogAsync(string root, IEnumerable<string> filters, CancellationToken token)
    {
        var result = await RunHistoricalAsync(root, ["log", "--no-decorate", "--no-notes", "--no-show-signature", "--no-use-mailmap", "--encoding=UTF-8",
            SummaryFormat, "-z", "--no-patch", .. filters, "--"], token);
        var fields = result.Output.Length == 0 ? [] : result.Output.Split('\0');
        if (fields.Length % 4 != 0) throw new InspectionException("invalid_git_output", "Git returned incomplete commit search records.");
        var items = new List<(CommitSummary, DateTimeOffset)>();
        for (var index = 0; index < fields.Length; index += 4)
        {
            if (!RevisionEndpoints.IsCommitId(fields[index]) || !DateTimeOffset.TryParse(fields[index + 2], CultureInfo.InvariantCulture, DateTimeStyles.None, out var when))
                throw new InspectionException("invalid_git_output", "Git returned an invalid commit search record.");
            items.Add((new(fields[index], fields[index + 3], fields[index + 1], fields[index + 2]), when));
        }
        return items;
    }
}
