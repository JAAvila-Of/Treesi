using System.Diagnostics.CodeAnalysis;
using Treesi.Application;

namespace Treesi.Desktop.Merging;

/// <summary>
/// The merge editor's unapplied work in one repository tab. Each conflicted file keeps its draft, the steps taken on it
/// and the conflict they were taken on, keyed by its working tree and path. A draft outlives switching files and live
/// refreshes; it goes when it is applied, reloaded or discarded with its tab.
/// </summary>
internal sealed class MergeDraftStore
{
    private static readonly StringComparer RootComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private readonly Dictionary<(string Root, string Path), MergeDraftEntry> _drafts = new(new KeyComparer());

    /// <summary>The steps taken on <paramref name="path"/> while it still is the conflict read as <paramref name="fingerprint"/>.</summary>
    public bool TryGet(string root, string path, ConflictFingerprint fingerprint, [MaybeNullWhen(false)] out MergeHistory history)
    {
        history = TryGetDraft(root, path, out var draft) && draft.Model.Fingerprint == fingerprint ? draft.History : null;
        return history is not null;
    }

    /// <summary>The draft of <paramref name="path"/>, whatever conflict it was taken on.</summary>
    public bool TryGetDraft(string root, string path, [MaybeNullWhen(false)] out MergeDraftEntry draft) =>
        _drafts.TryGetValue((root, path), out draft);

    /// <summary>Keeps <paramref name="history"/> as the draft of the conflict read as <paramref name="model"/>, replacing any other.</summary>
    public MergeDraftEntry Save(string root, ConflictModel model, MergeHistory history)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(history);
        return _drafts[(root, model.Path)] = new MergeDraftEntry(model, history);
    }

    public void Remove(string root, string path) => _drafts.Remove((root, path));

    /// <summary>Drops every draft of the working tree at <paramref name="root"/>.</summary>
    public void RemoveAll(string root)
    {
        foreach (var key in _drafts.Keys.Where(key => RootComparer.Equals(key.Root, root)).ToArray()) _drafts.Remove(key);
    }

    public void Clear() => _drafts.Clear();

    /// <summary>Whether a draft of the working tree at <paramref name="root"/> holds edits that were not applied.</summary>
    public bool HasUnapplied(string root) => _drafts.Any(pair => RootComparer.Equals(pair.Key.Root, root) && pair.Value.HasEdits);

    /// <summary>Whether any draft holds edits that were not applied.</summary>
    public bool HasUnapplied() => _drafts.Values.Any(draft => draft.HasEdits);

    /// <summary>The paths whose drafts hold edits that were not applied, in path order.</summary>
    public IReadOnlyList<string> UnappliedPaths() =>
        _drafts.Where(pair => pair.Value.HasEdits).Select(pair => pair.Key.Path).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

    private sealed class KeyComparer : IEqualityComparer<(string Root, string Path)>
    {
        public bool Equals((string Root, string Path) x, (string Root, string Path) y) =>
            RootComparer.Equals(x.Root, y.Root) && StringComparer.Ordinal.Equals(x.Path, y.Path);

        public int GetHashCode((string Root, string Path) key) => HashCode.Combine(RootComparer.GetHashCode(key.Root), StringComparer.Ordinal.GetHashCode(key.Path));
    }
}

/// <summary>One conflicted file's draft: the conflict as it was read, the steps taken on it and where the result was left.</summary>
internal sealed class MergeDraftEntry(ConflictModel model, MergeHistory history)
{
    public ConflictModel Model { get; } = model;

    public MergeHistory History { get; } = history;

    /// <summary>Something was decided or typed that the file does not hold yet: there is a step to undo.</summary>
    public bool HasEdits => History.CanUndo;

    /// <summary>The caret and scroll of the result when the file was left, restored on return.</summary>
    public MergePlace? Place { get; set; }
}

/// <summary>Where the result was left: the caret offset and the vertical scroll offset.</summary>
internal readonly record struct MergePlace(int Caret, double Vertical);
