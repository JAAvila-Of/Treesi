using Treesi.Domain;
using Treesi.Desktop.Appearance;

namespace Treesi.Desktop;

public sealed record ChangedFileItem(FileChange Change, bool IsRevision = false, bool IsRecent = false) : System.ComponentModel.INotifyPropertyChanged
{
    private bool _expanded;
    private int? _conflictCount;
    public bool IsDirectory { get; init; }
    /// <summary>The text of a group heading in the file list, such as "Conflicts (3)"; null for a file or folder.</summary>
    public string? GroupCaption { get; init; }
    public bool IsGroupCaption => GroupCaption is not null;
    public bool ShowDirectory { get; init; }
    /// <summary>Lines the change added, when the provider counted them.</summary>
    public int? Additions { get; init; }
    /// <summary>Lines the change removed, when the provider counted them.</summary>
    public int? Deletions { get; init; }
    /// <summary>True when the provider reported binary content, which has no line counts.</summary>
    public bool IsBinary { get; init; }
    public bool ShowAdditions => Additions > 0;
    public bool ShowDeletions => Deletions > 0;
    public string AdditionsText => $"+{Additions:N0}";
    public string DeletionsText => $"\u2212{Deletions:N0}";
    private string? LineSummary => IsBinary ? "binary content"
        : Additions is { } added && Deletions is { } removed ? $"{added:N0} {(added == 1 ? "line" : "lines")} added, {removed:N0} removed" : null;
    public string AccessibleName => string.Join(", ", new[] { Path, ShowsConflict ? ConflictSummary : null, LineSummary }.OfType<string>());
    public Avalonia.Media.FontFamily FileIconFont => FileTypeIcons.Font;
    public string FileIcon => IsDirectory || IsGroupCaption ? "" : FileTypeIcons.ForName(Name);
    public RecentFileBadge? FirstBadge => IsDirectory || IsGroupCaption ? null : IsRevision ? Badge(Change.WorkingTreeStatus, "")
        : Change.IsUntracked ? new("+", "New", "Untracked file", "add")
        : IsConflict ? new(ConflictCount > 0 ? ConflictCount.Value.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) : "!", "", ConflictSummary, "warning")
        : Badge(Change.IndexStatus, "S") ?? Badge(Change.WorkingTreeStatus, "U");
    public RecentFileBadge? SecondBadge => !IsDirectory && !IsRevision && !Change.IsUntracked && !IsConflict && Change.IndexStatus != "."
        ? Badge(Change.WorkingTreeStatus, "U") : null;
    private static RecentFileBadge? Badge(string status, string scope) => status == "." ? null
        : new(Mark(status), scope, (scope == "S" ? "Staged: " : scope == "U" ? "Unstaged: " : "") + Describe(status),
            status switch { "A" => "add", "D" => "remove", "T" or "U" => "warning", _ => "edit" });
    /// <summary>
    /// The conflicts the merge editor shows for this conflicted file: its draft's pending ones, or its merge model's. Null
    /// until counted, and for a file the editor does not open; the badge then shows the plain conflict mark.
    /// </summary>
    public int? ConflictCount
    {
        get => _conflictCount;
        set
        {
            if (_conflictCount == value) return;
            _conflictCount = value;
            PropertyChanged?.Invoke(this, new(nameof(ConflictCount)));
            PropertyChanged?.Invoke(this, new(nameof(FirstBadge)));
            PropertyChanged?.Invoke(this, new(nameof(Hint)));
            PropertyChanged?.Invoke(this, new(nameof(AccessibleName)));
        }
    }
    public bool IsExpanded
    {
        get => _expanded;
        set
        {
            if (_expanded == value) return;
            _expanded = value;
            PropertyChanged?.Invoke(this, new(nameof(IsExpanded)));
        }
    }
    public IList<ChangedFileItem> Children { get; } = new System.Collections.ObjectModel.ObservableCollection<ChangedFileItem>();
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    public string Path => Change.Path;
    public string Name => System.IO.Path.GetFileName(Change.Path);
    public string Directory => System.IO.Path.GetDirectoryName(Change.Path)?.Replace('\\', '/') is { Length: > 0 } directory ? directory : "Repository root";
    public bool IsAdded => Change.IsUntracked || Change.IndexStatus is "A" || Change.WorkingTreeStatus is "A";
    public bool IsRemoved => Change.IndexStatus is "D" || Change.WorkingTreeStatus is "D";
    private string ChangeMark => IsAdded ? "+" : Change.IndexStatus is "U" || Change.WorkingTreeStatus is "U" ? "!" :
        IsRemoved ? "−" : Change.OriginalPath is not null || Change.IndexStatus is "R" || Change.WorkingTreeStatus is "R" ? "R" : "M";
    public string Status
    {
        get
        {
            if (!IsRecent) return ChangeMark;
            if (IsRevision) return Mark(Change.WorkingTreeStatus);
            if (Change.IsUntracked) return "+ New";
            if (IsConflict) return "! Conflict";
            var staged = Change.IndexStatus != "." ? Mark(Change.IndexStatus) + " S" : null;
            var working = Change.WorkingTreeStatus != "." ? Mark(Change.WorkingTreeStatus) + " U" : null;
            return string.Join(" / ", new[] { staged, working }.OfType<string>());
        }
    }
    private static string Mark(string status) => status switch { "A" => "+", "D" => "−", "U" => "!", "." => "", _ => status };
    private static string Describe(string status) => status switch
    {
        "A" => "Added",
        "D" => "Deleted",
        "M" => "Modified",
        "R" => "Renamed",
        "C" => "Copied",
        "T" => "File type changed",
        "U" => "Unmerged",
        _ => "Unchanged"
    };
    private bool IsConflict => Change.IndexStatus == "U" || Change.WorkingTreeStatus == "U" ||
        Change.IndexStatus == Change.WorkingTreeStatus && Change.IndexStatus is "A" or "D";
    private bool ShowsConflict => IsConflict && !IsDirectory && !IsGroupCaption && !IsRevision && !Change.IsUntracked;
    // The number of conflicts left once counted, else the plain state.
    private string ConflictSummary => ConflictCount switch
    {
        null or < 0 => "Unmerged conflict",
        0 => "No conflicts left in the draft · apply it to mark the file resolved",
        1 => "1 unresolved conflict",
        var count => count.Value.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) + " unresolved conflicts"
    };
    public string Hint => IsGroupCaption ? GroupCaption! : IsDirectory ? Path : Path + "\n" + (IsRevision ? Describe(Change.WorkingTreeStatus)
        : Change.IsUntracked ? "New (untracked)" : (IsConflict ? ConflictSummary + "\n" : "") + $"Staged: {Describe(Change.IndexStatus)}\nUnstaged: {Describe(Change.WorkingTreeStatus)}")
        + (Change.OriginalPath is { } original ? "\nPrevious path: " + original : "")
        + (LineSummary is { } summary ? "\n" + char.ToUpperInvariant(summary[0]) + summary[1..] : "");
    public string State => IsRevision ? Change.WorkingTreeStatus switch { "A" => "Added between commits", "D" => "Deleted between commits", "T" => "Type changed between commits", _ => "Modified between commits" } : Change.IsUntracked ? "Untracked" : Change.IndexStatus != "." && Change.WorkingTreeStatus != "." ? "Staged + working" :
        Change.IndexStatus != "." ? "Staged" : Change.WorkingTreeStatus != "." ? "Working tree" : "Unchanged";
}

public sealed record RecentFileBadge(string Mark, string Scope, string Hint, string Tone)
{
    public bool HasScope => Scope.Length > 0;
    public bool IsAdded => Tone == "add";
    public bool IsRemoved => Tone == "remove";
    public bool IsWarning => Tone == "warning";
}
