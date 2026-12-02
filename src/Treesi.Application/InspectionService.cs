using Treesi.Domain;

namespace Treesi.Application;

public sealed class InspectionService(IRepositoryReader reader) : IInspectionService
{
    public Task<RepositorySnapshot> OpenForHistoryAsync(string path, CancellationToken cancellationToken = default)
    {
        ValidatePath(path);
        return reader.OpenForHistoryAsync(path, cancellationToken);
    }

    public Task<RepositorySnapshot> InspectAsync(string path, CancellationToken cancellationToken = default)
    {
        ValidatePath(path);
        return reader.InspectAsync(path, cancellationToken);
    }

    public Task<FileDiff> DiffAsync(string repository, string path, Comparison comparison, CancellationToken cancellationToken = default, DiffOptions? options = null)
    {
        ValidatePath(repository);
        ValidatePath(path);
        if (comparison is not (Comparison.WorkingTree or Comparison.Staged or Comparison.Head)) throw new InspectionException("invalid_comparison", "Use working, staged, or head. Revision comparisons use the revision port.");
        options ??= DiffOptions.Default;
        options.Validate();
        return reader.DiffAsync(repository, path, comparison, cancellationToken, options);
    }

    public Task<RepositoryOperationState> ReadOperationAsync(string root, CancellationToken cancellationToken = default)
    {
        ValidatePath(root);
        return reader.ReadOperationAsync(root, cancellationToken);
    }

    public Task<ConflictModel?> ReadConflictModelAsync(string root, string path, CancellationToken cancellationToken = default)
    {
        ValidatePath(root);
        ValidatePath(path);
        return reader.ReadConflictModelAsync(root, path, cancellationToken);
    }

    private static void ValidatePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Contains('\0'))
            throw new InspectionException("invalid_path", "A non-empty path without NUL characters is required.");
    }
}
