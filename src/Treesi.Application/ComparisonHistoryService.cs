using Treesi.Domain;

namespace Treesi.Application;

public interface IComparisonHistoryService
{
    Task<ComparisonHistoryPage> ReadAsync(ComparisonHistoryQuery query, CancellationToken cancellationToken = default);
}

public interface IComparisonHistoryReader
{
    Task<ComparisonHistoryPage> ReadComparisonHistoryAsync(ComparisonHistoryQuery query, CancellationToken cancellationToken = default);
}

public sealed class ComparisonHistoryService(IComparisonHistoryReader reader) : IComparisonHistoryService
{
    public async Task<ComparisonHistoryPage> ReadAsync(ComparisonHistoryQuery query, CancellationToken cancellationToken = default)
    {
        query.Validate();
        var page = await reader.ReadComparisonHistoryAsync(query, cancellationToken);
        if (page.Endpoints != query.Endpoints || page.Offset != query.Offset || page.Limit != query.Limit || page.Items.Count > query.Limit
            || page.Items.Any(item => !RevisionEndpoints.IsCommitId(item.CommitId)) || page.Items.Select(item => item.CommitId).Distinct(StringComparer.Ordinal).Count() != page.Items.Count
            || page.NextOffset is not null && (page.Items.Count != query.Limit || page.NextOffset != query.Offset + query.Limit || page.NextOffset > HistoryQuery.MaximumOffset))
            throw new InspectionException("invalid_comparison_page", "The provider returned a different or invalid comparison commit page.");
        return page;
    }
}

public sealed class InstrumentedComparisonHistoryService(IComparisonHistoryService inner) : IComparisonHistoryService
{
    public Task<ComparisonHistoryPage> ReadAsync(ComparisonHistoryQuery query, CancellationToken cancellationToken = default) =>
        InstrumentedInspectionService.MeasureAsync("comparison-history", () => inner.ReadAsync(query, cancellationToken));
}
