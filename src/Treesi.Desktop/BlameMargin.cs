using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using Treesi.Domain;

namespace Treesi.Desktop;

internal sealed class BlameMargin : AbstractMargin
{
    internal const double DefaultWidth = 222;
    internal const double MinimumWidth = 178;
    internal const double NumberWidth = 49;
    private static readonly Typeface Mono = new("Cascadia Mono,Consolas,Menlo,monospace");
    private static readonly Typeface Label = new("Segoe UI,Inter,sans-serif");
    private readonly Dictionary<int, BlameLine> _lines = [];
    private int _lineCount;
    private int _selectedRow;
    private Point? _hoverPoint;
    private string? _hoverCommit;
    private Popup? _tooltip;
    private TextBlock? _tooltipText;
    private readonly DispatcherTimer _hoverTimer = new() { Interval = TimeSpan.FromMilliseconds(420) };

    internal BlameMargin()
    {
        _hoverTimer.Tick += (_, _) =>
        {
            _hoverTimer.Stop();
            if (_tooltip is not null && _hoverCommit is not null && IsEffectivelyVisible) _tooltip.IsOpen = true;
        };
        DetachedFromVisualTree += (_, _) => DismissTooltip();
    }

    internal event Action<int, bool>? RowPressed;
    internal BlameLine? Selected => _lines.GetValueOrDefault(_selectedRow);
    internal double AttributionWidth { get; private set; } = DefaultWidth;

    internal void ConfigureTooltip(Popup tooltip, TextBlock text)
    {
        _tooltip = tooltip;
        _tooltipText = text;
        tooltip.PlacementTarget = this;
    }

    internal void SetAttributionWidth(double width)
    {
        if (AttributionWidth == width) return;
        AttributionWidth = width;
        InvalidateMeasure();
        InvalidateVisual();
        RefreshTooltip();
    }

    internal void ResetLines(int count)
    {
        _lineCount = count;
        _lines.Clear();
        DismissTooltip();
        SelectRow(count > 0 ? 1 : 0);
        InvalidateVisual();
    }

    internal void AddLines(IReadOnlyList<BlameLine> lines)
    {
        foreach (var line in lines)
            if (line.Number > 0 && line.Number <= _lineCount) _lines[line.Number] = line;
        RefreshTooltip();
        InvalidateVisual();
    }

    internal void RemoveLines(int first, int count)
    {
        for (var number = first; number < first + count; number++) _lines.Remove(number);
        RefreshTooltip();
        InvalidateVisual();
    }

    internal void SelectRow(int row)
    {
        if (_selectedRow == row) return;
        _selectedRow = row;
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize) => new(AttributionWidth + NumberWidth, 0);

    protected override void OnTextViewChanged(TextView oldTextView, TextView newTextView)
    {
        if (oldTextView is not null) oldTextView.VisualLinesChanged -= Refresh;
        base.OnTextViewChanged(oldTextView, newTextView);
        if (newTextView is not null) newTextView.VisualLinesChanged += Refresh;
    }

    private void Refresh(object? sender, EventArgs args)
    {
        InvalidateVisual();
        RefreshTooltip();
    }

    public override void Render(DrawingContext context)
    {
        var view = TextView;
        if (view is null || !view.VisualLinesValid) return;
        context.FillRectangle(Brush("Diff.Gutter"), new Rect(Bounds.Size));
        context.FillRectangle(Brush("Border.Default"), new Rect(AttributionWidth, 0, 1, Bounds.Height));
        var separator = Brush("Border.Default");
        var muted = Brush("Text.Secondary");
        var accent = Brush("Accent.Primary");
        foreach (var visual in view.VisualLines)
        {
            var row = visual.FirstDocumentLine.LineNumber;
            if (row > _lineCount) continue;
            var y = visual.VisualTop - view.VerticalOffset;
            var height = visual.Height;
            // Labels sit beside the line's first visual row; the fill and the accent bar cover all of its rows.
            var band = LabelBand(visual);
            if (_selectedRow == row)
                context.FillRectangle(Brush("Accent.Soft"), new Rect(0, y, Bounds.Width, height));
            if (_lines.TryGetValue(row, out var line) && _lines.GetValueOrDefault(row - 1)?.CommitId != line.CommitId)
            {
                context.FillRectangle(separator, new Rect(0, y, AttributionWidth, 1));
                context.FillRectangle(accent, new Rect(0, y + 1, 2, Math.Max(0, height - 1)));
                Draw(context, line.ShortCommit, 8, y, band, Mono, accent);
                const double authorStart = 69;
                var dateStart = AttributionWidth - 69;
                var author = Format(HistoryCommitItem.Preview(line.Author, 120), Label, muted);
                author.MaxTextWidth = dateStart - authorStart - 5;
                author.MaxLineCount = 1;
                author.Trimming = TextTrimming.CharacterEllipsis;
                context.DrawText(author, new Point(authorStart, y + (band - author.Height) / 2));
                Draw(context, line.Date, dateStart, y, band, Mono, muted);
            }
            var number = row.ToString(CultureInfo.InvariantCulture);
            var text = Format(number, Mono, muted);
            context.DrawText(text, new Point(Bounds.Width - text.Width - 8, y + (band - text.Height) / 2));
        }
    }

    /// <summary>
    /// The height of a line's first visual row, where its attribution and number are centred. It is measured from the
    /// row's layout position rather than its text line, whose glyph height is shorter than the row the editor gives it.
    /// </summary>
    internal static double LabelBand(VisualLine visual)
    {
        if (visual.TextLines.Count == 0) return visual.Height;
        var first = visual.TextLines[0];
        return visual.GetTextLineVisualYPosition(first, VisualYPosition.LineBottom) - visual.GetTextLineVisualYPosition(first, VisualYPosition.LineTop);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs args)
    {
        base.OnPointerPressed(args);
        if (!args.GetCurrentPoint(this).Properties.IsLeftButtonPressed || GetRowAt(args.GetPosition(this).Y) is not { } row) return;
        RowPressed?.Invoke(row, args.ClickCount == 2);
        args.Handled = true;
    }

    protected override void OnPointerEntered(PointerEventArgs args)
    {
        base.OnPointerEntered(args);
        TrackPointer(args);
    }

    protected override void OnPointerMoved(PointerEventArgs args)
    {
        base.OnPointerMoved(args);
        TrackPointer(args);
    }

    protected override void OnPointerExited(PointerEventArgs args)
    {
        base.OnPointerExited(args);
        DismissTooltip();
    }

    private void TrackPointer(PointerEventArgs args)
    {
        _hoverPoint = args.GetPosition(this);
        RefreshTooltip();
    }

    private int? GetRowAt(double y)
    {
        if (TextView is not { VisualLinesValid: true } view || y < 0 || y >= Bounds.Height) return null;
        var documentY = y + view.VerticalOffset;
        foreach (var visual in view.VisualLines)
        {
            if (documentY < visual.VisualTop || documentY >= visual.VisualTop + visual.Height) continue;
            var row = visual.FirstDocumentLine.LineNumber;
            return row <= _lineCount ? row : null;
        }
        return null;
    }

    private void RefreshTooltip()
    {
        if (_tooltip is not { } tooltip || _tooltipText is not { } text) return;
        if (_hoverPoint is not { X: >= 0 } point || point.X >= AttributionWidth || GetRowAt(point.Y) is not { } row ||
            !_lines.TryGetValue(row, out var line))
        {
            ClearTooltip();
            return;
        }
        tooltip.PlacementRect = new Rect(point, new Size(1, 1));
        if (_hoverCommit == line.CommitId) return;
        _hoverCommit = line.CommitId;
        text.Text = $"{line.Author} · {line.Date}\n{line.CommitId}\n{line.Summary}";
        if (!tooltip.IsOpen)
        {
            _hoverTimer.Stop();
            _hoverTimer.Start();
        }
    }

    internal void DismissTooltip()
    {
        _hoverPoint = null;
        ClearTooltip();
    }

    private void ClearTooltip()
    {
        _hoverTimer.Stop();
        if (_hoverCommit is null) return;
        _hoverCommit = null;
        if (_tooltip is not null) _tooltip.IsOpen = false;
        if (_tooltipText is not null) _tooltipText.Text = null;
    }

    private IBrush Brush(string name) => this.FindResource(ActualThemeVariant, name) as IBrush ?? Brushes.Gray;

    private static FormattedText Format(string text, Typeface typeface, IBrush brush) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 10.5, brush);

    private static void Draw(DrawingContext context, string value, double x, double y, double height, Typeface typeface, IBrush brush)
    {
        var text = Format(value, typeface, brush);
        context.DrawText(text, new Point(x, y + (height - text.Height) / 2));
    }
}
