using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;
using Treesi.Domain;

namespace Treesi.Desktop.Merging;

/// <summary>
/// The channel between one side of the merge editor and its result. It shows both panes' line numbers next to their
/// code and joins each region across them with a band in the region's colours, following both editors as they scroll
/// and wrap. Panes keep their own lines, so a band runs between ranges of different heights, narrowing to an insertion
/// point where a pane has no rows. The middle of the channel is left for the region actions.
/// </summary>
public sealed class MergeGutter : Control
{
    private const double NumberPadding = 4, ConnectorWidth = 22, CharacterWidth = 6.7;
    private TextEditor? _left, _right;
    private MergeSession? _session;
    private MergeLayout? _layout;
    private int _digits = 2;

    /// <summary>The side this channel joins to the result: the current side on the left of the result, the incoming side on its right.</summary>
    public MergeSide Side { get; set; }

    public MergeGutter()
    {
        Avalonia.Automation.AutomationProperties.SetAccessibilityView(this, Avalonia.Automation.AccessibilityView.Raw);
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
        ClipToBounds = true;
    }

    private double NumberWidth => NumberPadding * 2 + _digits * CharacterWidth;

    internal void Attach(TextEditor left, TextEditor right)
    {
        _left = left; _right = right;
        foreach (var view in new[] { left.TextArea.TextView, right.TextArea.TextView })
        {
            view.ScrollOffsetChanged += (_, _) => InvalidateVisual();
            view.VisualLinesChanged += (_, _) => InvalidateVisual();
        }
    }

    internal void Show(MergeSession? session, MergeLayout? layout)
    {
        _session = session; _layout = layout;
        var rows = layout is null ? 0 : Math.Max(Last(layout.Result), Last(layout.Side(Side)));
        _digits = Math.Max(2, rows.ToString(CultureInfo.InvariantCulture).Length);
        InvalidateMeasure(); InvalidateVisual();

        static int Last(IReadOnlyList<MergeRows> runs) => runs.Count == 0 ? 0 : runs[^1].Start + runs[^1].Count;
    }

    protected override Size MeasureOverride(Size availableSize) => new(NumberWidth * 2 + ConnectorWidth, 0);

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
            var edge = own ? new Pen(ConnectorDrawing.Across(Marker(leftTone ?? rightTone), Marker(rightTone ?? leftTone)), 1) : null;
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

    private IBrush Marker(MergeTone? tone) => tone is { } value ? Brush(value.Marker) : Brushes.Transparent;

    private IBrush Brush(string name) => this.FindResource(ActualThemeVariant, name) as IBrush ?? Brushes.Gray;
}
