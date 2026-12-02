using Avalonia.Platform.Storage;

namespace Treesi.Desktop.Workspaces;

public interface IRepositoryFolderPicker
{
    Task<string?> PickAsync(string title);
}

internal sealed class RepositoryFolderPicker(Func<IStorageProvider> provider) : IRepositoryFolderPicker
{
    public async Task<string?> PickAsync(string title)
    {
        var selection = await provider().OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
        return selection.FirstOrDefault()?.TryGetLocalPath();
    }
}
