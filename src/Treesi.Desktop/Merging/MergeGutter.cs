using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;
using Treesi.Domain;

namespace Treesi.Desktop.Merging;

/// <summary>What a channel glyph does to its region: take the channel's side, discard it, or revert what was applied.</summary>
public enum MergeAction { Take, Discard, Revert }

/// <summary>
/// The channel between one side of the merge editor and its result. It shows both panes' line numbers next to their
/// code and joins each region across them with a band in the region's colours, following both editors as they scroll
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
    private TextEditor? _left, _right;
    private MergeSession? _session;
    private MergeLayout? _layout;
    private int _digits = 2;

    /// <summary>The side this channel joins to the result: the current side on the left of the result, the incoming side on its right.</summary>
    public MergeSide Side { get; set; }

    /// <summary>Raised with the region and the action when a glyph is clicked or pressed.</summary>
    public event Action<int, MergeAction>? ActionInvoked;

    public MergeGutter()
    {
        AutomationProperties.SetAccessibilityView(this, AccessibilityView.Raw);
        ActualThemeVariantChanged += (_, _) => { _brushes.Clear(); _edges.Clear(); InvalidateVisual(); };
        ClipToBounds = true;
    }

    private double NumberWidth => NumberPadding * 2 + _digits * CharacterWidth;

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

    // Gives each region on screen its actions, reusing the buttons already made, and hides the rest.
    private void PlaceActions()
    {
        var used = 0;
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
                    Assign(used++, new Slot(index, action, ActionName(action, Side), automatic, column++));
            }
        }
        for (var index = used; index < _buttons.Count; index++) _buttons[index].IsVisible = false;
        InvalidateArrange();
    }

    private void Assign(int position, Slot slot)
    {
        if (position == _buttons.Count) _buttons.Add(CreateButton());
        var button = _buttons[position];
        button.IsVisible = true;
        if (Equals(button.Tag, slot)) return;
        button.Tag = slot;
        button.Content = Glyph(slot.Action, Side, slot.Automatic);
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
        return new(NumberWidth * 2 + ConnectorWidth, 0);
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
                ? NumberWidth + Inset + slot.Column * (GlyphSize + Gap)
                : NumberWidth + ConnectorWidth - Inset - GlyphSize - slot.Column * (GlyphSize + Gap);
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
        var leftEdge = NumberWidth; var rightEdge = NumberWidth + ConnectorWidth;
        for (var index = 0; index < session.Regions.Count; index++)
        {
            var state = session.Regions[index];
            if (state.Region.Kind == MergeRegionKind.Unchanged) continue;
            var (side, result) = (sideRows[index], layout.Result[index]);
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
        var typeface = new Typeface(_left.FontFamily);
        var numbers = Brush("Text.Subtle");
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
    private sealed record Slot(int Region, MergeAction Action, string Name, bool Automatic, int Column);
}
