using System.Globalization;
using Avalonia.Media;
using Treesi.Desktop.Appearance;
using Treesi.Domain;

namespace Treesi.Desktop.Graph;

/// <summary>How an edge crosses one graph row.</summary>
public enum GraphEdge
{
    /// <summary>A lane passing the row without touching its node.</summary>
    Through,
    /// <summary>The node's own lane arriving from the row above.</summary>
    Incoming,
    /// <summary>The node's own lane leaving towards its first parent.</summary>
    Outgoing,
    /// <summary>Another lane that ends here, turning into the side of the node at mid-height.</summary>
    Joining,
    /// <summary>A further parent: leaves the side of the node and turns down into another lane.</summary>
    Branching
}

public sealed record GraphSegment(int From, int To, GraphEdge Kind)
{
    public bool Incoming => Kind is GraphEdge.Incoming or GraphEdge.Joining;
    public bool Through => Kind == GraphEdge.Through;
}
/// <summary>A reference at a commit; a local branch checked out in another worktree carries that worktree's folder.</summary>
public sealed record GraphBadge(string Name, string Kind, bool IsCurrent = false, string? Worktree = null)
{
    public bool HasWorktree => Worktree is not null;
    public string Label => Kind == "tag" && Name.StartsWith("refs/tags/", StringComparison.Ordinal) ? Name[10..] : GraphLayout.ShortReference(Name);
    /// <summary>Kind icon shown before the name. HEAD keeps its word instead of an icon.</summary>
    public Geometry Icon => ReviewGlyphs.ForReference(Kind);
    public string Caption => Kind == "head" ? "current" : HistoryCommitItem.Preview(Label, 80);
    public bool IsHead => Kind == "head";
    public bool IsBranch => Kind == "branch";
    public bool IsRemote => Kind == "remote";
    public bool IsTag => Kind == "tag";
    public string Description => $"{Kind switch { "head" => "Current HEAD", "branch" => IsCurrent ? "Current branch" : "Local branch", "remote" => "Remote branch", _ => "Tag" }}: {Name}"
        + (Worktree is { } folder ? " · checked out in worktree " + HistoryCommitItem.Preview(folder, 512) : "");
}

public sealed record GraphRow(GraphCommit Commit, int Lane, int LaneCount, IReadOnlyList<GraphSegment> Segments, string References, bool Last, bool Continues)
{
    public IReadOnlyList<GraphBadge> Badges { get; init; } = [];
    public IReadOnlyList<GraphBadge> VisibleBadges => Badges.Count <= 2 ? Badges : [Badges[0], Badges[1]];
    public bool HasMoreBadges => Badges.Count > 2;
    public string MoreBadgesLabel => $"+{Badges.Count - 2}";
    public bool IsHead => Badges.Any(badge => badge.IsHead);
    public string Subject => HistoryCommitItem.Preview(Commit.Subject, 256);
    public string Author => HistoryCommitItem.Preview(Commit.Author, 80);
    public string Identity => Commit.CommitId[..8];
    public string Date => Commit.AuthoredAt.Length >= 10 ? Commit.AuthoredAt[..10] : Commit.AuthoredAt;
    public string AccessibleName => $"{Subject}. {Identity}. {Commit.Parents.Count} parents. {Author}. {References}";
    public string DetailLine => Identity + (Commit.Parents.Count > 1 ? $"  ·  Merge · {Commit.Parents.Count} parents" : Commit.Parents.Count == 0 ? "  ·  Initial commit" : "");
    public string Tooltip => $"{Commit.Subject}\n{Commit.CommitId}\n{Commit.Author} · {Commit.AuthoredAt}\n{References}";
    public string AvatarInitials => Initials(Author);
    public string ReferenceLabel => HistoryCommitItem.Preview(References, 80);
    /// <summary>Width that shows every lane of this graph without pinning.</summary>
    public double LaneWidth => GraphLayout.LaneInset * 2 + GraphLayout.LaneSpacing * (LaneCount - 1);

    private static string Initials(string name)
    {
        var words = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return "?";
        var first = StringInfo.GetNextTextElement(words[0]);
        var last = words.Length > 1 ? StringInfo.GetNextTextElement(words[^1]) : "";
        return (first + last).ToUpperInvariant();
    }
}

public static class GraphLayout
{
    public const int MaximumLanes = 256;
    /// <summary>
    /// Up to this many open lanes, a branch keeps its own lane down to the commit it forked from. Beyond it, new
    /// branches turn into the lane already waiting for their parent, so repositories with hundreds of branches stay readable.
    /// </summary>
    public const int KeptBranchLanes = 48;
    public const double LaneSpacing = 24;
    public const double LaneInset = 14;
    /// <summary>The narrowest Graph column: one node, including the current-commit ring.</summary>
    public const double MinimumColumnWidth = LaneInset * 2;
    /// <summary>Default upper bound for the Graph column before the person resizes it.</summary>
    public const double DefaultColumnWidth = 240;
    public static IReadOnlyList<GraphRow> Create(CommitGraphPage page)
    {
        var lanes = new List<string?>();
        var rows = new List<GraphRow>(page.Commits.Count);
        var references = IndexReferences(page.Scope.References);
        var width = 1;
        foreach (var commit in page.Commits)
        {
            var beforeCount = lanes.Count;
            // Several children may wait for the same parent, each in its own lane. The leftmost carries the node;
            // the others end here and join it from the side, so every edge meets its node at mid-height.
            var waiting = new List<int>();
            for (var i = 0; i < lanes.Count; i++) if (lanes[i] == commit.CommitId) waiting.Add(i);
            var lane = waiting.Count > 0 ? waiting[0] : Allocate(commit.CommitId);
            var segments = new List<GraphSegment>();
            for (var i = 0; i < beforeCount; i++)
                if (lanes[i] is not null && lanes[i] != commit.CommitId) segments.Add(new(i, i, GraphEdge.Through));
            if (waiting.Count > 0) segments.Add(new(lane, lane, GraphEdge.Incoming));
            // Joined lanes stay reserved until this row's parents have lanes, so a new branch never reuses one here.
            foreach (var other in waiting.Skip(1)) segments.Add(new(other, lane, GraphEdge.Joining));
            lanes[lane] = null;
            for (var index = 0; index < commit.Parents.Count; index++)
            {
                var parent = commit.Parents[index];
                if (index == 0)
                {
                    // The first parent continues straight down, even when another lane already waits for it,
                    // unless so many lanes are open that the branch should turn into that lane right away.
                    var waitingLane = lanes.IndexOf(parent);
                    if (waitingLane >= 0 && lanes.Count(item => item is not null) >= KeptBranchLanes)
                    {
                        segments.Add(new(lane, waitingLane, GraphEdge.Branching));
                        continue;
                    }
                    lanes[lane] = parent;
                    segments.Add(new(lane, lane, GraphEdge.Outgoing));
                    continue;
                }
                var target = lanes.IndexOf(parent);
                if (target < 0) target = Allocate(parent);
                if (target != lane) segments.Add(new(lane, target, GraphEdge.Branching));
            }
            foreach (var other in waiting.Skip(1)) lanes[other] = null;
            width = Math.Max(width, lanes.Count);
            while (lanes.Count > 0 && lanes[^1] is null) lanes.RemoveAt(lanes.Count - 1);
            var badges = references.GetValueOrDefault(commit.CommitId) ?? [];
            var refs = string.Join(" · ", badges.Select(item => item.Description));
            rows.Add(new(commit, lane, width, segments, refs, false, false) { Badges = badges });
        }
        return rows.Select((row, index) => row with { LaneCount = width, Last = index == rows.Count - 1, Continues = index == rows.Count - 1 && lanes.Any(item => item is not null) }).ToArray();

        int Allocate(string id)
        {
            var slot = lanes.IndexOf(null);
            if (slot >= 0) { lanes[slot] = id; return slot; }
            if (lanes.Count == MaximumLanes) throw new InspectionException("graph_complexity", $"More than {MaximumLanes} simultaneous lanes are needed. Select a reference to inspect a narrower history.");
            lanes.Add(id); return lanes.Count - 1;
        }
    }

    internal static IReadOnlyList<GraphRow> ApplyReferences(IReadOnlyList<GraphRow> rows, IReadOnlyList<GraphReference> scope)
    {
        var references = IndexReferences(scope);
        return rows.Select(row =>
        {
            var badges = references.GetValueOrDefault(row.Commit.CommitId) ?? [];
            return row with { Badges = badges, References = string.Join(" · ", badges.Select(badge => badge.Description)) };
        }).ToArray();
    }

    private static Dictionary<string, GraphBadge[]> IndexReferences(IReadOnlyList<GraphReference> references) =>
        references.OrderBy(item => item.Kind switch { "head" => 0, "branch" => 1, "tag" => 2, _ => 3 })
            .ThenByDescending(item => item.IsCurrent).ThenBy(item => item.Name, StringComparer.Ordinal)
            .GroupBy(item => item.CommitId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Select(item => new GraphBadge(item.Name, item.Kind, item.IsCurrent)).ToArray(), StringComparer.Ordinal);

    /// <summary>
    /// Marks each local branch that another worktree has checked out with that worktree's folder, so the graph shows where
    /// a branch is being worked on. Rows without such a branch are returned as they are.
    /// </summary>
    internal static IReadOnlyList<GraphRow> MarkWorktrees(IReadOnlyList<GraphRow> rows, IReadOnlyDictionary<string, string> worktrees) =>
        rows.Select(row =>
        {
            if (!row.Badges.Any(badge => badge.IsBranch && (badge.HasWorktree || worktrees.ContainsKey(badge.Name)))) return row;
            var badges = row.Badges.Select(badge => badge.IsBranch ? badge with { Worktree = worktrees.GetValueOrDefault(badge.Name) } : badge).ToArray();
            return row with { Badges = badges, References = string.Join(" · ", badges.Select(badge => badge.Description)) };
        }).ToArray();

    public static string ShortReference(string name) => name.StartsWith("refs/heads/", StringComparison.Ordinal) ? name[11..] :
        name.StartsWith("refs/remotes/", StringComparison.Ordinal) ? name[13..] : name.StartsWith("refs/tags/", StringComparison.Ordinal) ? "◇ " + name[10..] : name;
}
