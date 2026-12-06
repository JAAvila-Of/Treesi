using Avalonia.Platform.Storage;

namespace Treesi.Desktop.Workspaces;

/// <summary>Asks the person for a location to open: a repository folder, or a file inside a repository.</summary>
public interface IRepositoryFolderPicker
{
    Task<string?> PickAsync(string title);
    Task<string?> PickFileAsync(string title);
}

internal sealed class RepositoryFolderPicker(Func<IStorageProvider> provider) : IRepositoryFolderPicker
{
    public async Task<string?> PickAsync(string title)
    {
        var selection = await provider().OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
        return selection.FirstOrDefault()?.TryGetLocalPath();
    }

    public async Task<string?> PickFileAsync(string title)
    {
        var selection = await provider().OpenFilePickerAsync(new FilePickerOpenOptions { Title = title, AllowMultiple = false });
        return selection.FirstOrDefault()?.TryGetLocalPath();
    }
}
