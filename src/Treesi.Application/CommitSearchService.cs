using Treesi.Domain;

namespace Treesi.Application;

public interface ICommitSearchService
{
    Task<CommitSearchResult> SearchAsync(string repository, CommitSearchQuery query, CancellationToken cancellationToken = default);
}

/// <summary>Provider port that searches commit messages, authors and IDs across a repository's history.</summary>
public interface ICommitSearchReader
{
    Task<CommitSearchResult> SearchCommitsAsync(string repository, CommitSearchQuery query, CancellationToken cancellationToken = default);
}

public sealed class CommitSearchService(ICommitSearchReader reader) : ICommitSearchService
{
    public async Task<CommitSearchResult> SearchAsync(string repository, CommitSearchQuery query, CancellationToken cancellationToken = default)
    {
        query.Validate(repository);
        var result = await reader.SearchCommitsAsync(repository, query, cancellationToken);
        if (!Path.IsPathFullyQualified(result.Root) || result.Text != query.Text || result.Scope != query.Scope || result.Items.Count > query.Limit
            || result.Items.Any(item => !RevisionEndpoints.IsCommitId(item.CommitId)) || result.Items.DistinctBy(item => item.CommitId).Count() != result.Items.Count)
            throw new InspectionException("invalid_commit_search", "The provider returned a different or invalid commit search.");
        return result;
    }
}

public sealed class InstrumentedCommitSearchService(ICommitSearchService inner) : ICommitSearchService
{
    public Task<CommitSearchResult> SearchAsync(string repository, CommitSearchQuery query, CancellationToken cancellationToken = default) =>
        InstrumentedInspectionService.MeasureAsync("search-commits", () => inner.SearchAsync(repository, query, cancellationToken));
}
