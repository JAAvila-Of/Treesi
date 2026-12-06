using System.Runtime.CompilerServices;
using System.Text;

namespace Treesi.Domain;

/// <summary>A side of a three-way merge.</summary>
public enum MergeSide { Current, Incoming }

/// <summary>
/// Where a region of a <see cref="MergeSession"/> stands. Non-conflict changes are <see cref="Applied"/> or
/// <see cref="Reverted"/>; conflicts are <see cref="Pending"/> until each side is taken or discarded
/// (<see cref="Resolved"/>) or a word merge settles them (<see cref="AutoResolved"/>). A pending conflict may already
/// show a side taken while the other side waits for a decision. Hand-edited regions are <see cref="Edited"/> and count
/// as resolved, except that an empty pending conflict stays pending when an edit joins the lines around it.
/// </summary>
public enum MergeRegionStatus { Unchanged, Applied, Reverted, Pending, Resolved, AutoResolved, Edited }

/// <summary>
/// One region of a merge session. <see cref="Taken"/> lists the conflict sides taken, in the order they were taken,
/// and <see cref="Discarded"/> the sides discarded; both stay empty outside conflicts. <see cref="Text"/> is what the
/// region contributes to the result.
/// </summary>
public sealed record MergeRegionState(MergeRegion Region, MergeRegionStatus Status, IReadOnlyList<MergeSide> Taken,
    IReadOnlyList<MergeSide> Discarded, string Text);

/// <summary>
/// The decisions taken on a merge, region by region, and the result text they produce. Immutable: every operation
/// returns a new session, so earlier sessions can serve as undo snapshots. Operations that do not apply to a region
/// return a session with the same result and states.
/// </summary>
public sealed class MergeSession
{
    // Word merges depend only on the region's texts, so sessions derived from one another share them.
    private static readonly ConditionalWeakTable<MergeRegion, SimpleMerge> SimpleMerges = new();

    private readonly MergeModel _model;

    private MergeSession(MergeModel model, IReadOnlyList<MergeRegionState> regions)
    {
        _model = model;
        Regions = regions;
        var spans = new (int Start, int Length)[regions.Count];
        var result = new StringBuilder();
        for (var index = 0; index < regions.Count; index++)
        {
            spans[index] = (result.Length, regions[index].Text.Length);
            result.Append(regions[index].Text);
        }
        Spans = spans;
        Result = result.ToString();
    }

    public IReadOnlyList<MergeRegionState> Regions { get; }

    /// <summary>The merge this session decides on; every session derived from it shares the same model.</summary>
    public MergeModel Model => _model;

    /// <summary>The merged text: every region's <see cref="MergeRegionState.Text"/> in order.</summary>
    public string Result { get; }

    /// <summary>The character span of each region in <see cref="Result"/>, contiguous and in region order.</summary>
    public IReadOnlyList<(int Start, int Length)> Spans { get; }

    /// <summary>The regions holding a non-conflict change, applied or reverted.</summary>
    public int ChangeCount => Regions.Count(state => IsChange(state.Region.Kind));

    public int UnresolvedConflicts => Regions.Count(state => state.Status == MergeRegionStatus.Pending);

    public bool IsComplete => UnresolvedConflicts == 0;

    /// <summary>
    /// The undecided conflicts (pending, no side taken or discarded) whose sides <see cref="WordMerge"/> can merge
    /// without overlapping edits. A conflict read from markers without a base section has no known base, so it never
    /// counts: merging its sides against an empty base would choose between two different changes.
    /// </summary>
    public int SimpleConflictCount => Regions.Count(state => IsUndecided(state) && SimpleText(state.Region) is not null);

    /// <summary>
    /// Starts from the merge's own result: non-conflict changes <see cref="MergeRegionStatus.Applied"/>, conflicts
    /// <see cref="MergeRegionStatus.Pending"/> showing their base, everything else <see cref="MergeRegionStatus.Unchanged"/>.
    /// </summary>
    public static MergeSession Start(MergeModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return new MergeSession(model, model.Regions.Select(Initial).ToArray());
    }

    /// <summary>
    /// For a conflict, appends <paramref name="side"/> to the sides taken (dropping it from the discarded ones) and
    /// shows the taken sides in the order taken. The conflict stays pending until the other side is taken or discarded
    /// too. Taking a side already taken changes nothing, and taking a side of an auto-resolved conflict replaces the
    /// word merge. For a reverted change of that side, re-applies it.
    /// </summary>
    public MergeSession Take(int region, MergeSide side)
    {
        var state = At(region);
        if (state.Region.Kind == MergeRegionKind.Conflict && state.Status != MergeRegionStatus.Edited)
        {
            if (state.Taken.Contains(side)) return this;
            var taken = (state.Status == MergeRegionStatus.AutoResolved ? [] : state.Taken).Append(side).ToArray();
            return Settle(region, Decided(region, taken, state.Discarded.Where(other => other != side).ToArray()));
        }
        return state.Status == MergeRegionStatus.Reverted && Touches(state.Region.Kind, side) ? Replace(region, Applied(state.Region)) : this;
    }

    /// <summary>
    /// For a conflict, adds <paramref name="side"/> to the sides discarded (dropping it from the taken ones). With no
    /// side taken the conflict shows its base. It is resolved once the other side is taken or discarded too. For an
    /// applied change of that side, reverts it to the base.
    /// </summary>
    public MergeSession Discard(int region, MergeSide side)
    {
        var state = At(region);
        if (state.Region.Kind == MergeRegionKind.Conflict && state.Status != MergeRegionStatus.Edited)
        {
            if (state.Status != MergeRegionStatus.AutoResolved && state.Discarded.Contains(side)) return this;
            var discarded = (state.Status == MergeRegionStatus.AutoResolved ? [] : state.Discarded).Append(side).ToArray();
            var taken = state.Status == MergeRegionStatus.AutoResolved ? [] : state.Taken.Where(other => other != side).ToArray();
            return Settle(region, Decided(region, taken, discarded));
        }
        return state.Status == MergeRegionStatus.Applied && Touches(state.Region.Kind, side) ? Replace(region, Reverted(state.Region)) : this;
    }

    /// <summary>
    /// The ✓ click: an applied change reverts, a reverted one re-applies and an auto-resolved conflict goes back to
    /// pending, which can change the text before the conflict after it, so that one is decided again.
    /// </summary>
    public MergeSession Toggle(int region)
    {
        var state = At(region);
        return state.Status switch
        {
            MergeRegionStatus.Applied => Replace(region, Reverted(state.Region)),
            MergeRegionStatus.Reverted => Replace(region, Applied(state.Region)),
            MergeRegionStatus.AutoResolved => Settle(region, Pending(state.Region)),
            _ => this
        };
    }

    /// <summary>True when a non-conflict change of <paramref name="side"/> (either side when null) is reverted.</summary>
    public bool CanReapply(MergeSide? side) => Regions.Any(state => IsReapplicable(state, side));

    /// <summary>Re-applies the reverted non-conflict changes of <paramref name="side"/>, or of both sides when null.</summary>
    public MergeSession Reapply(MergeSide? side)
    {
        if (!CanReapply(side)) return this;
        return new MergeSession(_model, Regions.Select(state => IsReapplicable(state, side) ? Applied(state.Region) : state).ToArray());
    }

    /// <summary>
    /// Resolves every undecided conflict that <see cref="WordMerge"/> can merge, as <see cref="MergeRegionStatus.AutoResolved"/>.
    /// Conflicts with a side already discarded keep that decision.
    /// </summary>
    public MergeSession ResolveSimple()
    {
        var changed = false;
        var regions = Regions.Select(state =>
        {
            if (!IsUndecided(state) || SimpleText(state.Region) is not { } merged) return state;
            changed = true;
            return new MergeRegionState(state.Region, MergeRegionStatus.AutoResolved, [], [], merged);
        }).ToArray();
        return changed ? new MergeSession(_model, regions) : this;
    }

    /// <summary>
    /// Replaces regions <paramref name="firstRegion"/> to <paramref name="lastRegion"/> with one
    /// <see cref="MergeRegionStatus.Edited"/> region showing <paramref name="text"/>, which counts as resolved. The
    /// collapsed region joins the base, current and incoming texts of the regions it replaces. Its kind is
    /// <see cref="MergeRegionKind.Conflict"/> when any of them was a conflict, so conflict counters keep counting it;
    /// <see cref="MergeRegionKind.Unchanged"/> only when all of them were unchanged; and otherwise the first changed
    /// region's kind, so an edit that joins a change to the text around it still counts and shows as a change. Only
    /// the status says it was edited by hand. When the range covers several regions, the empty pending conflicts after
    /// its first region are not part of the edit: they stay pending, unchanged, right after the edited region, because
    /// joining the lines around a conflict says nothing about it. A range that starts at an empty conflict is typing into
    /// it, which resolves it, even when the text typed so far joins the line after it: a join always starts on a line
    /// with text.
    /// A decided conflict right after the edit is decided again, so its leading line break follows the edited text.
    /// </summary>
    public MergeSession Edit(int firstRegion, int lastRegion, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentOutOfRangeException.ThrowIfNegative(firstRegion);
        ArgumentOutOfRangeException.ThrowIfLessThan(lastRegion, firstRegion);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(lastRegion, Regions.Count);
        var covered = Regions.Skip(firstRegion).Take(lastRegion - firstRegion + 1).ToArray();
        // A range of only empty conflicts has no text to join, so it collapses like any other.
        var keeps = !covered.All(IsEmptyPending);
        var kept = keeps ? covered.Skip(1).Where(IsEmptyPending).ToArray() : [];
        var collapsed = covered.Where((state, index) => index == 0 || !keeps || !IsEmptyPending(state)).Select(state => state.Region).ToArray();
        var kind = collapsed.Any(region => region.Kind == MergeRegionKind.Conflict)
            ? MergeRegionKind.Conflict
            : collapsed.Select(region => region.Kind).FirstOrDefault(found => found != MergeRegionKind.Unchanged);
        var region = collapsed.Length == 1 ? collapsed[0] : new MergeRegion(kind,
            string.Concat(collapsed.Select(part => part.Base)),
            string.Concat(collapsed.Select(part => part.Current)),
            string.Concat(collapsed.Select(part => part.Incoming)));

        var regions = new List<MergeRegionState>(Regions.Count - collapsed.Length + 1 + kept.Length);
        regions.AddRange(Regions.Take(firstRegion));
        regions.Add(new MergeRegionState(region, MergeRegionStatus.Edited, [], [], text));
        regions.AddRange(kept);
        regions.AddRange(Regions.Skip(lastRegion + 1));
        return new MergeSession(_model, regions).Redecide(firstRegion);
    }

    /// <summary>Drops every decision: the session <see cref="Start"/> gives for the same model.</summary>
    public MergeSession Restore() => Start(_model);

    private MergeRegionState At(int region)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(region);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(region, Regions.Count);
        return Regions[region];
    }

    private MergeSession Replace(int region, MergeRegionState state)
    {
        var regions = Regions.ToArray();
        regions[region] = state;
        return new MergeSession(_model, regions);
    }

    private static MergeRegionState Initial(MergeRegion region) => region.Kind switch
    {
        MergeRegionKind.Conflict => Pending(region),
        MergeRegionKind.Unchanged => new MergeRegionState(region, MergeRegionStatus.Unchanged, [], [], region.Base),
        _ => Applied(region)
    };

    private static MergeRegionState Applied(MergeRegion region) => new(region, MergeRegionStatus.Applied, [], [], MergeModel.MergedText(region));

    private static MergeRegionState Reverted(MergeRegion region) => new(region, MergeRegionStatus.Reverted, [], [], region.Base);

    private static MergeRegionState Pending(MergeRegion region) => new(region, MergeRegionStatus.Pending, [], [], region.Base);

    // A conflict after a take or discard: the taken sides in order, or the base when none is taken. It is resolved
    // only when every side is taken or discarded, so a side nobody looked at is never settled by a click on the other.
    // A conflict after an unterminated line (a hand edit can leave one) starts on its own line, never joining it. The line
    // before it is the last one with text: empty regions between them add nothing to it.
    private MergeRegionState Decided(int index, MergeSide[] taken, MergeSide[] discarded)
    {
        var region = Regions[index].Region;
        var status = taken.Length + discarded.Length == 2 ? MergeRegionStatus.Resolved : MergeRegionStatus.Pending;
        var text = taken.Length > 0 ? JoinSides(region, taken) : region.Base;
        var before = index - 1;
        while (before >= 0 && Regions[before].Text.Length == 0) before--;
        if (text.Length > 0 && before >= 0 && Regions[before].Text[^1] != '\n') text = LineBreak(region) + text;
        return new MergeRegionState(region, status, taken, discarded, text);
    }

    // Puts a decided conflict in place. Its text can end the unterminated line before the next region with text, so a
    // conflict decided there earlier, which had to start its own line, is decided again and drops the break it no longer
    // needs; one decided before this region had text would otherwise keep a blank line.
    private MergeSession Settle(int region, MergeRegionState state) => Replace(region, state).Redecide(region);

    // Decides again the conflict after the region, as above, when it is decided and its leading break depends on it.
    private MergeSession Redecide(int region)
    {
        var next = this;
        var after = region + 1;
        while (after < next.Regions.Count && next.Regions[after].Text.Length == 0) after++;
        if (after >= next.Regions.Count || next.Regions[after] is not { Region.Kind: MergeRegionKind.Conflict } later ||
            later.Status is not (MergeRegionStatus.Pending or MergeRegionStatus.Resolved) || later.Taken.Count + later.Discarded.Count == 0)
            return next;
        var again = next.Decided(after, [.. later.Taken], [.. later.Discarded]);
        return string.Equals(again.Text, later.Text, StringComparison.Ordinal) ? next : next.Replace(after, again);
    }

    private static bool IsEmptyPending(MergeRegionState state) => state.Status == MergeRegionStatus.Pending && state.Text.Length == 0;

    // The taken sides' texts in order. A side whose last line has no line break (the end of the file) gets one before
    // the next side, so taking both never joins two lines.
    private string JoinSides(MergeRegion region, MergeSide[] taken)
    {
        var text = new StringBuilder();
        foreach (var side in taken)
        {
            if (text.Length > 0 && text[^1] != '\n') text.Append(LineBreak(region));
            text.Append(side == MergeSide.Current ? region.Current : region.Incoming);
        }
        return text.ToString();
    }

    // The file's line break: the first one in the region's own texts, else the first one anywhere in the merge, else LF.
    private string LineBreak(MergeRegion region) =>
        FirstLineBreak(region) ?? _model.Regions.Select(FirstLineBreak).FirstOrDefault(found => found is not null) ?? "\n";

    private static string? FirstLineBreak(MergeRegion region) =>
        FirstLineBreak(region.Base) ?? FirstLineBreak(region.Current) ?? FirstLineBreak(region.Incoming);

    private static string? FirstLineBreak(string text)
    {
        var end = text.IndexOf('\n');
        return end < 0 ? null : end > 0 && text[end - 1] == '\r' ? "\r\n" : "\n";
    }

    private static bool IsChange(MergeRegionKind kind) => kind is MergeRegionKind.Current or MergeRegionKind.Incoming or MergeRegionKind.Both;

    // Whether a non-conflict change of this kind belongs to the side; changes on both sides belong to either.
    private static bool Touches(MergeRegionKind kind, MergeSide side) => kind switch
    {
        MergeRegionKind.Both => true,
        MergeRegionKind.Current => side == MergeSide.Current,
        MergeRegionKind.Incoming => side == MergeSide.Incoming,
        _ => false
    };

    private static bool IsReapplicable(MergeRegionState state, MergeSide? side) =>
        state.Status == MergeRegionStatus.Reverted && (side is { } chosen ? Touches(state.Region.Kind, chosen) : IsChange(state.Region.Kind));

    // A pending conflict nobody has decided on yet: the only kind the word merge may resolve.
    private static bool IsUndecided(MergeRegionState state) =>
        state.Status == MergeRegionStatus.Pending && state.Taken.Count == 0 && state.Discarded.Count == 0;

    // The word merge of a conflict, or null when its sides overlap or its base is unknown: a conflict read from markers
    // without a base section has an empty base, and merging against it could pick one of two different changes.
    private string? SimpleText(MergeRegion region) =>
        _model.Mode == MergeSourceMode.MarkersOnly && region.Base.Length == 0 ? null : SimpleMerges.GetValue(region, static key => new SimpleMerge(
            WordMerge.TryMerge(key.Base, key.Current, key.Incoming, out var merged) ? merged : null)).Text;

    private sealed record SimpleMerge(string? Text);
}
