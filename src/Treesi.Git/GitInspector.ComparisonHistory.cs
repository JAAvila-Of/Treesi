using System.Globalization;
using Treesi.Application;
using Treesi.Domain;

namespace Treesi.Git;

public sealed partial class GitInspector : IComparisonHistoryReader
{
    public async Task<ComparisonHistoryPage> ReadComparisonHistoryAsync(ComparisonHistoryQuery query, CancellationToken cancellationToken = default)
    {
        query.Validate();
        var endpoints = query.Endpoints;
        await CheckRevisionEndpointsAsync(endpoints, cancellationToken);
        var args = new List<string> { "log", "--topo-order", "--no-decorate", "--no-notes", "--no-show-signature", "--no-use-mailmap", "--encoding=UTF-8",
            "--format=format:%H%x00%an%x00%aI%x00%s", "-z", "--no-patch", "--max-count=" + (query.Limit + 1).ToString(CultureInfo.InvariantCulture),
            "--skip=" + query.Offset.ToString(CultureInfo.InvariantCulture), endpoints.TargetCommitId };
        if (!endpoints.IsRootComparison) args.AddRange(["--not", endpoints.EffectiveBaseCommitId]);
        args.Add("--");
        var result = await RunHistoricalAsync(endpoints.Root, args, cancellationToken);
        var fields = result.Output.Length == 0 ? [] : result.Output.Split('\0');
        if (fields.Length % 4 != 0) throw new InspectionException("invalid_git_output", "Git returned incomplete comparison history records.");
        var items = new List<CommitSummary>();
        for (var index = 0; index < fields.Length; index += 4)
        {
            if (!RevisionEndpoints.IsCommitId(fields[index])) throw new InspectionException("invalid_git_output", "Git returned an invalid comparison commit identity.");
            items.Add(new(fields[index], fields[index + 3], fields[index + 1], fields[index + 2]));
        }
        return new(endpoints, query.Offset, query.Limit, items.Take(query.Limit).ToArray(), items.Count > query.Limit && query.Offset + query.Limit <= HistoryQuery.MaximumOffset ? query.Offset + query.Limit : null);
    }
}
