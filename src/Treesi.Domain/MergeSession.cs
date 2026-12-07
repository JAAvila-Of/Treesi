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
/// region contributes to the result. <see cref="Lead"/> is the length of the line break the session added at the start
/// of <see cref="Text"/> to end the unterminated line before the region, so the region starts a line: 0 when there is
/// none. That break belongs to the line it ends, not to the region.
/// </summary>
public sealed record MergeRegionState(MergeRegion Region, MergeRegionStatus Status, IReadOnlyList<MergeSide> Taken,
    IReadOnlyList<MergeSide> Discarded, string Text, int Lead = 0);

/// <summary>
/// One change to a session's <see cref="MergeSession.Result"/>: the <see cref="Length"/> characters at
/// <see cref="Offset"/> replaced by <see cref="Text"/>. An insertion has no length and a removal no text.
/// </summary>
public sealed record MergeTextChange(int Offset, int Length, string Text);

/// <summary>
/// What <see cref="MergeSession.Type"/> made of the changes of one editor operation: the session after them, and the
/// region holding the last of them, where the caret is; -1 when there was nothing to map.
/// </summary>
public sealed record MergeTyping(MergeSession Session, int Region);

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
        var leads = false;
        for (var index = 0; index < regions.Count; index++)
        {
            spans[index] = (result.Length, regions[index].Text.Length);
            result.Append(regions[index].Text);
            leads |= regions[index].Lead > 0;
        }
        Spans = spans;
        LineSpans = leads ? LineSpansOf(regions, spans) : spans;
        Result = result.ToString();
    }

    public IReadOnlyList<MergeRegionState> Regions { get; }

    /// <summary>The merge this session decides on; every session derived from it shares the same model.</summary>
    public MergeModel Model => _model;

    /// <summary>The merged text: every region's <see cref="MergeRegionState.Text"/> in order.</summary>
    public string Result { get; }

    /// <summary>The character span of each region in <see cref="Result"/>, contiguous and in region order.</summary>
    public IReadOnlyList<(int Start, int Length)> Spans { get; }

    /// <summary>
    /// The span of each region in <see cref="Result"/> by the lines it holds: a region's <see cref="MergeRegionState.Lead"/>
    /// belongs to the end of the previous region with text, and the empty regions between them sit after it, at a line
    /// start. The session adds a lead before a conflict, and keeps one a decision would take away by moving it to the next
    /// region with text, so line spans cover whole lines (all but the file's last one ending with a line break) only
    /// while every line left open before another region with text is ended by such a lead. A hand edit can leave a line
    /// open before a region that is not a conflict; the next line span then starts in the middle of that line. With no leads they equal <see cref="Spans"/>.
    /// </summary>
    public IReadOnlyList<(int Start, int Length)> LineSpans { get; }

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
            return Replace(region, Decided(region, taken, state.Discarded.Where(other => other != side).ToArray()));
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
            return Replace(region, Decided(region, taken, discarded));
        }
        return state.Status == MergeRegionStatus.Applied && Touches(state.Region.Kind, side) ? Replace(region, Reverted(state.Region)) : this;
    }

    /// <summary>
    /// The ✓ click: an applied change reverts, a reverted one re-applies and an auto-resolved conflict goes back to
    /// pending. A conflict after an unterminated line still starts its own line, and one after it gets or drops its
    /// leading break as the new text ends that line or not.
    /// </summary>
    public MergeSession Toggle(int region)
    {
        var state = At(region);
        return state.Status switch
        {
            MergeRegionStatus.Applied => Replace(region, Reverted(state.Region)),
            MergeRegionStatus.Reverted => Replace(region, Applied(state.Region)),
            MergeRegionStatus.AutoResolved => Replace(region, Pending(state.Region)),
            _ => this
        };
    }

    /// <summary>True when a non-conflict change of <paramref name="side"/> (either side when null) is reverted.</summary>
    public bool CanReapply(MergeSide? side) => Regions.Any(state => IsReapplicable(state, side));

    /// <summary>Re-applies the reverted non-conflict changes of <paramref name="side"/>, or of both sides when null.</summary>
    public MergeSession Reapply(MergeSide? side)
    {
        if (!CanReapply(side)) return this;
        return Normalized(Regions.Select(state => IsReapplicable(state, side) ? Applied(state.Region) : state).ToArray(), Regions);
    }

    /// <summary>
    /// Resolves every undecided conflict that <see cref="WordMerge"/> can merge, as <see cref="MergeRegionStatus.AutoResolved"/>.
    /// Conflicts with a side already discarded keep that decision. A merged conflict after an unterminated line starts
    /// its own line, as a taken one does.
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
        return changed ? Normalized(regions, Regions) : this;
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
    /// The edited region gets no added break: its text is kept as given, even when it starts with a line break after an
    /// unterminated line. A conflict after the edit gets or drops its leading line break as the edited text ends its line
    /// or not.
    /// </summary>
    public MergeSession Edit(int firstRegion, int lastRegion, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentOutOfRangeException.ThrowIfNegative(firstRegion);
        ArgumentOutOfRangeException.ThrowIfLessThan(lastRegion, firstRegion);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(lastRegion, Regions.Count);
        var regions = Regions.ToList();
        EditCore(regions, firstRegion, lastRegion, text, 0);
        return Normalized(regions.ToArray());
    }

    /// <summary>
    /// Maps every change of one editor operation onto the session at once and returns the session after them, with
    /// the region holding the last change. The changes are in <see cref="Result"/> offsets, sorted and disjoint, so
    /// each one is placed against this session rather than against what an earlier change made of it.
    /// <list type="bullet">
    /// <item>A change belongs to the lines it touches, by <see cref="LineSpans"/>: text typed at a line start belongs to
    /// that line, and text added at the very end to the last region with text. Only an operation of a single insertion
    /// at a line start types into a conflict without rows there, the first one, which resolves it; an operation of
    /// several changes, such as indenting lines, never does.</item>
    /// <item>Changes in the same region become one edit of whole lines: an edit that no longer ends its line takes the
    /// next region with text. An edit left without text, such as a deleted line, leaves no line open and takes
    /// nothing. A conflict that is not edited by hand is taken only when the edit had text, which means a
    /// change removed the line break before it; otherwise it stays as it is and the session ends the typed line with a
    /// break of its own. Typing into a conflict without rows therefore never resolves the conflict after it.</item>
    /// <item>Regions between disjoint edits are left alone, and empty pending conflicts inside an edit that joins lines
    /// stay pending, as with <see cref="Edit"/>. An edited region keeps the line break the session added before it, so
    /// typing inside such a conflict leaves the line before it alone.</item>
    /// </list>
    /// The result only ever gains line breaks the session adds; otherwise it is <see cref="Result"/> with the changes.
    /// </summary>
    public MergeTyping Type(IReadOnlyList<MergeTextChange> changes)
    {
        ArgumentNullException.ThrowIfNull(changes);
        var end = 0;
        foreach (var change in changes)
        {
            ArgumentNullException.ThrowIfNull(change, nameof(changes));
            ArgumentNullException.ThrowIfNull(change.Text, nameof(changes));
            if (change.Offset < end || change.Length < 0 || change.Offset + change.Length > Result.Length)
                throw new ArgumentOutOfRangeException(nameof(changes), "Changes must be sorted, disjoint and inside the result.");
            end = change.Offset + change.Length;
        }
        if (changes.Count == 0 || Regions.Count == 0) return new MergeTyping(this, -1);

        var edits = new List<TypedEdit>();
        for (var index = 0; index < changes.Count; index++)
        {
            var (first, last) = Touched(changes[index], claims: changes.Count == 1);
            // Changes that share a region are one edit.
            if (edits.Count > 0 && first <= edits[^1].Last)
                edits[^1] = edits[^1] with { Last = Math.Max(edits[^1].Last, last), Changes = index + 1 - edits[^1].From };
            else edits.Add(new TypedEdit(first, last, index, 1));
        }
        var texts = new List<string>(edits.Count);
        for (var index = 0; index < edits.Count; index++)
        {
            var edit = edits[index];
            var hadText = LineSpans[edit.Last].Start + LineSpans[edit.Last].Length > LineSpans[edit.First].Start;
            string text;
            while (true)
            {
                text = TypedText(edit, changes);
                if (text.Length == 0 || text[^1] == '\n' || NextWithText(edit.Last) is not (>= 0 and var next)) break;
                if (IsProtected(Regions[next]) && !hadText) break;
                edit = edit with { Last = next };
                // An edit that reaches the next one joins it.
                while (index + 1 < edits.Count && edits[index + 1].First <= edit.Last)
                {
                    edit = edit with { Last = Math.Max(edit.Last, edits[index + 1].Last), Changes = edit.Changes + edits[index + 1].Changes };
                    edits.RemoveAt(index + 1);
                }
            }
            edits[index] = edit;
            texts.Add(text);
        }

        // Right to left, so the regions of the edits still to apply keep their indexes.
        var regions = Regions.ToList();
        var region = -1;
        for (var index = edits.Count - 1; index >= 0; index--)
        {
            var (first, last, _, _) = edits[index];
            var start = Spans[first].Start;
            var lineStart = LineSpans[first].Start;
            // A line span ends after the break the next region with text leads with: the edit's text holds it now.
            var carried = LineSpans[last].Start + LineSpans[last].Length - (Spans[last].Start + Spans[last].Length);
            if (carried > 0)
            {
                var next = last + 1;
                while (regions[next].Text.Length == 0) next++;
                regions[next] = regions[next] with { Text = regions[next].Text[carried..], Lead = 0 };
            }
            var added = EditCore(regions, first, last, Result[start..lineStart] + texts[index], lineStart - start);
            region = region < 0 ? first : region + added;
        }
        return new MergeTyping(Normalized(regions.ToArray()), region);
    }

    // The regions a change touches. Text typed at a line start belongs to that line, unless the operation is that one
    // insertion and a conflict without rows waits at that line start: typing there is typing into the conflict.
    private (int First, int Last) Touched(MergeTextChange change, bool claims)
    {
        if (claims && change.Length == 0 && AtLineStart(change.Offset))
            for (var index = 0; index < Regions.Count; index++)
                if (IsEmptyPending(Regions[index]) && LineSpans[index].Start == change.Offset) return (index, index);
        var first = LineContaining(change.Offset);
        return (first, change.Length == 0 ? first : Math.Max(first, LineContaining(change.Offset + change.Length - 1)));
    }

    // At the very start, after a line feed, or after a lone carriage return, not between the halves of a CR LF.
    private bool AtLineStart(int offset) =>
        offset == 0 || Result[offset - 1] == '\n' || Result[offset - 1] == '\r' && (offset == Result.Length || Result[offset] != '\n');

    // The region with text whose line span holds the offset; past the end of the text, the last region with text.
    private int LineContaining(int offset)
    {
        int low = 0, high = LineSpans.Count - 1;
        while (low <= high)
        {
            var middle = (low + high) / 2;
            var (start, length) = LineSpans[middle];
            if (offset < start) high = middle - 1;
            else if (offset >= start + length) low = middle + 1;
            else return middle;
        }
        for (var index = Regions.Count - 1; index >= 0; index--)
            if (Regions[index].Text.Length > 0) return index;
        return Regions.Count - 1;
    }

    private int NextWithText(int index)
    {
        for (var next = index + 1; next < Regions.Count; next++)
            if (Regions[next].Text.Length > 0) return next;
        return -1;
    }

    // The lines of an edit, from the line span of its first region to that of its last, with its changes applied.
    private string TypedText(TypedEdit edit, IReadOnlyList<MergeTextChange> changes)
    {
        var position = LineSpans[edit.First].Start;
        var text = new StringBuilder();
        for (var index = edit.From; index < edit.From + edit.Changes; index++)
        {
            var change = changes[index];
            text.Append(Result, position, change.Offset - position).Append(change.Text);
            position = change.Offset + change.Length;
        }
        var end = LineSpans[edit.Last].Start + LineSpans[edit.Last].Length;
        return text.Append(Result, position, end - position).ToString();
    }

    // A conflict nobody edited by hand, with text: decided or not, only a change that reaches into it may edit it.
    private static bool IsProtected(MergeRegionState state) =>
        state.Region.Kind == MergeRegionKind.Conflict && state.Status != MergeRegionStatus.Edited && state.Text.Length > 0;

    // Regions first to last of one edit, and the changes in it: Changes of them from index From.
    private sealed record TypedEdit(int First, int Last, int From, int Changes);

    /// <summary>Drops every decision: the session <see cref="Start"/> gives for the same model.</summary>
    public MergeSession Restore() => Start(_model);

    private MergeRegionState At(int region)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(region);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(region, Regions.Count);
        return Regions[region];
    }

    // Edit without normalizing: replaces regions first to last of the list with one edited region showing the text, the
    // first lead characters of it being a break the session added, and keeps the empty pending conflicts after the first
    // region. Returns how many regions the list gained, negative when it lost some.
    private static int EditCore(List<MergeRegionState> regions, int first, int last, string text, int lead)
    {
        var covered = regions.GetRange(first, last - first + 1);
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

        regions.RemoveRange(first, covered.Count);
        regions.Insert(first, new MergeRegionState(region, MergeRegionStatus.Edited, [], [], text, lead));
        regions.InsertRange(first + 1, kept);
        return 1 + kept.Length - covered.Count;
    }

    private MergeSession Replace(int region, MergeRegionState state)
    {
        var regions = Regions.ToArray();
        regions[region] = state;
        return Normalized(regions, Regions);
    }

    // The one rule for the line break the session adds: a conflict that is not edited by hand and has text starts a
    // line, so after an unterminated line it leads with a break that ends that line. The line before it is the last one
    // with text: empty regions between them add nothing to it. The break belongs to the line it ends, so a decision
    // that replaces a region leading with one (replaced holds the regions before the decision, index for index) does
    // not take it away: while that line is still open, the region keeps the break if it still has text, and otherwise
    // the next region with text leads with it, whatever its kind. A region whose line is no longer open drops the
    // break it no longer needs, whatever its status, so no blank line stays. Regions that keep their text keep their
    // instance, which tells unchanged regions apart cheaply.
    private MergeSession Normalized(MergeRegionState[] regions, IReadOnlyList<MergeRegionState>? replaced = null)
    {
        var open = false;
        var owed = false;
        for (var index = 0; index < regions.Length; index++)
        {
            var state = regions[index];
            owed |= replaced is not null && replaced[index].Lead > 0 && state.Lead == 0;
            if (state.Text.Length == 0) continue;
            if (state.Lead > 0 && !open)
                state = regions[index] = state with { Text = state.Text[state.Lead..], Lead = 0 };
            else if (state.Lead == 0 && open && (owed || state.Region.Kind == MergeRegionKind.Conflict && state.Status != MergeRegionStatus.Edited))
            {
                var lineBreak = LineBreak(state.Region);
                state = regions[index] = state with { Text = lineBreak + state.Text, Lead = lineBreak.Length };
            }
            owed = false;
            if (state.Text.Length > 0) open = state.Text[^1] != '\n';
        }
        return new MergeSession(_model, regions);
    }

    // Spans with each lead moved to the end of the previous region with text; empty regions before a lead sit after it.
    private static (int Start, int Length)[] LineSpansOf(IReadOnlyList<MergeRegionState> regions, (int Start, int Length)[] spans)
    {
        var lineSpans = new (int Start, int Length)[spans.Length];
        var carried = 0;
        for (var index = spans.Length - 1; index >= 0; index--)
        {
            var (start, length) = spans[index];
            if (length == 0)
            {
                lineSpans[index] = (start + carried, 0);
                continue;
            }
            var lead = regions[index].Lead;
            lineSpans[index] = (start + lead, length - lead + carried);
            carried = lead;
        }
        return lineSpans;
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
    // Only the body: the leading break, when the conflict needs one, is added when the session is normalized.
    private MergeRegionState Decided(int index, MergeSide[] taken, MergeSide[] discarded)
    {
        var region = Regions[index].Region;
        var status = taken.Length + discarded.Length == 2 ? MergeRegionStatus.Resolved : MergeRegionStatus.Pending;
        return new MergeRegionState(region, status, taken, discarded, taken.Length > 0 ? JoinSides(region, taken) : region.Base);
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
