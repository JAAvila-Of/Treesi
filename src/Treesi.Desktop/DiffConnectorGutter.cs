using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;

namespace Treesi.Desktop;

/// <summary>
/// The channel between the two sides of a split diff. It shows each side's line numbers next to its code and joins
/// every changed block across the sides with a shape in the block's colours, following both editors as they scroll.
/// In the classic scheme a replaced block runs from red on the left to green on the right.
/// </summary>
public sealed class DiffConnectorGutter : Control
{
    private const double NumberPadding = 8, ConnectorWidth = 30, CharacterWidth = 6.7;
    private TextEditor? _before, _after;
    private SplitDiff? _split;
    private int _digits = 4;
    private DiffColorScheme _scheme = DiffColorScheme.Classic;

    /// <summary>How changes are coloured: red and green, or block colours while reviewing a conflict.</summary>
    public DiffColorScheme ColorScheme
    {
        get => _scheme;
        set { _scheme = value; InvalidateVisual(); }
    }

    public DiffConnectorGutter()
    {
        Avalonia.Automation.AutomationProperties.SetAccessibilityView(this, Avalonia.Automation.AccessibilityView.Raw);
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
        ClipToBounds = true;
    }

    /// <summary>The split shown, for tests and for the scroll synchronisation.</summary>
    public SplitDiff? Split => _split;

    internal double NumberWidth => NumberPadding * 2 + _digits * CharacterWidth;

    internal void Attach(TextEditor before, TextEditor after)
    {
        _before = before; _after = after;
        foreach (var view in new[] { before.TextArea.TextView, after.TextArea.TextView })
        {
            view.ScrollOffsetChanged += (_, _) => InvalidateVisual();
            view.VisualLinesChanged += (_, _) => InvalidateVisual();
        }
    }

    internal void Show(SplitDiff? split)
    {
        _split = split;
        var maximum = 0;
        if (split is not null)
            foreach (var line in split.Before.Lines.Values.Concat(split.After.Lines.Values))
                maximum = Math.Max(maximum, Math.Max(line.OldLine ?? 0, line.NewLine ?? 0));
        _digits = Math.Max(3, maximum.ToString(CultureInfo.InvariantCulture).Length);
        InvalidateMeasure(); InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize) => new(NumberWidth * 2 + ConnectorWidth, 0);

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        context.FillRectangle(Brush("Diff.Gutter"), bounds);
        var border = Brush("Border.Default");
        context.FillRectangle(border, new Rect(0, 0, 1, bounds.Height));
        context.FillRectangle(border, new Rect(bounds.Width - 1, 0, 1, bounds.Height));
        if (_split is null || _before?.TextArea.TextView is not { VisualLinesValid: true } left || _after?.TextArea.TextView is not { VisualLinesValid: true } right) return;
        var leftEdge = NumberWidth; var rightEdge = NumberWidth + ConnectorWidth;
        // Separators exist on both sides; a band in the channel carries them across.
        if (_split.Before.Separators is { } leftSeparators && _split.After.Separators is { } rightSeparators)
            for (var index = 0; index < Math.Min(leftSeparators.Count, rightSeparators.Count); index++)
            {
                var (leftTop, leftBottom) = Range(left, leftSeparators[index], 1);
                var (rightTop, rightBottom) = Range(right, rightSeparators[index], 1);
                if (Math.Max(leftBottom, rightBottom) < 0 || Math.Min(leftTop, rightTop) > bounds.Height) continue;
                var band = Brush("Diff.HunkBackground");
                ConnectorDrawing.Connect(context, band, band, null, leftEdge, rightEdge, bounds.Width, leftTop, leftBottom, rightTop, rightBottom, true, true);
            }
        foreach (var block in _split.Blocks)
        {
            var (leftTop, leftBottom) = Range(left, block.BeforeRow, block.BeforeCount);
            var (rightTop, rightBottom) = Range(right, block.AfterRow, block.AfterCount);
            if (Math.Max(leftBottom, rightBottom) < 0 || Math.Min(leftTop, rightTop) > bounds.Height) continue;
            var (beforeTone, afterTone) = DiffColors.Sides(_scheme, block.Kind);
            ConnectorDrawing.Connect(context, Brush(DiffColors.Background(beforeTone)), Brush(DiffColors.Background(afterTone)),
                new Pen(ConnectorDrawing.Across(Brush(DiffColors.Marker(beforeTone)), Brush(DiffColors.Marker(afterTone))), 1),
                leftEdge, rightEdge, bounds.Width, leftTop, leftBottom, rightTop, rightBottom, block.BeforeCount > 0, block.AfterCount > 0);
        }
        Numbers(context, left, _split.Before, before: true);
        Numbers(context, right, _split.After, before: false);
    }

    /// <summary>
    /// The top and bottom of a run of rows in gutter coordinates, spanning every visual row of a wrapped line; a run
    /// without rows is a line at its insertion point.
    /// </summary>
    internal (double Top, double Bottom) Range(TextView view, int row, int count) => ConnectorDrawing.Range(this, view, row, count);

    private void Numbers(DrawingContext context, TextView view, DiffDocument document, bool before) =>
        ConnectorDrawing.Numbers(context, this, view, new Typeface(_before!.FontFamily), Brush("Text.Subtle"),
            row => document.Lines.TryGetValue(row, out var line) ? before ? line.OldLine : line.NewLine : null,
            text => before ? NumberWidth - NumberPadding - text.Width : NumberWidth + ConnectorWidth + NumberPadding);

    private IBrush Brush(string name) => this.FindResource(ActualThemeVariant, name) as IBrush ?? Brushes.Gray;
}

/// <summary>
/// The drawing shared by the channels between code panes: the vertical extent of a run of rows, the curved band that
/// joins a run on one side to its counterpart on the other, and the line numbers beside each pane.
/// </summary>
internal static class ConnectorDrawing
{
    /// <summary>
    /// The top and bottom of a run of rows in <paramref name="owner"/>'s coordinates, spanning every visual row of a
    /// wrapped line; a run without rows is a line at its insertion point.
    /// </summary>
    public static (double Top, double Bottom) Range(Visual owner, TextView view, int row, int count)
    {
        var offset = (view.TranslatePoint(default, owner)?.Y ?? 0) - view.VerticalOffset;
        var top = VisualRows.Top(view, row);
        var bottom = count == 0 ? top : VisualRows.Bottom(view, row + count - 1);
        return (top + offset, bottom + offset);
    }

    /// <summary>
    /// Fills each side's number column for its range and joins the ranges with curved edges, the way the eye follows a
    /// change across the channel. A side without rows narrows to its insertion point.
    /// </summary>
    public static void Connect(DrawingContext context, IBrush leftFill, IBrush rightFill, Pen? edge, double leftEdge, double rightEdge, double width,
        double leftTop, double leftBottom, double rightTop, double rightBottom, bool leftRows, bool rightRows)
    {
        if (leftRows) context.FillRectangle(leftFill, new Rect(1, leftTop, leftEdge - 1, leftBottom - leftTop));
        if (rightRows) context.FillRectangle(rightFill, new Rect(rightEdge, rightTop, width - rightEdge - 1, rightBottom - rightTop));
        var fill = Across(leftFill, rightFill);
        var shape = new StreamGeometry();
        using (var draw = shape.Open())
        {
            draw.BeginFigure(new Point(leftEdge, leftTop), true);
            Curve(draw, leftEdge, leftTop, rightEdge, rightTop);
            draw.LineTo(new Point(rightEdge, rightBottom));
            Curve(draw, rightEdge, rightBottom, leftEdge, leftBottom);
            draw.EndFigure(true);
        }
        context.DrawGeometry(fill, null, shape);
        if (edge is null) return;
        foreach (var (fromY, toY) in new[] { (leftTop, rightTop), (leftBottom, rightBottom) })
        {
            var line = new StreamGeometry();
            using (var draw = line.Open()) { draw.BeginFigure(new Point(leftEdge, fromY), false); Curve(draw, leftEdge, fromY, rightEdge, toY); draw.EndFigure(false); }
            context.DrawGeometry(null, edge, line);
        }
    }

    /// <summary>One brush when both sides share a colour; otherwise a blend from the left colour to the right one across the channel.</summary>
    public static IBrush Across(IBrush left, IBrush right) =>
        ReferenceEquals(left, right) || left is not ISolidColorBrush from || right is not ISolidColorBrush to || from.Color == to.Color ? left
        : new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, .5, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, .5, RelativeUnit.Relative),
            GradientStops = { new GradientStop(from.Color, 0), new GradientStop(to.Color, 1) }
        };

    private static void Curve(StreamGeometryContext draw, double fromX, double fromY, double toX, double toY)
    {
        var middle = (fromX + toX) / 2;
        draw.CubicBezierTo(new Point(middle, fromY), new Point(middle, toY), new Point(toX, toY));
    }

    /// <summary>
    /// Draws the number of each shown row of <paramref name="view"/> on the first visual row of its line, at the
    /// horizontal position <paramref name="x"/> gives for the measured text. Rows without a number are skipped.
    /// </summary>
    public static void Numbers(DrawingContext context, Visual owner, TextView view, Typeface typeface, IBrush brush,
        Func<int, int?> number, Func<FormattedText, double> x)
    {
        var offset = view.TranslatePoint(default, owner)?.Y ?? 0;
        foreach (var visual in view.VisualLines)
        {
            if (number(visual.FirstDocumentLine.LineNumber) is not { } value) continue;
            var text = new FormattedText(value.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 11, brush);
            context.DrawText(text, new Point(x(text), visual.VisualTop - view.VerticalOffset + offset + 1));
        }
    }
}
