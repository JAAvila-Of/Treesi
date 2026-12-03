using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Treesi.Domain;
using System.Collections.ObjectModel;

namespace Treesi.Desktop;

public sealed class FileTreeView : TreeView
{
    protected override Type StyleKeyOverride => typeof(TreeView);
    public FileTreeView()
    {
        Focusable = true;
        SelectionChanged += (_, args) =>
        {
            if (args.Source != this || args.AddedItems.Count != 1 ||
                args.AddedItems[0] is not ChangedFileItem { IsDirectory: false } file) return;
            _selectedFile = file;
            FileSelected?.Invoke();
        };
    }

    public event Action? FileSelected;
    private readonly Dictionary<string, ChangedFileItem> _folders = new(StringComparer.Ordinal);
    private ChangedFileItem? _selectedFile;
    private readonly ObservableCollection<ChangedFileItem> _roots = [];
    private bool _alphabetical;
    private bool _renderedAlphabetical;
    private bool _groupConflicts;
    private bool _renderedGrouped;
    private ChangedFileItem? _conflictCaption, _mergedCaption;

    /// <summary>
    /// Lists files by name rather than in folders. With <paramref name="groupConflicts"/>, conflicted files come first
    /// under a "Conflicts (n)" heading and the rest under "Resolved or merged (n)"; the tree layout never groups.
    /// </summary>
    public void UseAlphabeticalLayout(bool enabled, bool groupConflicts = false)
    {
        _alphabetical = enabled;
        _groupConflicts = enabled && groupConflicts;
        Classes.Set("alphabetical-files", enabled);
    }
    public IReadOnlyList<ChangedFileItem> FileItems { get; private set; } = [];
    public ChangedFileItem? SelectedFile => _selectedFile;
    public int SelectedIndex
    {
        get
        {
            for (var index = 0; _selectedFile is not null && index < FileItems.Count; index++)
                if (ReferenceEquals(FileItems[index], _selectedFile)) return index;
            return -1;
        }
        set => SelectFile(value >= 0 && value < FileItems.Count ? FileItems[value] : null);
    }

    public IReadOnlyList<string> ExpandedFolders => _folders.Where(pair => pair.Value.IsExpanded).Select(pair => pair.Key).ToArray();
    public void SetFiles(IReadOnlyList<ChangedFileItem> files, string? selected = null, IReadOnlyList<string>? expanded = null)
    {
        var previous = (expanded ?? ExpandedFolders).ToHashSet(StringComparer.Ordinal);
        _folders.Clear(); _selectedFile = null; FileItems = files;
        var roots = new List<ChangedFileItem>();
        foreach (var file in files.OrderBy(item => item.Path, StringComparer.Ordinal))
        {
            IList<ChangedFileItem> siblings = roots;
            var parts = file.Path.Split('/'); var prefix = "";
            // Bound hierarchy depth for untrusted paths; the complete path remains on each leaf.
            foreach (var part in parts.Take(Math.Min(parts.Length - 1, 64)))
            {
                prefix = prefix.Length == 0 ? part : prefix + "/" + part;
                if (!_folders.TryGetValue(prefix, out var folder))
                {
                    folder = new(new(prefix, null, ".", "."), file.IsRevision) { IsDirectory = true, IsExpanded = previous.Contains(prefix) };
                    _folders.Add(prefix, folder); siblings.Add(folder);
                }
                siblings = folder.Children;
            }
            siblings.Add(file);
        }
        _roots.Clear(); foreach (var root in roots) _roots.Add(root);
        ItemsSource = _roots;
        _renderedAlphabetical = _renderedGrouped = false;
        SelectFile(files.FirstOrDefault(file => file.Path == selected) ?? files.FirstOrDefault());
    }

    private void SelectFile(ChangedFileItem? file, bool reveal = true)
    {
        _selectedFile = file;
        if (reveal && file is not null && !_alphabetical)
        {
            var path = file.Path;
            for (int depth = 0, slash = path.IndexOf('/'); depth < 64 && slash >= 0; depth++, slash = path.IndexOf('/', slash + 1))
                if (_folders.TryGetValue(path[..slash], out var folder)) folder.IsExpanded = true;
        }
        SelectedItem = file;
    }

    /// <summary>
    /// Orders files as <see cref="UpdateFiles"/> lists them: by name in the alphabetical layout, with conflicted files
    /// first when <paramref name="groupConflicts"/> is set, and by path in the tree.
    /// </summary>
    public static ChangedFileItem[] Arrange(IEnumerable<ChangedFileItem> files, bool alphabetical, bool groupConflicts = false) => alphabetical
        ? files.OrderBy(file => groupConflicts && file.Change.IsConflicted ? 0 : 1)
            .ThenBy(file => file.Name, StringComparer.OrdinalIgnoreCase).ThenBy(file => file.Path, StringComparer.Ordinal).ToArray()
        : files.OrderBy(file => file.Path, StringComparer.Ordinal).ToArray();

    public void UpdateFiles(IReadOnlyList<ChangedFileItem> files, string? selected)
    {
        files = Arrange(files, _alphabetical, _groupConflicts);
        var selectedFolder = SelectedItem as ChangedFileItem;
        var layoutChanged = _renderedAlphabetical != _alphabetical || _renderedGrouped != _groupConflicts;
        void RestoreSelection(IReadOnlyList<ChangedFileItem> rows)
        {
            var file = rows.FirstOrDefault(row => row.Path == selected) ?? (selected is null ? rows.FirstOrDefault() : null);
            SelectFile(file, reveal: layoutChanged || file?.Path != _selectedFile?.Path);
            if (!_alphabetical && selectedFolder is { IsDirectory: true } && _folders.TryGetValue(selectedFolder.Path, out var folder))
                SelectedItem = folder;
        }
        if (!layoutChanged && FileItems.Count == files.Count && FileItems.Zip(files).All(pair => SameFile(pair.First, pair.Second)))
        {
            RestoreSelection(FileItems);
            return;
        }
        var old = FileItems.ToDictionary(file => file.Path, StringComparer.Ordinal);
        var folders = new Dictionary<string, ChangedFileItem>(StringComparer.Ordinal);
        var desired = new Dictionary<string, List<ChangedFileItem>>(StringComparer.Ordinal) { [""] = [] };
        var leaves = new List<ChangedFileItem>();
        foreach (var candidate in files)
        {
            var file = old.TryGetValue(candidate.Path, out var prior) && SameFile(prior, candidate) ? prior : candidate;
            leaves.Add(file); var parts = file.Path.Split('/'); var prefix = "";
            foreach (var part in parts.Take(Math.Min(parts.Length - 1, 64)))
            {
                var parent = prefix; prefix = prefix.Length == 0 ? part : prefix + "/" + part;
                if (folders.ContainsKey(prefix)) continue;
                var existing = _folders.GetValueOrDefault(prefix);
                var folder = existing is not null && existing.IsRecent == file.IsRecent && existing.IsRevision == file.IsRevision
                    ? existing
                    : new ChangedFileItem(new(prefix, null, ".", "."), file.IsRevision, file.IsRecent)
                    { IsDirectory = true, IsExpanded = existing?.IsExpanded == true };
                folders.Add(prefix, folder); desired[prefix] = []; desired[parent].Add(folder);
            }
            desired[prefix].Add(file);
        }
        static void Reconcile(IList<ChangedFileItem> current, List<ChangedFileItem> next)
        {
            var retained = new HashSet<ChangedFileItem>(next, ReferenceEqualityComparer.Instance);
            for (var i = current.Count - 1; i >= 0; i--) if (!retained.Contains(current[i])) current.RemoveAt(i);
            var existing = new HashSet<ChangedFileItem>(current, ReferenceEqualityComparer.Instance);
            for (var i = 0; i < next.Count; i++)
            {
                if (i < current.Count && ReferenceEquals(current[i], next[i])) continue;
                if (existing.Contains(next[i])) current.RemoveAt(current.IndexOf(next[i]));
                current.Insert(i, next[i]);
            }
        }
        foreach (var pair in folders) Reconcile(pair.Value.Children, desired[pair.Key]);
        Reconcile(_roots, _alphabetical ? Grouped(leaves) : desired[""]);
        _folders.Clear(); foreach (var pair in folders) _folders.Add(pair.Key, pair.Value);
        _renderedAlphabetical = _alphabetical; _renderedGrouped = _groupConflicts;
        FileItems = leaves; ItemsSource = _roots;
        RestoreSelection(leaves);
    }

    // The top-level rows of the alphabetical layout: the files, with a heading before each group when grouping.
    private List<ChangedFileItem> Grouped(List<ChangedFileItem> leaves)
    {
        if (!_groupConflicts) return leaves;
        var conflicts = leaves.Count(file => file.Change.IsConflicted);
        var rows = new List<ChangedFileItem>(leaves.Count + 2);
        for (var index = 0; index < leaves.Count; index++)
        {
            if (index == 0 && conflicts > 0) rows.Add(Caption(ref _conflictCaption, $"Conflicts ({conflicts:N0})"));
            if (index == conflicts) rows.Add(Caption(ref _mergedCaption, $"Resolved or merged ({leaves.Count - conflicts:N0})"));
            rows.Add(leaves[index]);
        }
        return rows;
    }

    // A heading keeps its row while its text is unchanged, so a refresh does not rebuild it.
    private static ChangedFileItem Caption(ref ChangedFileItem? caption, string text) =>
        caption is { GroupCaption: var current } && current == text ? caption
            : caption = new ChangedFileItem(new FileChange("", null, ".", "."), IsRecent: true) { GroupCaption = text };

    /// <summary>A group heading is a label, not a row: it takes no focus, selection or pointer, and is read by its text.</summary>
    protected override void PrepareContainerForItemOverride(Control container, object? item, int index)
    {
        base.PrepareContainerForItemOverride(container, item, index);
        var caption = (item as ChangedFileItem)?.GroupCaption;
        container.Focusable = caption is null;
        container.IsHitTestVisible = caption is null;
        container.Classes.Set("file-group-caption", caption is not null);
        if (caption is not null) AutomationProperties.SetName(container, caption);
        else container.ClearValue(AutomationProperties.NameProperty);
    }

    /// <summary>While the list is grouped, Up and Down move between files and step over the headings.</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (_renderedGrouped && !e.Handled && e.KeyModifiers == KeyModifiers.None && e.Key is Key.Up or Key.Down && _selectedFile is not null)
        {
            var index = SelectedIndex;
            var next = index + (e.Key == Key.Down ? 1 : -1);
            e.Handled = true;
            if (index < 0 || next < 0 || next >= FileItems.Count) return;
            SelectFile(FileItems[next], reveal: false);
            if (TreeContainerFromItem(FileItems[next]) is { } row) { row.BringIntoView(); row.Focus(NavigationMethod.Directional); }
            return;
        }
        base.OnKeyDown(e);
    }

    private static bool SameFile(ChangedFileItem left, ChangedFileItem right) =>
        left.Change == right.Change && left.IsRevision == right.IsRevision && left.IsRecent == right.IsRecent && left.ShowDirectory == right.ShowDirectory;
}
