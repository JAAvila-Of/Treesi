namespace Treesi.Domain;

public sealed record ComparisonHistoryQuery(RevisionEndpoints Endpoints, int Offset = 0, int Limit = 50)
{
    public void Validate()
    {
        Endpoints.Validate();
        if (Offset is < 0 or > HistoryQuery.MaximumOffset || Limit is < 1 or > HistoryQuery.MaximumPageSize)
            throw new InspectionException("invalid_comparison_page", "Comparison history contains 1 to 50 commits per page, with an offset up to 10,000.");
    }
}

public sealed record ComparisonHistoryPage(RevisionEndpoints Endpoints, int Offset, int Limit, IReadOnlyList<CommitSummary> Items, int? NextOffset, string ContentTrust = "untrusted");
