using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using System.Globalization;

namespace Treesi.Desktop.Graph;

/// <summary>
/// Draws one graph row. Lanes wider than the column are pinned to its trailing edge, so every node stays visible
/// while the person narrows the column.
/// </summary>
public sealed class GraphLaneCanvas : Control
{
    private const double NodeRadius = 10, CornerRadius = 10;
    private FormattedText? _avatar;
    private GraphRow? _avatarRow;
    private static readonly Typeface AvatarTypeface = new("Segoe UI, SF Pro Text, Noto Sans, sans-serif", FontStyle.Normal, FontWeight.SemiBold);
    public static readonly StyledProperty<GraphRow?> RowProperty = AvaloniaProperty.Register<GraphLaneCanvas, GraphRow?>(nameof(Row));
    public static readonly StyledProperty<bool> SelectedProperty = AvaloniaProperty.Register<GraphLaneCanvas, bool>(nameof(Selected));
    /// <summary>Selection emphasis from 0 to 1; styles animate it when motion is enabled.</summary>
    public static readonly StyledProperty<double> EmphasisProperty = AvaloniaProperty.Register<GraphLaneCanvas, double>(nameof(Emphasis));
    public static readonly AttachedProperty<double> ColumnWidthProperty =
        AvaloniaProperty.RegisterAttached<GraphLaneCanvas, Control, double>("ColumnWidth", GraphLayout.DefaultColumnWidth, inherits: true);
    public static double GetColumnWidth(Control control) => control.GetValue(ColumnWidthProperty);
    public static void SetColumnWidth(Control control, double value) => control.SetValue(ColumnWidthProperty, value);
    public GraphRow? Row { get => GetValue(RowProperty); set => SetValue(RowProperty, value); }
    public bool Selected { get => GetValue(SelectedProperty); set => SetValue(SelectedProperty, value); }
    public double Emphasis { get => GetValue(EmphasisProperty); set => SetValue(EmphasisProperty, value); }

    static GraphLaneCanvas()
    {
        AffectsRender<GraphLaneCanvas>(RowProperty, EmphasisProperty, ColumnWidthProperty);
        AffectsMeasure<GraphLaneCanvas>(ColumnWidthProperty);
    }

    public GraphLaneCanvas() => ActualThemeVariantChanged += (_, _) => { _avatar = null; InvalidateVisual(); };

    protected override Size MeasureOverride(Size availableSize) =>
        new(Math.Max(GraphLayout.MinimumColumnWidth, GetColumnWidth(this)), double.IsInfinity(availableSize.Height) ? 36 : availableSize.Height);

    /// <summary>Horizontal centre of a lane in a column of the given width; lanes that do not fit share the last position.</summary>
    public static double LaneX(int lane, double width) =>
        Math.Max(GraphLayout.LaneInset, Math.Min(GraphLayout.LaneInset + lane * GraphLayout.LaneSpacing, width - GraphLayout.LaneInset));

    /// <summary>
    /// Anchor points of an edge within a row of the given height. Side edges run along the node's centre line and turn
    /// through one rounded corner into the other lane; the corner is drawn between the second and third points.
    /// </summary>
    public static IReadOnlyList<Point> EdgePoints(GraphSegment segment, Func<int, double> x, double height)
    {
        var middle = height / 2; var from = x(segment.From); var to = x(segment.To);
        switch (segment.Kind)
        {
            case GraphEdge.Through: return [new(from, 0), new(from, height)];
            case GraphEdge.Incoming: return [new(to, 0), new(to, middle)];
            case GraphEdge.Outgoing: return [new(from, middle), new(from, height)];
        }
        var lane = segment.Kind == GraphEdge.Joining ? from : to; var node = segment.Kind == GraphEdge.Joining ? to : from;
        var distance = Math.Abs(lane - node);
        if (distance < .5)
            return segment.Kind == GraphEdge.Joining ? [new(lane, 0), new(lane, middle)] : [new(lane, middle), new(lane, height)];
        var radius = Math.Min(CornerRadius, Math.Min(distance, middle)); var towards = Math.Sign(node - lane);
        return segment.Kind == GraphEdge.Joining
            ? [new(lane, 0), new(lane, middle - radius), new(lane + towards * radius, middle), new(node, middle)]
            : [new(node, middle), new(lane + towards * radius, middle), new(lane, middle + radius), new(lane, height)];
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (Row is not { } row) return;
        var height = Bounds.Height; var middle = height / 2; var width = Bounds.Width;
        double X(int lane) => LaneX(lane, width);
        IBrush LaneBrush(int lane) => (IBrush?)this.FindResource(ActualThemeVariant, "Graph.Lane" + lane % 8) ?? Brushes.DodgerBlue;
        var nodeX = X(row.Lane);
        var color = (LaneBrush(row.Lane) as ISolidColorBrush)?.Color ?? Colors.DodgerBlue;
        var band = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(nodeX, 0, RelativeUnit.Absolute),
            EndPoint = new RelativePoint(Math.Max(nodeX + 1, width), 0, RelativeUnit.Absolute),
            GradientStops = [new GradientStop(Color.FromArgb(0, color.R, color.G, color.B), 0), new GradientStop(Color.FromArgb(58, color.R, color.G, color.B), 1)]
        };
        context.DrawRectangle(band, null, new Rect(nodeX, 3, Math.Max(0, width - nodeX), height - 6), 3, 3);
        // Straight lanes first, so turning edges are drawn over the lanes they cross.
        foreach (var segment in row.Segments.OrderBy(item => item.Kind is GraphEdge.Joining or GraphEdge.Branching))
        {
            var points = EdgePoints(segment, X, height);
            var pen = new Pen(LaneBrush(segment.Kind == GraphEdge.Joining ? segment.From : segment.To), 2, lineCap: PenLineCap.Round);
            if (points.Count == 2) { context.DrawLine(pen, points[0], points[1]); continue; }
            var geometry = new StreamGeometry();
            using (var drawing = geometry.Open())
            {
                drawing.BeginFigure(points[0], false);
                drawing.LineTo(points[1]);
                var corner = segment.Kind == GraphEdge.Joining ? new Point(points[1].X, middle) : new Point(points[2].X, middle);
                drawing.QuadraticBezierTo(corner, points[2]);
                drawing.LineTo(points[3]);
                drawing.EndFigure(false);
            }
            context.DrawGeometry(null, pen, geometry);
        }
        var background = (IBrush?)this.FindResource(ActualThemeVariant, "Surface.Panel") ?? Brushes.Black;
        var emphasis = Math.Clamp(Emphasis, 0, 1);
        if (emphasis > 0)
            context.DrawEllipse(new SolidColorBrush(Color.FromArgb((byte)(64 * emphasis), color.R, color.G, color.B)), null, new(nodeX, middle),
                NodeRadius + 5 * emphasis, NodeRadius + 5 * emphasis);
        if (row.IsHead) context.DrawEllipse(null, new Pen(LaneBrush(row.Lane), 1), new(nodeX, middle), 13, 13);
        context.DrawEllipse(background, new Pen(LaneBrush(row.Lane), (row.Commit.Parents.Count > 1 ? 2.8 : 2) + emphasis * .6), new(nodeX, middle), NodeRadius, NodeRadius);
        if (_avatar is null || !ReferenceEquals(_avatarRow, row))
        {
            _avatarRow = row;
            _avatar = new FormattedText(row.AvatarInitials, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, AvatarTypeface, 8,
                (IBrush?)this.FindResource(ActualThemeVariant, "Text.Primary") ?? Brushes.White);
        }
        context.DrawText(_avatar, new Point(nodeX - _avatar.Width / 2, middle - _avatar.Height / 2));
        if (row.Last && row.Continues)
            foreach (var segment in row.Segments.Where(item => item.Kind is GraphEdge.Outgoing or GraphEdge.Branching or GraphEdge.Through))
                context.DrawLine(new Pen(LaneBrush(segment.To), 2, new DashStyle([1d, 1d], 0)), new(X(segment.To), height - 5), new(X(segment.To), height));
    }
}
