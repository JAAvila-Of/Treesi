using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;
using Treesi.Desktop.Appearance;
using Treesi.Domain;

namespace Treesi.Desktop.Merging;

/// <summary>What a channel glyph does to its region: take the channel's side, discard it, or revert what was applied.</summary>
public enum MergeAction { Take, Discard, Revert }

/// <summary>
/// The channel between one side of the merge editor and its result. It shows line numbers next to the code, the
/// current side's and the result's in the channel on the result's left and the incoming side's in the other, and joins each region across them with a band in the region's colours, following both editors as they scroll
/// and wrap. Panes keep their own lines, so a band runs between ranges of different heights, narrowing to an insertion
/// point where a pane has no rows. Between the numbers sit the region's actions: » or « takes the side, × discards it
/// and ✓ marks what is applied, reverting it on click; a conflict the word merge resolved shows ✦ instead of ✓. The actions are buttons, so they take focus and have names, and
/// only the regions on screen get one; the buttons are reused as the editors scroll.
/// </summary>
public sealed class MergeGutter : Control
{
    /// <summary>The side of an action's square hit target.</summary>
    public const double GlyphSize = 16;

    private const double NumberPadding = 4, CharacterWidth = 6.7, Inset = 2, Gap = 2;
    private const double ConnectorWidth = Inset * 2 + GlyphSize * 2 + Gap;
    private readonly List<Button> _buttons = [];
    private readonly Dictionary<string, IBrush> _brushes = [];
    private readonly Dictionary<(string?, string?), Pen> _edges = [];
    private Pen? _targetEdge;
    private TextEditor? _left, _right;
    private MergeSession? _session;
    private MergeLayout? _layout;
    private int _digits = 2;
    private int? _target;

    /// <summary>The side this channel joins to the result: the current side on the left of the result, the incoming side on its right.</summary>
    public MergeSide Side { get; set; }

    /// <summary>The region framed as the target, whose band edges take the interaction colour; null when there is none.</summary>
    internal int? Target
    {
        get => _target;
        set { if (_target == value) return; _target = value; InvalidateVisual(); }
    }

    /// <summary>Raised with the region and the action when a glyph is clicked or pressed.</summary>
    public event Action<int, MergeAction>? ActionInvoked;

    public MergeGutter()
    {
        AutomationProperties.SetAccessibilityView(this, AccessibilityView.Raw);
        ActualThemeVariantChanged += (_, _) => { _brushes.Clear(); _edges.Clear(); _targetEdge = null; InvalidateVisual(); };
        ClipToBounds = true;
    }

    private double NumberWidth => NumberPadding * 2 + _digits * CharacterWidth;

    // The result's line numbers are shown once, in the channel on its left; the incoming channel numbers only its side.
    private bool NumbersResult => Side == MergeSide.Current;

    private double LeftEdge => NumbersResult ? NumberWidth : 0;

    private TextEditor? SideEditor => Side == MergeSide.Current ? _left : _right;

    internal void Attach(TextEditor left, TextEditor right)
    {
        _left = left; _right = right;
        foreach (var view in new[] { left.TextArea.TextView, right.TextArea.TextView })
        {
            view.ScrollOffsetChanged += (_, _) => InvalidateVisual();
            view.VisualLinesChanged += (_, _) => InvalidateVisual();
        }
        // The actions sit beside the side's rows, so they move when that side scrolls or rewraps.
        SideEditor!.TextArea.TextView.VisualLinesChanged += (_, _) => PlaceActions();
        SideEditor.TextArea.TextView.ScrollOffsetChanged += (_, _) => PlaceActions();
    }

    internal void Show(MergeSession? session, MergeLayout? layout)
    {
        _session = session; _layout = layout;
        var rows = layout is null ? 0 : Math.Max(Last(layout.Result), Last(layout.Side(Side)));
        _digits = Math.Max(2, rows.ToString(CultureInfo.InvariantCulture).Length);
        InvalidateMeasure(); InvalidateVisual();
        PlaceActions();

        static int Last(IReadOnlyList<MergeRows> runs) => runs.Count == 0 ? 0 : runs[^1].Start + runs[^1].Count;
    }

    /// <summary>The visible action button with this automation name for a region, or null when it is not on screen.</summary>
    internal Button? Action(int region, string name) =>
        _buttons.FirstOrDefault(button => button.IsVisible && button.Tag is Slot slot && slot.Region == region && slot.Name == name);

    /// <summary>
    /// The actions a channel offers for a region. A conflict offers to take or discard the side until the side is taken,
    /// then ✓ to revert it; a word merge offers ✓ and taking a side instead. A change of the channel's side offers ✓ while
    /// applied and the take arrow once reverted. Hand-edited and unchanged regions offer nothing.
    /// </summary>
    internal static IEnumerable<(MergeAction Action, bool Automatic)> Actions(MergeRegionState state, MergeSide side)
    {
        if (state.Status is MergeRegionStatus.Edited or MergeRegionStatus.Unchanged) yield break;
        var kind = state.Region.Kind;
        if (kind == MergeRegionKind.Conflict)
        {
            if (state.Status == MergeRegionStatus.AutoResolved) { yield return (MergeAction.Revert, true); yield return (MergeAction.Take, false); }
            else if (state.Taken.Contains(side)) yield return (MergeAction.Revert, false);
            else
            {
                yield return (MergeAction.Take, false);
                if (!state.Discarded.Contains(side)) yield return (MergeAction.Discard, false);
            }
            yield break;
        }
        var own = kind == MergeRegionKind.Both || kind == (side == MergeSide.Current ? MergeRegionKind.Current : MergeRegionKind.Incoming);
        if (!own) yield break;
        if (state.Status == MergeRegionStatus.Applied) yield return (MergeAction.Revert, false);
        else if (state.Status == MergeRegionStatus.Reverted) yield return (MergeAction.Take, false);
    }

    /// <summary>The accessible name of an action in a channel, such as "Take incoming".</summary>
    internal static string ActionName(MergeAction action, MergeSide side) => action switch
    {
        MergeAction.Take => side == MergeSide.Current ? "Take current" : "Take incoming",
        MergeAction.Discard => side == MergeSide.Current ? "Discard current" : "Discard incoming",
        _ => "Revert change"
    };

    // A word merge is marked with the wand's ✦ instead of ✓, so it reads as resolved by Treesi rather than taken.
    private static string Glyph(MergeAction action, MergeSide side, bool automatic) => action switch
    {
        MergeAction.Take => side == MergeSide.Current ? "»" : "«",
        MergeAction.Discard => "×",
        _ => automatic ? "✦" : "✓"
    };

    // The drawn shape of each glyph: a path centred in the square, so it sits on the middle of its row in any font.
    private static Geometry Shape(string glyph) => glyph switch
    {
        "»" => ReviewGlyphs.TakeRight,
        "«" => ReviewGlyphs.TakeLeft,
        "×" => ReviewGlyphs.Close,
        "✦" => ReviewGlyphs.Sparkle,
        _ => ReviewGlyphs.Check
    };

    /// <summary>The glyph an action button shows, such as "»" or "✓"; null for a button not standing for an action.</summary>
    internal static string? GlyphOf(Button button) =>
        button.Tag is Slot slot ? Glyph(slot.Action, slot.Name.EndsWith("current", StringComparison.Ordinal) ? MergeSide.Current : MergeSide.Incoming, slot.Automatic) : null;

    /// <summary>Raised when the focused action went away and no other action of its region is left to take the focus.</summary>
    public event Action? FocusReleased;

    /// <summary>
    /// Releases the focus of a focused glyph, for a step that renumbers the regions: a glyph stands for a region by its
    /// index, so after an undo or redo that adds or removes regions it could act on another region.
    /// </summary>
    internal void ReleaseFocus()
    {
        if (_buttons.Any(button => button.IsFocused)) FocusReleased?.Invoke();
    }

    // Gives each region on screen its actions. A button keeps standing for the same region and action while that action
    // is offered, so a focused glyph never turns into another region's glyph under the keyboard; a focused glyph whose
    // action went away hands the focus to another action of its region, or releases it.
    private void PlaceActions()
    {
        var slots = new List<Slot>();
        if (_session is { } session && _layout is { } layout && SideEditor?.TextArea.TextView is { VisualLinesValid: true } view && view.VisualLines.Count > 0)
        {
            var firstRow = view.VisualLines[0].FirstDocumentLine.LineNumber;
            var lastRow = view.VisualLines[^1].LastDocumentLine.LineNumber;
            var runs = layout.Side(Side);
            for (var index = 0; index < session.Regions.Count && index < runs.Count; index++)
            {
                var run = runs[index];
                // A region without rows on this side still has its insertion point, which may be the row after the last.
                if (run.Start + Math.Max(run.Count, 1) - 1 < firstRow || run.Start > lastRow + 1) continue;
                var column = 0;
                foreach (var (action, automatic) in Actions(session.Regions[index], Side))
                    slots.Add(new Slot(index, action, ActionName(action, Side), automatic, column++));
            }
        }
        var focused = _buttons.FirstOrDefault(button => button.IsFocused);
        var wanted = slots.Select(slot => slot.Key).ToHashSet();
        var kept = new Dictionary<(int, MergeAction), Button>();
        foreach (var button in _buttons)
            if (button.IsVisible && button.Tag is Slot slot && wanted.Contains(slot.Key)) kept.TryAdd(slot.Key, button);
        // A focused button whose action went away is not reused for another one.
        var free = new Queue<Button>(_buttons.Where(button => !kept.ContainsValue(button) && button != focused));
        var order = 0;
        foreach (var slot in slots)
        {
            if (!kept.TryGetValue(slot.Key, out var button)) button = free.Count > 0 ? free.Dequeue() : CreateButton();
            Assign(button, slot, order++);
        }
        foreach (var button in free) button.IsVisible = false;
        if (focused is not null && !kept.ContainsValue(focused))
        {
            focused.IsVisible = false;
            var region = (focused.Tag as Slot)?.Region;
            var next = _buttons.Where(button => button.IsVisible && button.Tag is Slot slot && slot.Region == region)
                .OrderBy(button => ((Slot)button.Tag!).Column).FirstOrDefault();
            if (next is not null) next.Focus(NavigationMethod.Tab);
            else FocusReleased?.Invoke();
        }
        InvalidateArrange();
    }

    private void Assign(Button button, Slot slot, int order)
    {
        button.IsVisible = true;
        // Tab moves through the glyphs in file order, whichever buttons they reuse.
        KeyboardNavigation.SetTabIndex(button, order);
        if (Equals(button.Tag, slot)) return;
        button.Tag = slot;
        button.Content = new Avalonia.Controls.Shapes.Path { Data = Shape(Glyph(slot.Action, Side, slot.Automatic)) };
        button.Classes.Set("applied", slot.Action == MergeAction.Revert);
        button.Classes.Set("automatic", slot.Automatic);
        AutomationProperties.SetName(button, slot.Name);
        ToolTip.SetTip(button, slot.Automatic ? "Resolved automatically · click to revert" : slot.Name);
    }

    private Button CreateButton()
    {
        var button = new Button { Classes = { "merge-action" }, Width = GlyphSize, Height = GlyphSize };
        button.Click += OnActionClick;
        VisualChildren.Add(button);
        LogicalChildren.Add(button);
        _buttons.Add(button);
        return button;
    }

    private void OnActionClick(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: Slot slot }) ActionInvoked?.Invoke(slot.Region, slot.Action);
        args.Handled = true;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var button in _buttons) button.Measure(new Size(GlyphSize, GlyphSize));
        return new(NumberWidth * (NumbersResult ? 2 : 1) + ConnectorWidth, 0);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var view = SideEditor?.TextArea.TextView;
        var lineHeight = view?.DefaultLineHeight ?? GlyphSize;
        foreach (var button in _buttons)
        {
            if (!button.IsVisible || button.Tag is not Slot slot || _layout is not { } layout || view is not { VisualLinesValid: true })
            {
                button.Arrange(default);
                continue;
            }
            var run = layout.Side(Side)[slot.Region];
            var (top, bottom) = ConnectorDrawing.Range(this, view, run.Start, run.Count);
            // Centred on the region's first row, or on its insertion point; kept on screen while the region is.
            var y = run.Count > 0 ? top + (Math.Min(lineHeight, bottom - top) - GlyphSize) / 2 : top - GlyphSize / 2;
            if (y < 0 && bottom - GlyphSize > 0) y = Math.Min(0, bottom - GlyphSize);
            var x = Side == MergeSide.Current
                ? LeftEdge + Inset + slot.Column * (GlyphSize + Gap)
                : LeftEdge + ConnectorWidth - Inset - GlyphSize - slot.Column * (GlyphSize + Gap);
            button.Arrange(new Rect(Math.Round(x), Math.Round(y), GlyphSize, GlyphSize));
        }
        return finalSize;
    }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        context.FillRectangle(Brush("Diff.Gutter"), bounds);
        var border = Brush("Border.Default");
        context.FillRectangle(border, new Rect(0, 0, 1, bounds.Height));
        context.FillRectangle(border, new Rect(bounds.Width - 1, 0, 1, bounds.Height));
        if (_session is not { } session || _layout is not { } layout ||
            _left?.TextArea.TextView is not { VisualLinesValid: true } left || _right?.TextArea.TextView is not { VisualLinesValid: true } right) return;
        var sideIsLeft = Side == MergeSide.Current;
        var sidePane = sideIsLeft ? MergePane.Current : MergePane.Incoming;
        var sideRows = layout.Side(Side);
        var leftEdge = LeftEdge; var rightEdge = LeftEdge + ConnectorWidth;
        for (var index = 0; index < session.Regions.Count; index++)
        {
            var state = session.Regions[index];
            var (side, result) = (sideRows[index], layout.Result[index]);
            if (!MergeLayout.Linked(state) && side.Count == result.Count) continue;
            var sideTone = MergeTones.For(sidePane, state);
            var resultTone = MergeTones.For(MergePane.Result, state);
            // A change from the other side only needs a band where it makes the panes' heights differ, so the eye can
            // follow the rows across; it is not this side's to take or discard.
            var own = sideTone is not null || state.Region.Kind == MergeRegionKind.Conflict;
            if (!own && side.Count == result.Count) continue;
            var (leftRun, rightRun) = sideIsLeft ? (side, result) : (result, side);
            var (leftTone, rightTone) = sideIsLeft ? (sideTone, resultTone) : (resultTone, sideTone);
            var (leftTop, leftBottom) = ConnectorDrawing.Range(this, left, leftRun.Start, leftRun.Count);
            var (rightTop, rightBottom) = ConnectorDrawing.Range(this, right, rightRun.Start, rightRun.Count);
            if (Math.Max(leftBottom, rightBottom) < 0 || Math.Min(leftTop, rightTop) > bounds.Height) continue;
            // An uncoloured end, such as a change reverted in the result, takes the other end's edge colour.
            var edge = own ? Edge((leftTone ?? rightTone)?.Marker, (rightTone ?? leftTone)?.Marker) : null;
            ConnectorDrawing.Connect(context, Fill(leftTone), Fill(rightTone), edge, leftEdge, rightEdge, bounds.Width,
                leftTop, leftBottom, rightTop, rightBottom, leftRun.Count > 0, rightRun.Count > 0);
        }
        // The target's band is outlined in the interaction colour, joining its frames in the two panes.
        if (_target is { } target && target < session.Regions.Count)
        {
            var (side, result) = (sideRows[target], layout.Result[target]);
            var (leftRun, rightRun) = sideIsLeft ? (side, result) : (result, side);
            var (leftTop, leftBottom) = ConnectorDrawing.Range(this, left, leftRun.Start, leftRun.Count);
            var (rightTop, rightBottom) = ConnectorDrawing.Range(this, right, rightRun.Start, rightRun.Count);
            _targetEdge ??= new Pen(Brush(MergeDecoration.TargetBrush), 1.5);
            ConnectorDrawing.Connect(context, Brushes.Transparent, Brushes.Transparent, _targetEdge, leftEdge, rightEdge, bounds.Width,
                leftTop, leftBottom, rightTop, rightBottom, false, false);
        }
        var typeface = new Typeface(_left.FontFamily);
        var numbers = Brush("Text.Subtle");
        // The incoming channel's left pane is the result, numbered by the channel on the result's other side.
        if (Side == MergeSide.Current)
            ConnectorDrawing.Numbers(context, this, left, typeface, numbers, row => Number(left, row), text => NumberWidth - NumberPadding - text.Width);
        ConnectorDrawing.Numbers(context, this, right, typeface, numbers, row => Number(right, row), _ => rightEdge + NumberPadding);
    }

    // The empty row after a final line break is not a line of the file.
    private static int? Number(TextView view, int row) =>
        view.Document is { } document && row == document.LineCount && row > 1 && document.GetLineByNumber(row).Length == 0 ? null : row;

    private IBrush Fill(MergeTone? tone) => tone is { } value ? Brush(value.Background) : Brushes.Transparent;

    // Edges depend only on the two marker colours, so each pair is made once per theme.
    private Pen Edge(string? left, string? right)
    {
        if (_edges.TryGetValue((left, right), out var pen)) return pen;
        IBrush Marker(string? key) => key is null ? Brushes.Transparent : Brush(key);
        return _edges[(left, right)] = new Pen(ConnectorDrawing.Across(Marker(left), Marker(right)), 1);
    }

    private IBrush Brush(string name)
    {
        if (_brushes.TryGetValue(name, out var brush)) return brush;
        return _brushes[name] = this.FindResource(ActualThemeVariant, name) as IBrush ?? Brushes.Gray;
    }

    /// <summary>What a reused button stands for: its region, action and place in the row of glyphs.</summary>
    private sealed record Slot(int Region, MergeAction Action, string Name, bool Automatic, int Column)
    {
        public (int, MergeAction) Key => (Region, Action);
    }
}
