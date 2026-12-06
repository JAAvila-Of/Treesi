using System.Runtime.ExceptionServices;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit.Document;
using Treesi.Domain;

namespace Treesi.Desktop.Merging;

/// <summary>
/// The merge editor's actions: the channel glyphs, the toolbar, hand edits in the result, undo and redo, keyboard
/// navigation and the overview marks. Every action produces a new session; the result's text follows it, and hand edits
/// in the result produce a session in turn, so the text shown and the session never disagree.
/// </summary>
public sealed partial class MergeEditorView
{
    private MergeHistory _history = new();
    private int? _anchorRegion, _target;
    private bool _navigating, _canAccept, _canApply = true, _outsideChange, _reconcilePending;
    private int _toolbarLevel;
    private double _labelsWidth, _acceptWidth;
    private IReadOnlyList<MergeWarning> _warnings = [];
    private MergeSession? _warningsSession;
    private CancellationTokenSource? _checking;
    // Typing waits for a pause before the result is checked again, so each keystroke does not start a check.
    private readonly DispatcherTimer _checkDelay = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private bool _fitScheduled;

    /// <summary>
    /// The change or conflict navigation landed on, or the caret's last one: what Alt+Left/Right take. It is framed in
    /// every pane and numbered beside the arrows, so the person sees where a step went.
    /// </summary>
    private int? TargetRegion
    {
        get => _target;
        set
        {
            if (_target == value) return;
            _target = value;
            ShowTarget();
        }
    }

    /// <summary>Raised when the person asks to keep one side's whole file instead of the result.</summary>
    public event EventHandler<MergeSide>? AcceptRequested;

    /// <summary>Raised when the person asks to write the result, which is only possible with no conflict left.</summary>
    public event EventHandler? ApplyRequested;

    /// <summary>Raised when the person asks to drop these decisions and read the file again after it changed outside.</summary>
    public event EventHandler? ReloadRequested;

    /// <summary>Whether keeping a whole side is available; the window decides from the operation and its writes.</summary>
    public bool CanAccept
    {
        get => _canAccept;
        set { _canAccept = value; UpdateToolbar(); }
    }

    /// <summary>Whether writing the result is available; the window decides from the operation and its writes.</summary>
    public bool CanApply
    {
        get => _canApply;
        set { _canApply = value; UpdateToolbar(); }
    }

    /// <summary>
    /// The file changed outside Treesi since this conflict was read. The decisions stay on screen with a notice and
    /// Reload, and Apply waits for the reload, because the result was built from versions the file no longer has.
    /// </summary>
    public bool OutsideChange
    {
        get => _outsideChange;
        set
        {
            _outsideChange = value && Model is not null;
            MergeOutsideNotice.IsVisible = _outsideChange;
            UpdateToolbar();
        }
    }

    /// <summary>Where a panel opened by Accept current or Accept incoming anchors.</summary>
    internal Control AcceptAnchor => AcceptCurrentButton.IsVisible ? AcceptCurrentButton : MergeOptionsButton;

    /// <summary>Where a panel opened by Apply anchors.</summary>
    internal Control ApplyAnchor => ApplyMergeButton;

    /// <summary>Where the result was left, so a draft can come back to the same place.</summary>
    internal MergePlace Place => new(ResultEditor.CaretOffset, ResultEditor.VerticalOffset);

    /// <summary>Puts the caret and the scroll of the result back where a draft was left.</summary>
    internal void RestorePlace(MergePlace place)
    {
        var model = Model;
        _navigating = true;
        try { ResultEditor.CaretOffset = Math.Clamp(place.Caret, 0, ResultEditor.Document.TextLength); }
        finally { _navigating = false; }
        FollowCaret();
        // The scroll lands once the panes are laid out; the sides follow the result through the scroll link.
        ResultEditor.ScrollToVerticalOffset(place.Vertical);
        Dispatcher.UIThread.Post(() => { if (Model == model) ResultEditor.ScrollToVerticalOffset(place.Vertical); }, DispatcherPriority.Loaded);
    }

    /// <summary>The steps taken on the session shown, shared by actions and typing.</summary>
    internal MergeHistory History => _history;

    /// <summary>
    /// Moves the toolbar out of the view so a window can put it in its own header row, keeping one row of tools above
    /// the code. The toolbar keeps working from there.
    /// </summary>
    internal Control DetachToolbar()
    {
        if (MergeToolbar.Parent is Panel panel) panel.Children.Remove(MergeToolbar);
        MergeToolbar.Classes.Add("hosted");
        return MergeToolbar;
    }

    private void InitializeActions()
    {
        ResultEditor.Document.UndoStack.SizeLimit = 0;
        ResultEditor.Document.Changed += OnResultChanged;
        ResultEditor.DocumentChanged += (_, args) =>
        {
            if (args.OldDocument is { } old) old.Changed -= OnResultChanged;
            if (args.NewDocument is not { } document) return;
            document.UndoStack.SizeLimit = 0;
            document.Changed += OnResultChanged;
        };
        ResultEditor.TextArea.Caret.PositionChanged += (_, _) => FollowCaret();
        CurrentGutter.ActionInvoked += (region, action) => Act(region, action, MergeSide.Current);
        IncomingGutter.ActionInvoked += (region, action) => Act(region, action, MergeSide.Incoming);
        // A glyph that went away with its action hands the keyboard to the result, never to another region's glyph.
        CurrentGutter.FocusReleased += () => ResultEditor.TextArea.Focus();
        IncomingGutter.FocusReleased += () => ResultEditor.TextArea.Focus();
        MergePreviousButton.Click += (_, _) => Navigate(-1);
        MergeNextButton.Click += (_, _) => Navigate(1);
        ReapplyCurrentButton.Click += (_, _) => Apply(_session.Reapply(MergeSide.Current));
        ReapplyBothButton.Click += (_, _) => Apply(_session.Reapply(null));
        ReapplyIncomingButton.Click += (_, _) => Apply(_session.Reapply(MergeSide.Incoming));
        ResolveSimpleButton.Click += (_, _) => PendingResolveSimple = Surface(ResolveSimpleAsync());
        AcceptCurrentButton.Click += (_, _) => { if (CanAccept) AcceptRequested?.Invoke(this, MergeSide.Current); };
        AcceptIncomingButton.Click += (_, _) => { if (CanAccept) AcceptRequested?.Invoke(this, MergeSide.Incoming); };
        AcceptCurrentItem.Click += (_, _) => { if (CanAccept) AcceptRequested?.Invoke(this, MergeSide.Current); };
        AcceptIncomingItem.Click += (_, _) => { if (CanAccept) AcceptRequested?.Invoke(this, MergeSide.Incoming); };
        ApplyMergeButton.Click += (_, _) => { if (CanApplyNow) ApplyRequested?.Invoke(this, EventArgs.Empty); };
        MergeReloadButton.Click += (_, _) => { if (Model is not null) ReloadRequested?.Invoke(this, EventArgs.Empty); };
        RestoreGitResultItem.Click += (_, _) => RestoreGitResult();
        MergeWarningsButton.Click += (_, _) => NextWarning();
        MergeWarningGoButton.Click += (_, _) => { if (MergeWarningGoButton.Tag is int region) GoTo(region); };
        _checkDelay.Tick += (_, _) => RunChecks();
        ResultRuler.Attach(ResultEditor);
        // Undo belongs to the merge, not to the editor, wherever the focus is in the view or its toolbar.
        AddHandler(KeyDownEvent, OnHistoryKey, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnResultEnter, RoutingStrategies.Tunnel);
        MergeToolbar.AddHandler(KeyDownEvent, OnHistoryKey, RoutingStrategies.Tunnel);
        MergeToolbar.SizeChanged += (_, _) => FitToolbar();
        UpdateToolbar();
    }

    /// <summary>
    /// Takes <paramref name="history"/> as the steps of the session shown, or a new empty history, and forgets the current
    /// region. A history handed in belongs to its draft, so it is never reset here.
    /// </summary>
    private void UseHistory(MergeHistory? history)
    {
        if (history is null)
        {
            history = new MergeHistory();
            history.Reset(_session);
        }
        _history = history;
        _anchorRegion = TargetRegion = null;
    }

    private bool CanApplyNow => Model is not null && _session.IsComplete && _canApply && !_outsideChange;

    /// <summary>Paints every pane, channel, strip and mark for the session shown, and updates the toolbar.</summary>
    private void ShowSession()
    {
        _currentDecoration.Show(_session, _layout); _resultDecoration.Show(_session, _layout); _incomingDecoration.Show(_session, _layout);
        CurrentGutter.Show(_session, _layout); IncomingGutter.Show(_session, _layout);
        CurrentFoldMarks.Show(_session, _layout, MergeSide.Current); IncomingFoldMarks.Show(_session, _layout, MergeSide.Incoming);
        ShowOverview();
        UpdateToolbar();
    }

    /// <summary>Takes <paramref name="side"/> in the current region: the one holding the caret, or the last one navigated to.</summary>
    internal bool TakeCurrentRegion(MergeSide side)
    {
        if (Model is null || TargetRegion is not { } region || region >= _session.Regions.Count) return false;
        Apply(_session.Take(region, side));
        return true;
    }

    /// <summary>Discards <paramref name="side"/> in the current region, as its channel's × does.</summary>
    internal bool DiscardCurrentRegion(MergeSide side)
    {
        if (Model is null || TargetRegion is not { } region || region >= _session.Regions.Count) return false;
        Apply(_session.Discard(region, side));
        return true;
    }

    /// <summary>Moves the caret to the next or previous change or conflict, wrapping around, and brings it to the reading line.</summary>
    internal void Navigate(int direction)
    {
        var regions = _session.Regions;
        var stops = Enumerable.Range(0, regions.Count).Where(index => IsStop(regions[index])).ToArray();
        if (Model is null || stops.Length == 0) return;
        var target = direction > 0
            ? stops.FirstOrDefault(index => index > (_anchorRegion ?? -1), stops[0])
            : stops.LastOrDefault(index => index < (_anchorRegion ?? regions.Count), stops[^1]);
        GoTo(target);
    }

    // Makes a region the target, puts the caret at its start and brings it to the reading line.
    private void GoTo(int target)
    {
        if (Model is null || target < 0 || target >= _session.Regions.Count) return;
        _anchorRegion = TargetRegion = target;
        _navigating = true;
        try
        {
            ResultEditor.TextArea.ClearSelection();
            ResultEditor.CaretOffset = _session.Spans[target].Start;
        }
        finally { _navigating = false; }
        Reveal(_layout.Result[target].Start);
    }

    /// <summary>Moves to the next region with a possible problem, wrapping around, as the toolbar's warning button does.</summary>
    internal void NextWarning()
    {
        var regions = _warnings.Select(warning => warning.Region).Distinct().Order().ToArray();
        if (Model is null || regions.Length == 0) return;
        GoTo(regions.FirstOrDefault(index => index > (_anchorRegion ?? -1), regions[0]));
    }

    /// <summary>Returns the result to what Git left, as one step that can be undone.</summary>
    internal void RestoreGitResult()
    {
        if (Model is null) return;
        var start = _session.Restore();
        // Restoring what is already Git's result would only add an empty step.
        if (start.Regions.Count == _session.Regions.Count && start.Regions.Zip(_session.Regions).All(pair => Same(pair.First, pair.Second))) return;
        Apply(start);
    }

    private static bool IsStop(MergeRegionState state) => state.Region.Kind != MergeRegionKind.Unchanged;

    private void Act(int region, MergeAction action, MergeSide side)
    {
        if (region >= _session.Regions.Count) return;
        var state = _session.Regions[region];
        var next = action switch
        {
            MergeAction.Take => _session.Take(region, side),
            MergeAction.Discard => _session.Discard(region, side),
            // ✓ on a side taken into a conflict drops that side; elsewhere it toggles the change or the word merge.
            _ => state.Region.Kind == MergeRegionKind.Conflict && state.Status != MergeRegionStatus.AutoResolved
                ? _session.Discard(region, side) : _session.Toggle(region)
        };
        _anchorRegion = TargetRegion = region;
        Apply(next);
    }

    // An action's session becomes a step of its own.
    private void Apply(MergeSession next)
    {
        if (ReferenceEquals(next, _session) || Model is null) return;
        _history.Push(next);
        Present(next);
    }

    /// <summary>
    /// Shows <paramref name="next"/>. After an action only the stretch of the result that changed is replaced, so the
    /// scroll position stays; after typing the result already holds the text. Returns where the text first differs.
    /// </summary>
    private int Present(MergeSession next, bool typed = false)
    {
        var regionsChanged = !SameRegions(_session, next);
        _session = next;
        _layout = MergeLayout.Create(next);
        var changedAt = typed ? ResultEditor.CaretOffset : ReplaceResult(next.Result);
        // Typing can change what a decided conflict after the text needs, such as its leading line break. The editor
        // cannot change its own text inside a change, so the result the session holds replaces it right after, once
        // the whole operation (a paste, an auto-indent) is done. Changes made meanwhile are part of that operation.
        if (typed && !_reconcilePending && ResultEditor.Document.TextLength != next.Result.Length)
        {
            _reconcilePending = true;
            Dispatcher.UIThread.Post(() =>
            {
                _reconcilePending = false;
                if (Model is not null) ReplaceResult(_session.Result);
            }, DispatcherPriority.Send);
        }
        ShowSession();
        StartSimpleCheck();
        if (regionsChanged) _anchorRegion = TargetRegion = null;
        if (regionsChanged || typed) FollowCaret();
        // What was found belongs to the previous result: its regions may have moved, so it goes until the new check.
        if (regionsChanged) ShowWarnings([]);
        CheckResult(afterTyping: typed);
        SessionChanged?.Invoke(this, next);
        return changedAt;
    }

    /// <summary>
    /// Whether every region of <paramref name="to"/> is the region at the same index in <paramref name="from"/>, decided
    /// or typed in or not. When regions joined or moved, indexes kept for the target, the anchor and the glyphs point
    /// elsewhere, even when the number of regions stayed the same.
    /// </summary>
    internal static bool SameRegions(MergeSession from, MergeSession to) =>
        from.Regions.Count == to.Regions.Count && from.Regions.Zip(to.Regions).All(pair => pair.First.Region.Equals(pair.Second.Region));

    // Replaces the part of the result between the common start and end, so the editor keeps its place and its caret.
    private int ReplaceResult(string text)
    {
        var document = ResultEditor.Document;
        var old = document.Text;
        var prefix = 0;
        var shortest = Math.Min(old.Length, text.Length);
        while (prefix < shortest && old[prefix] == text[prefix]) prefix++;
        var suffix = 0;
        while (suffix < shortest - prefix && old[old.Length - 1 - suffix] == text[text.Length - 1 - suffix]) suffix++;
        if (prefix == old.Length && prefix == text.Length) return prefix;
        _settingResult = true;
        try { document.Replace(prefix, old.Length - prefix - suffix, text.Substring(prefix, text.Length - prefix - suffix)); }
        finally { _settingResult = false; }
        RecolourResult();
        return prefix;
    }

    // Whether the region starts a decided conflict whose first line break is only the one the session added to end the
    // unterminated line before it. Text added to that line stays on it; the conflict is not part of it.
    private bool StartsAfterAddedBreak(int index)
    {
        var regions = _session.Regions;
        if (index <= 0 || index >= regions.Count || regions[index] is not { Region.Kind: MergeRegionKind.Conflict } state ||
            state.Status is not (MergeRegionStatus.Pending or MergeRegionStatus.Resolved) || state.Taken.Count + state.Discarded.Count == 0 ||
            state.Text.Length == 0 || state.Text[0] is not (LineFeed or CarriageReturn)) return false;
        var before = index - 1;
        while (before >= 0 && regions[before].Text.Length == 0) before--;
        return before >= 0 && regions[before].Text[^1] != LineFeed;
    }

    // Enter at the end of an unterminated line just before a decided conflict ends that line with the break the session
    // had added for it, so the result does not change. The editor would insert a second break (and an indent) that the
    // session then has to take back, so the break is made in the session alone and the caret moves past it.
    private void OnResultEnter(object? sender, KeyEventArgs args)
    {
        if (args.Key != Key.Enter || (args.KeyModifiers & ~KeyModifiers.Shift) != 0 || Model is null || _reconcilePending ||
            !ResultEditor.TextArea.IsFocused || ResultEditor.IsReadOnly || !ResultEditor.TextArea.Selection.IsEmpty) return;
        var caret = ResultEditor.CaretOffset;
        var spans = _session.Spans;
        var next = Enumerable.Range(0, spans.Count).FirstOrDefault(index => spans[index].Length > 0 && spans[index].Start == caret, -1);
        if (next < 0 || !StartsAfterAddedBreak(next)) return;
        var previous = next - 1;
        while (_session.Regions[previous].Text.Length == 0) previous--;
        var lineBreak = _session.Regions[next].Text.StartsWith("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var edited = _session.Edit(previous, previous, _session.Regions[previous].Text + lineBreak);
        _history.Type(edited, previous);
        ResultEditor.CaretOffset = edited.Spans[next].Start;
        Present(edited, typed: true);
        ResultEditor.TextArea.Caret.BringCaretToView();
        args.Handled = true;
    }

    // A hand edit replaces the regions it touched with one edited region holding their new text.
    private void OnResultChanged(object? sender, DocumentChangeEventArgs args)
    {
        if (_settingResult || _reconcilePending || Model is null || _session.Regions.Count == 0) return;
        var spans = _session.Spans;
        // A conflict without rows takes text typed at its place only at a line start; elsewhere the text belongs to the
        // line it was typed on, so the conflict keeps starting a line.
        var atLineStart = AtLineStart(ResultEditor.Document, args.Offset, args.InsertionLength);
        var (first, last) = Touched(spans, args.Offset, args.RemovalLength,
            index => atLineStart && _session.Regions[index].Status == MergeRegionStatus.Pending);
        // Text added to the end of a line that has no break belongs to that line, not to the conflict that starts
        // there only with the break the session added.
        if (!atLineStart && args.RemovalLength == 0 && first == last && spans[first].Start == args.Offset)
        {
            var before = first - 1;
            while (before >= 0 && spans[before].Length == 0) before--;
            if (before >= 0) first = last = before;
        }
        var (start, end) = Whole(ResultEditor.Document, spans, ref first, ref last, args.InsertionLength - args.RemovalLength, StartsAfterAddedBreak);
        var next = _session.Edit(first, last, ResultEditor.Document.GetText(start, end - start));
        _history.Type(next, first);
        Present(next, typed: true);
    }

    /// <summary>
    /// Widens an edit of regions <paramref name="first"/> to <paramref name="last"/> until it covers whole lines of the
    /// edited document, and returns its start and end there. Regions are whole lines, so when the edit no longer ends
    /// with a line break, such as after the break at its end was deleted, the regions after it join the edit; an edit
    /// at the very end of the text has no line to join. A break split between two regions, a carriage return before and
    /// a line feed after, joins them too.
    /// </summary>
    internal static (int Start, int End) Whole(TextDocument document, IReadOnlyList<(int Start, int Length)> spans, ref int first, ref int last, int delta, Func<int, bool>? startsOwnLine = null)
    {
        var start = spans[first].Start;
        while (first > 0 && start > 0 && start < document.TextLength && document.GetCharAt(start - 1) == CarriageReturn && document.GetCharAt(start) == LineFeed)
            start = spans[--first].Start;
        var end = spans[last].Start + spans[last].Length + delta;
        while (last < spans.Count - 1 && end > start && end < document.TextLength && EndsInsideLine(document, end) && startsOwnLine?.Invoke(last + 1) != true)
            end += spans[++last].Length;
        return (start, end);

        static bool EndsInsideLine(TextDocument document, int end) => document.GetCharAt(end - 1) switch
        {
            LineFeed => false,
            CarriageReturn => end < document.TextLength && document.GetCharAt(end) == LineFeed,
            _ => true
        };
    }

    private const char LineFeed = '\n', CarriageReturn = '\r';

    /// <summary>
    /// Whether text inserted at <paramref name="offset"/> of the edited document went in at the start of a line: at the
    /// very start, after a line feed, or after a lone carriage return, not between the two halves of a CR LF.
    /// </summary>
    internal static bool AtLineStart(TextDocument document, int offset, int inserted)
    {
        if (offset == 0) return true;
        var before = document.GetCharAt(offset - 1);
        if (before == LineFeed) return true;
        var after = offset + inserted;
        return before == CarriageReturn && (after >= document.TextLength || document.GetCharAt(after) != LineFeed);
    }

    /// <summary>
    /// The first and last regions a change of the result touches, from the character spans of the regions. Text typed
    /// at the start of a line belongs to that line's region rather than to an empty region before it, unless
    /// <paramref name="claimsInsertion"/> says that empty region takes text typed at its place, as an unresolved
    /// conflict without rows does. Text added at the very end belongs to the last region with text.
    /// </summary>
    internal static (int First, int Last) Touched(IReadOnlyList<(int Start, int Length)> spans, int offset, int removed, Func<int, bool>? claimsInsertion = null)
    {
        var first = Containing(spans, offset);
        if (removed == 0 && claimsInsertion is not null)
        {
            // Empty regions at the offset sit just before the region that starts there, or at the very end of the text.
            var (start, length) = spans[first];
            var inside = offset >= start && offset < start + length;
            var claimed = -1;
            for (var index = inside ? first - 1 : spans.Count - 1; (!inside || offset == start) && index >= 0 && spans[index].Length == 0 && spans[index].Start == offset; index--)
                if (claimsInsertion(index)) claimed = index;
            if (claimed >= 0) return (claimed, claimed);
        }
        var last = removed > 0 ? Containing(spans, offset + removed - 1) : first;
        return (first, Math.Max(first, last));
    }

    private static int Containing(IReadOnlyList<(int Start, int Length)> spans, int offset)
    {
        // Spans are contiguous and in order, so the region holding an offset is found by halving.
        int low = 0, high = spans.Count - 1, found = -1;
        while (low <= high)
        {
            var middle = (low + high) / 2;
            var (start, length) = spans[middle];
            if (offset < start) high = middle - 1;
            else if (offset >= start + length) low = middle + 1;
            else { found = middle; break; }
        }
        if (found >= 0) return found;
        for (var index = spans.Count - 1; index >= 0; index--)
            if (spans[index].Length > 0) return index;
        return spans.Count - 1;
    }

    // The caret's region is where Alt+Up/Down start from; a change or conflict there becomes the one Alt+Left/Right take.
    private void FollowCaret()
    {
        if (_navigating || _settingResult || Model is null || _session.Regions.Count == 0) return;
        var region = Containing(_session.Spans, ResultEditor.CaretOffset);
        _anchorRegion = region;
        if (IsStop(_session.Regions[region])) TargetRegion = region;
    }

    private void OnHistoryKey(object? sender, KeyEventArgs args)
    {
        if (Model is null || (args.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) == 0 || (args.KeyModifiers & KeyModifiers.Alt) != 0) return;
        var shift = (args.KeyModifiers & KeyModifiers.Shift) != 0;
        if (args.Key == Key.Z) Step(redo: shift);
        else if (args.Key == Key.Y && !shift) Step(redo: true);
        else return;
        args.Handled = true;
    }

    /// <summary>Undoes or redoes one step, putting the caret where it took effect.</summary>
    internal void Step(bool redo)
    {
        var previous = _session;
        if ((redo ? _history.Redo() : _history.Undo()) is not { } next) return;
        if (!SameRegions(previous, next)) { CurrentGutter.ReleaseFocus(); IncomingGutter.ReleaseFocus(); }
        var changedAt = Present(next);
        _navigating = true;
        try
        {
            ResultEditor.TextArea.ClearSelection();
            ResultEditor.CaretOffset = Math.Min(CaretAfterStep(previous, next, changedAt), ResultEditor.Document.TextLength);
        }
        finally { _navigating = false; }
        FollowCaret();
        ResultEditor.TextArea.Caret.BringCaretToView();
    }

    // Typing undone or redone leaves the caret where the text changed, like any editor; an action puts it at the start
    // of the region it changed.
    private static int CaretAfterStep(MergeSession from, MergeSession to, int changedAt)
    {
        var shared = Math.Min(from.Regions.Count, to.Regions.Count);
        var index = 0;
        while (index < shared && Same(from.Regions[index], to.Regions[index])) index++;
        if (index >= to.Regions.Count) return changedAt;
        var typed = to.Regions[index].Status == MergeRegionStatus.Edited || index < from.Regions.Count && from.Regions[index].Status == MergeRegionStatus.Edited;
        return typed ? changedAt : to.Spans[index].Start;
    }

    // Two states of a region show the same decision and text.
    private static bool Same(MergeRegionState left, MergeRegionState right) =>
        ReferenceEquals(left, right) || left.Status == right.Status && left.Text == right.Text && left.Region.Equals(right.Region);

    // Unresolved conflicts are red marks on the result's ruler; changes, settled conflicts and hand edits are purple.
    /// <summary>The possible problems the quick checks found in the result shown, ordered by region.</summary>
    internal IReadOnlyList<MergeWarning> Warnings => _warnings;

    /// <summary>The check of the result running in the background, for inspection; completed when none is running.</summary>
    internal Task PendingChecks { get; private set; } = Task.CompletedTask;

    // After typing the check waits for a pause; after an action or on showing a file it runs at once.
    private void CheckResult(bool afterTyping)
    {
        _checkDelay.Stop();
        _checking?.Cancel();
        _checking = null;
        if (Model is null) { ShowWarnings([]); return; }
        if (afterTyping) _checkDelay.Start(); else RunChecks();
    }

    // The checks read only the immutable session, so they run off the interface thread; a result that changed meanwhile
    // drops what they found.
    private void RunChecks()
    {
        _checkDelay.Stop();
        if (Model is not { } model) return;
        var session = _session;
        var cancellation = _checking = new CancellationTokenSource();
        var token = cancellation.Token;
        PendingChecks = Check();

        async Task Check()
        {
            IReadOnlyList<MergeWarning> found;
            try { found = await Task.Run(() => MergeChecks.Check(session, model.Path, token), token); }
            catch (OperationCanceledException) { return; }
#pragma warning disable CA1031 // A check that fails on unusual text must not leave the previous result's warnings on screen.
            catch (Exception) { found = []; }
#pragma warning restore CA1031
            if (token.IsCancellationRequested || !ReferenceEquals(session, _session) || !ReferenceEquals(model, Model)) return;
            ShowWarnings(found, session);
        }
    }

    /// <summary>
    /// The warnings for the result as it is now. When the last check was for an earlier result, such as right after
    /// typing, the check runs here at once, so a confirmation never quotes a stale count.
    /// </summary>
    internal IReadOnlyList<MergeWarning> CurrentWarnings()
    {
        if (Model is not { } model || ReferenceEquals(_warningsSession, _session)) return _warnings;
        _checkDelay.Stop();
        _checking?.Cancel();
        _checking = null;
        IReadOnlyList<MergeWarning> found;
        try { found = MergeChecks.Check(_session, model.Path); }
#pragma warning disable CA1031 // As in the background check: a failing check shows nothing rather than stale warnings.
        catch (Exception) { found = []; }
#pragma warning restore CA1031
        ShowWarnings(found, _session);
        return found;
    }

    private void ShowWarnings(IReadOnlyList<MergeWarning> found, MergeSession? checkedSession = null)
    {
        _warnings = found;
        _warningsSession = checkedSession;
        _resultDecoration.Warned = found.Select(warning => warning.Region).ToHashSet();
        MergeWarningsButton.IsVisible = found.Count > 0;
        MergeWarningsCount.Text = found.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        ToolTip.SetTip(MergeWarningsButton, found.Count == 1 ? "1 possible problem in the result · go to it"
            : $"{found.Count} possible problems in the result · go to the next");
        ShowOverview();
        UpdateWarningNotice();
        ScheduleFit();
    }

    // A one-line notice above the panes for the target region's problems, with a way to the block it points at. A block
    // whose decision left a name out shows the problem too, from its side, so it is told right where the decision was made.
    private void UpdateWarningNotice()
    {
        var target = Model is not null ? _target : null;
        var here = target is { } at ? _warnings.Where(warning => warning.Region == at).ToArray() : [];
        var caused = here.Length == 0 && target is { } from ? _warnings.Where(warning => warning.RelatedRegion == from).ToArray() : [];
        MergeWarningNotice.IsVisible = here.Length + caused.Length > 0;
        if (here.Length + caused.Length == 0) return;
        var lines = here.Length > 0 ? here.Select(Describe).ToArray() : caused.Select(DescribeFromCause).ToArray();
        MergeWarningText.Text = lines[0] + (lines.Length > 1 ? $" (+{lines.Length - 1} more)" : "");
        ToolTip.SetTip(MergeWarningNotice, string.Join("\n", lines));
        int? place = here.Length > 0 ? here[0].RelatedRegion : caused[0].Region;
        MergeWarningGoButton.IsVisible = place is not null;
        MergeWarningGoButton.Tag = place;
        MergeWarningGoButton.Content = place is { } region ? "Go to " + BlockName(region) : null;
    }

    /// <summary>A name left out, told from the block that leaves it out, which is where the decision was made.</summary>
    internal string DescribeFromCause(MergeWarning warning)
    {
        var one = warning.Names.Count == 1;
        return $"The result leaves {Quoted(warning.Names)} out here, but {BlockName(warning.Region)} still has {(one ? "it" : "them")} " +
            $"from {(warning.Side == MergeSide.Current ? "current" : "incoming")}.";
    }

    /// <summary>A warning in words, naming blocks the way the position beside the arrows counts them.</summary>
    internal string Describe(MergeWarning warning)
    {
        var one = warning.Names.Count == 1;
        return warning.Kind switch
        {
            MergeWarningKind.MissingCounterpart =>
                $"{Quoted(warning.Names)} {(one ? "comes" : "come")} from {(warning.Side == MergeSide.Current ? "current" : "incoming")}, which also has " +
                $"{(one ? "it" : "them")} in {BlockName(warning.RelatedRegion ?? warning.Region)}, but the result leaves {(one ? "it" : "them")} out there.",
            MergeWarningKind.UnbalancedBrackets => warning.Count > 0
                ? $"The result has {warning.Count} more “{warning.Names[0]}” than “{warning.Names[1]}”."
                : $"The result has {-warning.Count} more “{warning.Names[1]}” than “{warning.Names[0]}”.",
            MergeWarningKind.InvalidStructure => $"The result is not valid {warning.Names[0]}: {warning.Names[1]}.",
            MergeWarningKind.DuplicateLines => $"Both sides bring {Quoted(warning.Names.Take(1).ToArray())}" +
                (one ? "" : $" and {warning.Names.Count - 1} more {(warning.Names.Count == 2 ? "line" : "lines")}") + ", so it appears twice.",
            _ => "A conflict marker is left in the result."
        };
    }

    private static string Quoted(IReadOnlyList<string> names)
    {
        var shown = names.Take(3).Select(name => $"“{name}”").ToArray();
        var rest = names.Count - shown.Length;
        return shown.Length == 1 ? shown[0]
            : rest > 0 ? $"{string.Join(", ", shown)} and {rest} more"
            : $"{string.Join(", ", shown[..^1])} and {shown[^1]}";
    }

    // "block 3" for a change or conflict, numbered like the position beside the arrows; "line 40" for unchanged text.
    private string BlockName(int region) =>
        region < _session.Regions.Count && IsStop(_session.Regions[region])
            ? "block " + _session.Regions.Take(region + 1).Count(IsStop).ToString(System.Globalization.CultureInfo.InvariantCulture)
            : "line " + _layout.Result[Math.Min(region, _layout.Result.Count - 1)].Start.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private void ShowOverview()
    {
        var marks = new List<DiffOverviewMark>();
        var lastRow = Math.Max(1, _layout.Result.Count == 0 ? 1 : _layout.Result[^1].Start + _layout.Result[^1].Count - 1);
        for (var index = 0; index < _session.Regions.Count; index++)
        {
            var state = _session.Regions[index];
            DiffTone tone;
            if (state.Status == MergeRegionStatus.Pending) tone = DiffTone.Conflict;
            else if (IsStop(state) || state.Status == MergeRegionStatus.Edited) tone = DiffTone.Change;
            else continue;
            var run = _layout.Result[index];
            marks.Add(new DiffOverviewMark(Math.Min(run.Start, lastRow), Math.Max(run.Count, 1), tone));
        }
        // Possible problems are drawn last, in amber, so they stay visible over the region's own mark.
        foreach (var region in _warnings.Select(warning => warning.Region).Distinct())
        {
            if (region >= _layout.Result.Count) continue;
            var run = _layout.Result[region];
            marks.Add(new DiffOverviewMark(Math.Min(run.Start, lastRow), Math.Max(run.Count, 1), DiffTone.Warning));
        }
        ResultRuler.Show(marks);
    }

    /// <summary>Test seam: awaited first by the background word-merge work, so a test can hold it back.</summary>
    internal static Func<Task>? SimpleWorkGate { get; set; }

    /// <summary>Test seam: how long a check may run before the wand says it is checking.</summary>
    internal static TimeSpan CheckingDelay { get; set; } = TimeSpan.FromMilliseconds(300);

    /// <summary>The simple-conflict check running in the background, for inspection; completed when idle.</summary>
    internal Task PendingSimpleCheck { get; private set; } = Task.CompletedTask;

    /// <summary>The wand's word merge running in the background, for inspection; completed when idle.</summary>
    internal Task PendingResolveSimple { get; private set; } = Task.CompletedTask;

    private MergeSession? _simpleSession;
    private int _simpleCount;
    private CancellationTokenSource? _simpleChecking;
    private DispatcherTimer? _checkingTimer;
    private bool _checkingShown;

    // The word merges are cached per region, so counting in the background also warms the cache for the wand's click.
    private void StartSimpleCheck()
    {
        _simpleChecking?.Cancel();
        _simpleChecking = null;
        // The wand keeps its state while a check runs; a replaced check starts its own wait for the delay.
        _checkingTimer?.Stop();
        _checkingShown = false;
        if (Model is null) { PendingSimpleCheck = Task.CompletedTask; return; }
        _checkingTimer ??= CreateCheckingTimer();
        _checkingTimer.Interval = CheckingDelay;
        _checkingTimer.Start();
        var session = _session;
        var cancellation = _simpleChecking = new CancellationTokenSource();
        var token = cancellation.Token;
        PendingSimpleCheck = Surface(Check());

        async Task Check()
        {
            int count;
            try
            {
                count = await Task.Run(async () =>
                {
                    if (SimpleWorkGate is { } gate) await gate();
                    return session.SimpleConflictCount;
                }, token);
            }
            catch (OperationCanceledException) { return; }
#pragma warning disable CA1031 // A word merge that fails on unusual text means no simple conflicts, not a wand stuck waiting.
            catch (Exception) { count = 0; }
#pragma warning restore CA1031
            // A result for a session that is no longer shown is dropped; UpdateToolbar shows the wand as checking until
            // the shown session's own result lands.
            if (!ReferenceEquals(session, _session)) return;
            _simpleSession = session;
            _simpleCount = count;
            UpdateToolbar();
        }
    }

    // One-shot: only a check still running when the delay passes takes the wand over.
    private DispatcherTimer CreateCheckingTimer()
    {
        var timer = new DispatcherTimer();
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (Model is null || ReferenceEquals(_simpleSession, _session)) return;
            _checkingShown = true;
            UpdateToolbar();
        };
        return timer;
    }

    /// <summary>
    /// Nothing awaits these tasks, so a failure after the background part (applying the result) is rethrown on the
    /// interface thread, where it surfaced before the work moved off it. The task is returned unchanged, for inspection.
    /// </summary>
    internal static Task Surface(Task task)
    {
        _ = task.ContinueWith(
            finished => Dispatcher.UIThread.Post(() => ExceptionDispatchInfo.Capture(finished.Exception!.GetBaseException()).Throw()),
            CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        return task;
    }

    // The click computes off the interface thread; a result for a session that was edited meanwhile is dropped.
    private async Task ResolveSimpleAsync()
    {
        var session = _session;
        MergeSession next;
        try
        {
            next = await Task.Run(async () =>
            {
                if (SimpleWorkGate is { } gate) await gate();
                return session.ResolveSimple();
            });
        }
#pragma warning disable CA1031 // A failing word merge leaves the result as it was.
        catch (Exception) { return; }
#pragma warning restore CA1031
        if (ReferenceEquals(session, _session)) Apply(next);
    }

    private void UpdateToolbar()
    {
        var shown = Model is not null;
        var session = _session;
        var conflicts = session.UnresolvedConflicts;
        MergeCounter.Text = shown ? $"{Count(session.ChangeCount, "change")} · {(conflicts == 0 ? "no conflicts" : Count(conflicts, "conflict"))}" : "";
        MergePreviousButton.IsEnabled = MergeNextButton.IsEnabled = shown && session.Regions.Any(IsStop);
        // The result starts with every change that has no conflict applied, so re-applying only means something once one
        // was reverted; until then the three buttons give their room back to the toolbar.
        ReapplyCurrentButton.IsVisible = ReapplyBothButton.IsVisible = ReapplyIncomingButton.IsVisible = shown && session.CanReapply(null);
        ReapplyCurrentButton.IsEnabled = shown && session.CanReapply(MergeSide.Current);
        ReapplyBothButton.IsEnabled = shown && session.CanReapply(null);
        ReapplyIncomingButton.IsEnabled = shown && session.CanReapply(MergeSide.Incoming);
        // The count runs a word merge per conflict, so it is never computed here. Until the background check for this
        // session lands the wand keeps its previous state, and only a slow check (the timer) makes it say so.
        var checking = shown && !ReferenceEquals(_simpleSession, session);
        if (!checking)
        {
            _checkingTimer?.Stop();
            _checkingShown = false;
        }
        if (!checking || _checkingShown)
        {
            var simple = shown && !checking && _simpleCount > 0;
            ResolveSimpleButton.IsEnabled = simple;
            ToolTip.SetTip(ResolveSimpleButton, checking ? "Checking for simple conflicts…" : simple ? "Resolve simple conflicts" : "No simple conflicts left");
        }
        AcceptCurrentButton.IsEnabled = AcceptIncomingButton.IsEnabled = AcceptCurrentItem.IsEnabled = AcceptIncomingItem.IsEnabled = shown && _canAccept;
        ApplyMergeButton.IsEnabled = CanApplyNow;
        ToolTip.SetTip(ApplyMergeButton, !shown ? null
            : _outsideChange ? "This file changed outside Treesi. Reload it before applying"
            : !session.IsComplete ? "Resolve every conflict before applying"
            : $"Write the result to {Model!.Path} and mark it resolved");
        RestoreGitResultItem.IsEnabled = shown;
        UpdatePosition();
        ScheduleFit();

        static string Count(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count} {noun}s";
    }

    /// <summary>The region framed as the target, for tests; null when there is none.</summary>
    internal int? Target => _target;

    private void ShowTarget()
    {
        var target = Model is null ? null : _target;
        _currentDecoration.Target = _resultDecoration.Target = _incomingDecoration.Target = target;
        CurrentGutter.Target = IncomingGutter.Target = target;
        UpdatePosition();
        UpdateWarningNotice();
        ScheduleFit();
    }

    // "3 of 8" among the changes and conflicts the arrows stop at, while one of them is the target.
    private void UpdatePosition()
    {
        var regions = _session.Regions;
        if (Model is null || _target is not { } target || target >= regions.Count || !IsStop(regions[target]))
        {
            MergePosition.Text = "";
            MergePosition.IsVisible = false;
            return;
        }
        var stops = regions.Count(IsStop);
        var position = regions.Take(target + 1).Count(IsStop);
        MergePosition.Text = $"{position} of {stops}";
        MergePosition.IsVisible = true;
    }

    // A narrow header keeps every action and the counter's whole text, in two steps: first the re-apply buttons keep
    // only their arrows, then Accept current and Accept incoming move into the options menu. The counter's column takes
    // what is left and would trim it, so its untrimmed width is measured from its text. Hidden parts measure nothing, so
    // their widths are kept from the last time they were shown.
    private void FitToolbar()
    {
        var available = MergeToolbar.Bounds.Width - MergeToolbar.Padding.Left - MergeToolbar.Padding.Right;
        if (available <= 0) return;
        var labels = ReapplyLabels().ToList();
        var reapplyShown = ReapplyCurrentButton.IsVisible;
        if (_toolbarLevel == 0 && reapplyShown) _labelsWidth = labels.Sum(label => label.DesiredSize.Width + ((label.Parent as StackPanel)?.Spacing ?? 0));
        if (_toolbarLevel < 2) _acceptWidth = AcceptCurrentButton.DesiredSize.Width + AcceptIncomingButton.DesiredSize.Width;
        var shown = MergeToolbarItems.Children.Where(child => child.IsVisible && child != MergeCounter).Sum(child => child.DesiredSize.Width)
            + MergeToolbarItems.ColumnSpacing * (MergeToolbarItems.ColumnDefinitions.Count - 1) + CounterWidth();
        // Hidden re-apply buttons have no names to drop.
        var labelsWidth = reapplyShown ? _labelsWidth : 0;
        var full = shown + (_toolbarLevel >= 1 ? labelsWidth : 0) + (_toolbarLevel >= 2 ? _acceptWidth : 0);
        var level = full <= available ? 0 : full - labelsWidth <= available ? 1 : 2;
        if (level == _toolbarLevel) return;
        _toolbarLevel = level;
        foreach (var label in labels) label.IsVisible = level == 0;
        AcceptCurrentButton.IsVisible = AcceptIncomingButton.IsVisible = level < 2;
        AcceptCurrentItem.IsVisible = AcceptIncomingItem.IsVisible = AcceptItemsSeparator.IsVisible = level == 2;
    }

    // The counter and the position change their text before layout measures them again, so the fit waits for layout.
    private void ScheduleFit()
    {
        if (_fitScheduled) return;
        _fitScheduled = true;
        Dispatcher.UIThread.Post(() => { _fitScheduled = false; FitToolbar(); }, DispatcherPriority.Background);
    }

    private IEnumerable<TextBlock> ReapplyLabels() =>
        new[] { ReapplyCurrentButton, ReapplyBothButton, ReapplyIncomingButton }
            .Select(button => button.Content is Panel { Children: [_, TextBlock label] } ? label : null).OfType<TextBlock>();

    private double CounterWidth()
    {
        if (string.IsNullOrEmpty(MergeCounter.Text)) return 0;
        var text = new Avalonia.Media.FormattedText(MergeCounter.Text, System.Globalization.CultureInfo.CurrentCulture, Avalonia.Media.FlowDirection.LeftToRight,
            new Avalonia.Media.Typeface(MergeCounter.FontFamily, MergeCounter.FontStyle, MergeCounter.FontWeight), MergeCounter.FontSize, null);
        return Math.Ceiling(text.WidthIncludingTrailingWhitespace) + MergeCounter.Margin.Left + MergeCounter.Margin.Right;
    }

    private void Reveal(int row)
    {
        if (ResultEditor.FindDescendantOfType<ScrollViewer>() is not { } scroller || ResultEditor.Document.LineCount == 0) return;
        row = Math.Clamp(row, 1, ResultEditor.Document.LineCount);
        var document = ResultEditor.Document;
        _ = Land();

        async Task Land()
        {
            var landed = await DiffMotion.ScrollAsync(scroller, DiffScrollLink.ReadingOffset(ResultEditor, scroller, row));
            // Wrapped rows measured on arrival can move the destination; keep it at the reading line while they settle.
            if (landed && ResultEditor.WordWrap && ReferenceEquals(ResultEditor.Document, document)) DiffScrollLink.KeepReading(ResultEditor, scroller, row);
        }
    }
}
