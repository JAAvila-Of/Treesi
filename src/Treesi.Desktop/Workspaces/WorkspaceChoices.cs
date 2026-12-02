using System.ComponentModel;
using System.Globalization;
using Avalonia.Media;
using Treesi.Application;

namespace Treesi.Desktop.Workspaces;

public sealed record TechnologyChip(RepositoryTechnology Technology)
{
    public string Name => HistoryCommitItem.Preview(Technology.Name, 40);
    public string Symbol => Technology.Id switch { "typescript" => "TS", "javascript" => "JS", "csharp" => "#", "python" => "Py", "dotnet" => "N", "react" => "⚛", "go" => "Go", _ => Technology.Id.Length > 0 ? Technology.Id[..1].ToUpperInvariant() : "?" };
    public string Color => Technology.Id switch { "svelte" => "#BA3716", "typescript" => "#2766A3", "javascript" => "#7B6310", "react" => "#086B8A", "vue" => "#19714F", "csharp" => "#397A27", "python" => "#31669A", _ => "#6236B2" };
}

public sealed class WorkspaceGroupChoice(Guid? id, string name, int count, bool editing = false, bool isNew = false)
{
    public Guid? Id { get; } = id;
    public string Name { get; } = name;
    public string DraftName { get; set; } = name;
    public int Count { get; } = count;
    public bool IsEditing { get; } = editing;
    public bool IsDisplay => !IsEditing;
    public string RenameHint => Id is null ? "Recent repositories is a built-in list and cannot be renamed." : "Double-click to rename. Enter saves; Escape cancels.";
    public bool IsNew { get; } = isNew;
    public bool CanManage => Id is not null && !IsEditing;
    public string ActionsLabel => $"Actions for workspace: {Name}";
}

public sealed class WorkspaceRepositoryChoice(string root, bool isOpen, WorkspaceEntry? entry = null) : INotifyPropertyChanged
{
    public string Root { get; } = root;
    public bool IsOpen { get; } = isOpen;
    public WorkspaceEntry? Entry { get; } = entry;
    public string Name => Path.GetFileName(Path.TrimEndingDirectorySeparator(Root)) is { Length: > 0 } name ? name : Root;
    public string ActionsLabel => $"Actions for repository: {Name}";
    public string State => IsOpen ? "Open tab" : "Local shortcut · not inspected";
    public string Avatar => string.Concat(StringInfo.ParseCombiningCharacters(Name).Take(2).Select(index => StringInfo.GetNextTextElement(Name, index))).ToUpperInvariant();
    public IBrush AvatarBrush => new SolidColorBrush(Color.Parse(new[] { "#246988", "#7652A5", "#376F60", "#9C5936" }[Name.Aggregate(0u, (hash, c) => hash * 31 + c) % 4]));
    public IReadOnlyList<TechnologyChip> Technologies { get; private set; } = [];
    public bool NoTechnologies => Technologies.Count == 0;
    public event PropertyChangedEventHandler? PropertyChanged;
    public void SetProfile(RepositoryProfile profile) { Technologies = profile.Technologies.Take(3).Select(item => new TechnologyChip(item)).ToArray(); PropertyChanged?.Invoke(this, new(null)); }
}
