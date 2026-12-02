using Treesi.Application;

namespace Treesi.Desktop.Tests;

internal sealed class SavedWorkspaceCatalog : IWorkspaceCatalogStore
{
    private WorkspaceCatalogDocument _document;
    public SavedWorkspaceCatalog(params string[] roots)
    {
        var id = Guid.NewGuid(); _document = new([new(id, "Saved projects", roots)], id);
    }
    public WorkspaceCatalogLoad Load() => new(_document);
    public bool Save(WorkspaceCatalogDocument document) { _document = document; return true; }
}
