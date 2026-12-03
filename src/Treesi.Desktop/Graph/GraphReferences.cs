using System.Windows.Input;
using Avalonia.Media;
using Treesi.Domain;

namespace Treesi.Desktop.Graph;

/// <summary>A reference that scopes the graph when chosen in the sidebar.</summary>
public sealed record GraphReferenceChoice(GraphReference Reference, string? Worktree = null, ICommand? OpenWorktree = null)
{
    /// <summary>Set when another worktree has this local branch checked out; its pill opens that worktree.</summary>
    public bool HasWorktree => Worktree is not null;
    public string WorktreeHint => Worktree is { } folder ? "Checked out in worktree " + folder + " · open it in its tab" : "";
    /// <summary>Name shown inside its group; remote branches omit the remote already named by the group.</summary>
    public string Name => Reference.Kind switch
    {
        "all" => Reference.Name,
        "remote" when GraphReferenceGroups.RemoteOf(Reference.Name) is { } remote => Reference.Name[("refs/remotes/" + remote + "/").Length..],
        "tag" when Reference.Name.StartsWith("refs/tags/", StringComparison.Ordinal) => Reference.Name[10..],
        _ => GraphLayout.ShortReference(Reference.Name)
    };
    public string Kind => Reference.IsCurrent ? "current branch" : Reference.Kind;
    public bool IsCurrent => Reference.IsCurrent;
    public FontWeight Weight => IsCurrent || Reference.Kind == "all" ? FontWeight.SemiBold : FontWeight.Normal;
    public Geometry Icon => Treesi.Desktop.Appearance.ReviewGlyphs.ForReference(Reference.Kind);
    public string Hint => Reference.Kind == "all" ? "Show every local reference tip" : $"{Kind}: {Reference.Name}";
}

/// <summary>A collapsible heading that organises references of one kind.</summary>
public sealed class GraphReferenceGroup(string key, string title, int count, bool collapsed, Action<string> toggle)
{
    public string Key => key;
    public string Title => title;
    public int Count => count;
    public bool Collapsed => collapsed;
    public ICommand Toggle { get; } = new GraphCommand(() => toggle(key));
    public string AccessibleName => $"{title}, {count} references, {(collapsed ? "collapsed" : "expanded")}";
    public string Hint => collapsed ? "Show these references" : "Hide these references";
}

/// <summary>A parent of the selected commit; choosing it selects that commit in the graph.</summary>
public sealed record GraphParentLink(string CommitId, Action<string> Choose)
{
    public string Label => CommitId[..8];
    public ICommand Select { get; } = new GraphCommand(() => Choose(CommitId));
    public string AccessibleName => "Select parent commit " + CommitId[..8];
    public string Hint => "Select " + CommitId;
}

internal sealed class GraphCommand(Action execute) : ICommand
{
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => execute();
}

/// <summary>Builds the grouped reference list: the whole-history choice, then local branches, each remote, and tags.</summary>
public static class GraphReferenceGroups
{
    public const string Branches = "branches", Tags = "tags", RemotePrefix = "remote:";

    public static string? RemoteOf(string name)
    {
        if (!name.StartsWith("refs/remotes/", StringComparison.Ordinal)) return null;
        var rest = name[13..]; var slash = rest.IndexOf('/');
        return slash > 0 && slash < rest.Length - 1 ? rest[..slash] : null;
    }

    public static IReadOnlyList<object> Create(IReadOnlyList<GraphReference> references, string filter, ISet<string> collapsed, Action<string> toggle,
        IReadOnlyDictionary<string, string>? worktrees = null, Action<string>? openWorktree = null)
    {
        GraphReferenceChoice Choice(GraphReference item) =>
            item.Kind == "branch" && worktrees?.GetValueOrDefault(item.Name) is { } folder
                ? new(item, folder, openWorktree is null ? null : new GraphCommand(() => openWorktree(folder)))
                : new(item);
        bool Matches(GraphReference item) => filter.Length == 0 || item.Name.Contains(filter, StringComparison.OrdinalIgnoreCase);
        var items = new List<object>();
        var all = new GraphReference("All local references", "", "all");
        if (Matches(all)) items.Add(new GraphReferenceChoice(all));
        foreach (var head in references.Where(item => item.Kind == "head" && Matches(item))) items.Add(new GraphReferenceChoice(head));
        void Add(string key, string title, IEnumerable<GraphReference> group)
        {
            var members = group.Where(Matches).ToArray();
            if (members.Length == 0) return;
            // A filter shows every match, even inside a group the person collapsed.
            var hidden = filter.Length == 0 && collapsed.Contains(key);
            items.Add(new GraphReferenceGroup(key, title, members.Length, hidden, toggle));
            if (!hidden) items.AddRange(members.Select(Choice));
        }
        Add(Branches, "Local branches", references.Where(item => item.Kind == "branch")
            .OrderByDescending(item => item.IsCurrent).ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase));
        foreach (var remote in references.Where(item => item.Kind == "remote")
            .GroupBy(item => RemoteOf(item.Name) ?? "remote", StringComparer.Ordinal).OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase))
            Add(RemotePrefix + remote.Key, "Remote · " + remote.Key, remote.OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase));
        // Tags keep the provider's order, which lists recent tags first.
        Add(Tags, "Tags", references.Where(item => item.Kind == "tag"));
        return items;
    }
}
