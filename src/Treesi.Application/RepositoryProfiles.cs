namespace Treesi.Application;

public sealed record RepositoryTechnology(string Id, string Name);
public sealed record RepositoryProfile(IReadOnlyList<RepositoryTechnology> Technologies);

public interface IRepositoryProfileReader
{
    Task<RepositoryProfile> ReadAsync(string root, CancellationToken cancellationToken = default);
}
