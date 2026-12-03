using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using AvaloniaEdit;

namespace Treesi.Desktop;

/// <summary>A run of consecutive changed rows of one block kind, as the overview ruler draws it.</summary>
public sealed record DiffOverviewMark(int FirstRow, int RowCount, DiffTone Tone);

/// <summary>
/// A narrow strip beside a diff or merge editor. It marks where blocks were modified, added or deleted, or where a
/// merge has conflicts and changes, across the whole document with quiet ticks, shades the visible part, and moves the
/// caret to the start of the row a person chooses.
/// </summary>
public sealed class DiffOverviewRuler : Control
{
    public static readonly StyledProperty<IBrush?> BackgroundProperty = AvaloniaProperty.Register<DiffOverviewRuler, IBrush?>(nameof(Background));
    private const double MinimumMarkHeight = 2, MarkWidth = 4, SnapDistance = 6;
    private TextEditor? _editor;
    private IReadOnlyList<DiffOverviewMark> _marks = [];
    private bool _pressed, _dragging;
    private double _pressY;
    private const double DragThreshold = 3;

    static DiffOverviewRuler() => AffectsRender<DiffOverviewRuler>(BackgroundProperty);

    public DiffOverviewRuler()
    {
        Cursor = new Cursor(StandardCursorType.Hand);
        Avalonia.Automation.AutomationProperties.SetAccessibilityView(this, Avalonia.Automation.AccessibilityView.Raw);
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
    }

    public IBrush? Background { get => GetValue(BackgroundProperty); set => SetValue(BackgroundProperty, value); }

    /// <summary>The marked runs, in document order.</summary>
    public IReadOnlyList<DiffOverviewMark> Marks => _marks;

    /// <summary>Called with the first row and row count of the place the ruler moved to, so it can be highlighted.</summary>
    internal Action<int, int>? Arrived { get; set; }

    /// <summary>Follows an editor's scrolling and visibility so the ruler only appears beside a shown editor.</summary>
    internal void Attach(TextEditor editor)
    {
        _editor = editor;
        IsVisible = editor.IsVisible;
        editor.PropertyChanged += (_, change) =>
        {
            if (change.Property == IsVisibleProperty) IsVisible = editor.IsVisible;
        };
        editor.TextArea.TextView.ScrollOffsetChanged += (_, _) => InvalidateVisual();
        editor.TextArea.TextView.VisualLinesChanged += (_, _) => InvalidateVisual();
    }

    /// <summary>Groups the changed rows of a diff document into runs of one tone.</summary>
    internal void Show(IReadOnlyDictionary<int, DiffTone> tones)
    {
        var marks = new List<DiffOverviewMark>();
        foreach (var row in tones.Keys.Order())
        {
            var kind = tones[row];
            if (marks.Count > 0 && marks[^1] is var last && last.Tone == kind && last.FirstRow + last.RowCount == row)
                marks[^1] = last with { RowCount = last.RowCount + 1 };
            else marks.Add(new(row, 1, kind));
        }
        _marks = marks;
        InvalidateVisual();
    }

    /// <summary>Shows marks that are already grouped, such as one per merge region.</summary>
    internal void Show(IReadOnlyList<DiffOverviewMark> marks)
    {
        _marks = marks;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        if (Background is { } background) context.FillRectangle(background, bounds);
        context.FillRectangle(Brush("Border.Default"), new Rect(0, 0, 1, bounds.Height));
        if (_editor?.TextArea.TextView is not { } view || _editor.Document is not { LineCount: > 0 }) return;
        var scale = Scale(view);
        // The visible part, when the document is taller than the editor.
        if (view.DocumentHeight > view.Bounds.Height + 1)
            context.FillRectangle(Brush("Diff.RulerViewport"), new Rect(1, view.VerticalOffset * scale, bounds.Width - 1, Math.Max(view.Bounds.Height * scale, 6)));
        foreach (var mark in _marks)
            if (Span(mark, view, scale) is { } span)
                context.FillRectangle(Brush(DiffColors.Marker(mark.Tone)), new Rect((bounds.Width - MarkWidth) / 2 + .5, span.Top, MarkWidth, span.Height));
    }

    /// <summary>
    /// Ruler pixels per document pixel. A file shorter than the editor keeps its real proportions, so each tick sits
    /// beside its lines instead of stretching over the whole ruler.
    /// </summary>
    private double Scale(AvaloniaEdit.Rendering.TextView view) => Bounds.Height / Math.Max(Math.Max(view.DocumentHeight, view.Bounds.Height), 1);

    /// <summary>Where a mark sits on the ruler, at least <see cref="MinimumMarkHeight"/> tall and inside the ruler.</summary>
    private (double Top, double Height)? Span(DiffOverviewMark mark, AvaloniaEdit.Rendering.TextView view, double scale)
    {
        var count = _editor!.Document.LineCount;
        if (mark.FirstRow > count) return null;
        var top = view.GetVisualTopByDocumentLine(mark.FirstRow) * scale;
        var last = Math.Min(count, mark.FirstRow + mark.RowCount - 1);
        var height = Math.Max(VisualRows.Bottom(view, last) * scale - top, MinimumMarkHeight);
        return (Math.Min(top, Bounds.Height - height), height);
    }

    /// <summary>Where a mark is drawn on the ruler now, or null when it is outside the document or no editor is attached.</summary>
    internal (double Top, double Height)? MarkSpan(DiffOverviewMark mark) =>
        _editor?.TextArea.TextView is { } view && _editor.Document is { LineCount: > 0 } ? Span(mark, view, Scale(view)) : null;

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || _editor?.TextArea.TextView is not { } view) return;
        _pressed = true; _dragging = false; e.Pointer.Capture(this); e.Handled = true;
        var y = _pressY = e.GetPosition(this).Y;
        var scale = Scale(view);
        // A press on or near a mark goes to the first line of that change; elsewhere, to the line under the pointer.
        var mark = _marks.Select(item => (item, span: Span(item, view, scale)))
            .Where(candidate => candidate.span is { } span && y >= span.Top - SnapDistance && y <= span.Top + span.Height + SnapDistance)
            .OrderBy(candidate => Math.Abs(candidate.span!.Value.Top + candidate.span.Value.Height / 2 - y))
            .Select(candidate => candidate.item).FirstOrDefault();
        var row = mark?.FirstRow ?? view.GetDocumentLineByVisualTop(Math.Clamp(y / scale, 0, Math.Max(0, view.DocumentHeight - 1)))?.LineNumber ?? 1;
        MoveTo(row, mark?.RowCount ?? 1);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_pressed || _editor?.TextArea.TextView is not { } view || Bounds.Height <= 0) return;
        var y = e.GetPosition(this).Y;
        // A press becomes a drag only once the pointer really moves, so a plain click keeps its eased jump.
        if (!_dragging && Math.Abs(y - _pressY) < DragThreshold) return;
        _dragging = true;
        var target = Math.Clamp(y / Bounds.Height, 0, 1) * Math.Max(view.DocumentHeight, view.Bounds.Height) - view.Bounds.Height / 2;
        if (_editor.FindDescendantOfType<ScrollViewer>() is not { } scroller) return;
        DiffMotion.Stop(scroller);
        scroller.Offset = scroller.Offset.WithY(Math.Clamp(target, 0, Math.Max(0, scroller.Extent.Height - scroller.Viewport.Height)));
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_pressed) return;
        _pressed = _dragging = false; e.Pointer.Capture(null); e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) { base.OnPointerCaptureLost(e); _pressed = _dragging = false; }

    /// <summary>
    /// Eases a row to the reading line, then places the caret at its start and highlights it.
    /// The caret waits for the scroll because moving it first would make the editor jump at once, and a jump that a
    /// newer one replaced does nothing when it ends.
    /// </summary>
    private async void MoveTo(int row, int rowCount)
    {
        if (_editor is not { } editor || editor.Document is not { LineCount: > 0 } document) return;
        row = Math.Clamp(row, 1, document.LineCount);
        var landed = true;
        var scroller = editor.FindDescendantOfType<ScrollViewer>();
        if (scroller is not null)
            landed = await DiffMotion.ScrollAsync(scroller, DiffScrollLink.ReadingOffset(editor, scroller, row));
        if (!landed || !ReferenceEquals(editor.Document, document) || row > document.LineCount) return;
        // Wrapped rows measured on arrival can move the destination; keep it at the reading line while they settle.
        if (scroller is not null && editor.WordWrap) DiffScrollLink.KeepReading(editor, scroller, row);
        Arrived?.Invoke(row, rowCount);
        editor.TextArea.ClearSelection();
        editor.TextArea.Caret.Position = new TextViewPosition(row, 1);
        // Focusing the text area would otherwise ask its scroller to show the area from the top for a moment.
        static void KeepPlace(object? sender, RequestBringIntoViewEventArgs args) => args.Handled = true;
        editor.TextArea.AddHandler(RequestBringIntoViewEvent, KeepPlace);
        try { editor.TextArea.Focus(); }
        finally { editor.TextArea.RemoveHandler(RequestBringIntoViewEvent, KeepPlace); }
    }

    private IBrush Brush(string name) => this.FindResource(ActualThemeVariant, name) as IBrush ?? Brushes.Gray;
}
