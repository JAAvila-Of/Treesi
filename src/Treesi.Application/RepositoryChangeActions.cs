using Treesi.Domain;

namespace Treesi.Application;

public sealed record StashedChanges(string Id, string BaseRevision, string Summary, bool IncludesUntracked);

public interface IRepositoryChangeActions
{
    Task ChangeBlockAsync(RepositoryWriteTarget target, FileDiff diff, int hunk, int change, CancellationToken token);
    Task<IReadOnlyList<StashedChanges>> ReadStashesAsync(RepositoryWriteTarget target, CancellationToken token);
    Task SaveStashAsync(RepositoryWriteTarget target, string message, CancellationToken token);
    Task ApplyStashAsync(RepositoryWriteTarget target, string entryId, CancellationToken token);
}
