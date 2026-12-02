using Treesi.Domain;

namespace Treesi.Application;

public interface IRepositoryFilesReader
{
    Task<RepositoryTree> ResolveTreeAsync(string repository, string revision, CancellationToken token = default);
    Task<IReadOnlyList<RepositoryEntry>> ListDirectoryAsync(RepositoryTree tree, string? path, CancellationToken token = default);
    Task<RepositoryFileContent> ReadFileAsync(RepositoryTree tree, string path, CancellationToken token = default);
    Task<IReadOnlyList<BlameLine>> BlameAsync(RepositoryTree tree, string path, int first, int count, CancellationToken token = default);
    Task<CheckedOutRevision> ReadCheckedOutAsync(string repository, CancellationToken token = default) =>
        Task.FromResult(new CheckedOutRevision(null, null));

    /// <summary>
    /// Every file, link and submodule in the tree, for search. This default walks the directories one by one;
    /// providers that can list a whole tree at once should override it.
    /// </summary>
    async Task<IReadOnlyList<RepositoryEntry>> ListFilesAsync(RepositoryTree tree, CancellationToken token = default)
    {
        var files = new List<RepositoryEntry>();
        var pending = new Stack<string?>([null]);
        while (pending.Count > 0)
            foreach (var entry in await ListDirectoryAsync(tree, pending.Pop(), token))
                if (entry.Kind == RepositoryEntryKind.Directory) pending.Push(entry.Path);
                else files.Add(entry);
        return files;
    }
}
