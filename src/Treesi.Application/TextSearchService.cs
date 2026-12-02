using Treesi.Domain;

namespace Treesi.Application;

public interface ITextSearchService
{
    Task<TextSearchResult> SearchAsync(string repository, TextSearchQuery query, CancellationToken cancellationToken = default);
    /// <summary>Reads a file as it is on disk now, for previewing a working-copy match.</summary>
    Task<RepositoryFileContent> ReadWorkingFileAsync(string repository, string path, CancellationToken cancellationToken = default);
}

/// <summary>Provider port that searches file contents and reads working files inside a repository.</summary>
public interface ITextSearchReader
{
    Task<TextSearchResult> SearchTextAsync(string repository, TextSearchQuery query, CancellationToken cancellationToken = default);
    Task<RepositoryFileContent> ReadWorkingFileAsync(string repository, string path, CancellationToken cancellationToken = default);
}

public sealed class TextSearchService(ITextSearchReader reader) : ITextSearchService
{
    public async Task<TextSearchResult> SearchAsync(string repository, TextSearchQuery query, CancellationToken cancellationToken = default)
    {
        query.Validate(repository);
        var result = await reader.SearchTextAsync(repository, query, cancellationToken);
        if (!Path.IsPathFullyQualified(result.Root) || result.Text != query.Text || result.Source != query.Source || result.Matches.Count > query.Limit
            || (query.Source == TextSearchSource.Committed) != RevisionEndpoints.IsCommitId(result.CommitId)
            || result.Matches.Any(match => match.Line < 1 || match.Column < 1 || !IsRepositoryPath(result.Root, match.Path)))
            throw new InspectionException("invalid_text_search", "The provider returned a different or invalid text search.");
        return result;
    }

    public Task<RepositoryFileContent> ReadWorkingFileAsync(string repository, string path, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(repository) || !Path.IsPathFullyQualified(repository)) throw new InspectionException("invalid_path", "Choose a local repository.");
        RevisionPath.Normalize(Path.GetFullPath(repository), path);
        return reader.ReadWorkingFileAsync(repository, path, cancellationToken);
    }

    private static bool IsRepositoryPath(string root, string path)
    {
        try { RevisionPath.Normalize(root, path); return true; }
        catch (InspectionException) { return false; }
    }
}

public sealed class InstrumentedTextSearchService(ITextSearchService inner) : ITextSearchService
{
    public Task<TextSearchResult> SearchAsync(string repository, TextSearchQuery query, CancellationToken cancellationToken = default) =>
        InstrumentedInspectionService.MeasureAsync("search-text", () => inner.SearchAsync(repository, query, cancellationToken));
    public Task<RepositoryFileContent> ReadWorkingFileAsync(string repository, string path, CancellationToken cancellationToken = default) =>
        InstrumentedInspectionService.MeasureAsync("read-working-file", () => inner.ReadWorkingFileAsync(repository, path, cancellationToken));
}
