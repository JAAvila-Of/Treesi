using Treesi.Domain;

namespace Treesi.Application;

// Driving port for desktop, CLI, and future tool protocol adapters.
public interface IInspectionService
{
    Task<RepositorySnapshot> OpenForHistoryAsync(string path, CancellationToken cancellationToken = default) => InspectAsync(path, cancellationToken);
    Task<RepositorySnapshot> InspectAsync(string path, CancellationToken cancellationToken = default);
    Task<FileDiff> DiffAsync(string repository, string path, Comparison comparison, CancellationToken cancellationToken = default, DiffOptions? options = null);
    Task<RepositoryOperationState> ReadOperationAsync(string root, CancellationToken cancellationToken = default) => Task.FromResult(RepositoryOperationState.None);

    Task<ConflictModel?> ReadConflictModelAsync(string root, string path, CancellationToken cancellationToken = default) =>
        throw new InspectionException("unsupported_conflict", "This host cannot read conflict models.");
}

// Driven port implemented by a version-control provider.
public interface IRepositoryReader
{
    Task<RepositorySnapshot> OpenForHistoryAsync(string path, CancellationToken cancellationToken = default) => InspectAsync(path, cancellationToken);
    Task<RepositorySnapshot> InspectAsync(string path, CancellationToken cancellationToken = default);
    Task<FileDiff> DiffAsync(string repository, string path, Comparison comparison, CancellationToken cancellationToken = default, DiffOptions? options = null);
    Task<RepositoryOperationState> ReadOperationAsync(string root, CancellationToken cancellationToken = default) => Task.FromResult(RepositoryOperationState.None);

    /// <summary>Reads a conflicted file's merge model without the write gate; null when the file is unsupported.</summary>
    Task<ConflictModel?> ReadConflictModelAsync(string root, string path, CancellationToken cancellationToken = default) =>
        throw new InspectionException("unsupported_conflict", "This repository provider cannot read conflict models.");
}
