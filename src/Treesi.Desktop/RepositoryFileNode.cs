using System.Collections.ObjectModel;
using Avalonia.Media;
using Treesi.Desktop.Appearance;
using Treesi.Domain;

namespace Treesi.Desktop;

public sealed class RepositoryFileNode : System.ComponentModel.INotifyPropertyChanged
{
    private readonly Action<RepositoryFileNode>? _expand;
    private bool _isExpanded;

    internal RepositoryFileNode(RepositoryEntry entry, Action<RepositoryFileNode>? expand = null)
    {
        Entry = entry;
        _expand = expand;
        if (IsDirectory && expand is not null)
            Children.Add(new(new("", "Loading files…", RepositoryEntryKind.File)));
    }

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    internal RepositoryEntry Entry { get; }
    internal bool Loaded { get; set; }
    internal bool Loading { get; set; }
    public ObservableCollection<RepositoryFileNode> Children { get; } = [];
    public string Name => HistoryCommitItem.Preview(Entry.Name, 260);
    public string Path => HistoryCommitItem.Preview(Entry.Path, 1024);
    public bool IsDirectory => Entry.Kind == RepositoryEntryKind.Directory;
    public string Icon => Entry.Path.Length == 0 ? "" : FileTypeIcons.ForName(Entry.Name);
    public FontFamily IconFont => FileTypeIcons.Font;

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (value == _isExpanded) return;
            _isExpanded = value;
            PropertyChanged?.Invoke(this, new(nameof(IsExpanded)));
            if (value && IsDirectory) _expand?.Invoke(this);
        }
    }
}

/// <summary>A file found by the Files search.</summary>
public sealed record RepositoryFileMatch(RepositoryEntry Entry)
{
    public string Path => HistoryCommitItem.Preview(Entry.Path, 1024);
    public string Name => HistoryCommitItem.Preview(Entry.Name, 260);
    public string Directory => Entry.Path.LastIndexOf('/') is var slash and > 0 ? HistoryCommitItem.Preview(Entry.Path[..slash], 1024) : "Repository root";
    public string Icon => FileTypeIcons.ForName(Entry.Name);
    public FontFamily IconFont => FileTypeIcons.Font;
}
