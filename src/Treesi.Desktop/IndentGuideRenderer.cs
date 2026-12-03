using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;

namespace Treesi.Desktop;

/// <summary>One indent guide on one row, in text view coordinates.</summary>
internal readonly record struct IndentGuideSegment(int Row, int Level, double X, double Top, double Bottom, bool Active);

/// <summary>
/// Draws a thin vertical line where each indentation level's text begins, stronger for the block around the caret or
/// selection. Only the rows in view are examined. Guides stay on the first visual row of a wrapped line, because
/// continuation rows start at the left edge and a guide there would cross their text.
/// </summary>
internal sealed class IndentGuideRenderer : IBackgroundRenderer
{
    private const string NormalKey = "Code.IndentGuide", ActiveKey = "Code.IndentGuideActive";
    private readonly CodeEditor _editor;
    private IndentGuideLayout? _layout;
    private TextDocument? _layoutDocument;
    private IIndentRowSource? _layoutRows;
    private int _layoutTabSize;
    private ActiveGuide? _active;
    private bool _activeStale = true;
    private IndentUnit? _keptUnit;

    /// <summary>Edits up to this many characters keep the inferred indentation unit; larger ones, such as new text, infer it again.</summary>
    internal const int SmallEdit = 4_096;

    public IndentGuideRenderer(CodeEditor editor)
    {
        _editor = editor;
        editor.Document.Changed += OnTextChanged;
        editor.TextArea.DocumentChanged += (_, args) =>
        {
            if (args.OldDocument is { } old) old.Changed -= OnTextChanged;
            if (args.NewDocument is { } document) document.Changed += OnTextChanged;
            Invalidate();
        };
        editor.OptionChanged += (_, args) =>
        {
            if (args.PropertyName is null or nameof(TextEditorOptions.IndentationSize)) Invalidate();
        };
        editor.TextArea.Caret.PositionChanged += (_, _) => CaretMoved();
        editor.TextArea.SelectionChanged += (_, _) => CaretMoved();
        // Brushes are resolved on every draw, so a theme change only needs a repaint.
        editor.ActualThemeVariantChanged += (_, _) => Repaint();
    }

    /// <summary>Above row backgrounds and the landing flash, below the selection and the text.</summary>
    public KnownLayer Layer => KnownLayer.Selection;

    /// <summary>The levels of the document shown, rebuilt after any change to its text, row source or tab size.</summary>
    public IndentGuideLayout Layout
    {
        get
        {
            var document = _editor.Document ?? new TextDocument();
            var tabSize = _editor.Options.IndentationSize;
            if (_layout is null || !ReferenceEquals(document, _layoutDocument) || !ReferenceEquals(_editor.Rows, _layoutRows) || tabSize != _layoutTabSize)
            {
                var sameSource = ReferenceEquals(document, _layoutDocument) && ReferenceEquals(_editor.Rows, _layoutRows) && tabSize == _layoutTabSize;
                _layout = new IndentGuideLayout(document, _editor.Rows, tabSize, sameSource ? _keptUnit : null);
                _keptUnit = null;
                _layoutDocument = document; _layoutRows = _editor.Rows; _layoutTabSize = tabSize;
                _activeStale = true;
            }
            return _layout;
        }
    }

    // Typing keeps the indentation unit, so a key in a long file never samples its rows again. New text infers it again,
    // however short: a large change, or one that replaced the whole text, such as setting the editor's text.
    private void OnTextChanged(object? sender, DocumentChangeEventArgs args)
    {
        var wholeText = args.Offset == 0 && sender is TextDocument document && document.TextLength == args.InsertionLength;
        var kept = !wholeText && args.InsertionLength + args.RemovalLength <= SmallEdit ? _layout?.KnownUnit ?? _keptUnit : null;
        Invalidate();
        _keptUnit = kept;
    }

    /// <summary>Drops the current layout, for example because the rows' content starts changed, and repaints.</summary>
    public void Invalidate()
    {
        _keptUnit = null;
        _layout = null;
        _activeStale = true;
        Repaint();
    }

    private void CaretMoved()
    {
        // Measured on the next draw, once the caret and selection have settled; scrolling never marks it.
        _activeStale = true;
        Repaint();
    }

    private void Repaint() => _editor.TextArea.TextView.InvalidateLayer(KnownLayer.Selection);

    private ActiveGuide? Active(IndentGuideLayout layout, TextDocument document)
    {
        if (!_activeStale) return _active;
        _activeStale = false;
        var area = _editor.TextArea;
        int first, last;
        if (area.Selection is { IsEmpty: false } selection)
        {
            var span = selection.SurroundingSegment;
            var start = Math.Clamp(span.Offset, 0, document.TextLength);
            var end = Math.Clamp(span.EndOffset, 0, document.TextLength);
            // Whole lines selected end at column 1 of the next line, which is not part of the selection's block.
            if (end > start && document.GetLineByOffset(end).Offset == end) end--;
            first = document.GetLineByOffset(start).LineNumber;
            last = document.GetLineByOffset(end).LineNumber;
        }
        else first = last = area.Caret.Line;
        _active = layout.Active(first, last);
        return _active;
    }

    /// <summary>
    /// The guides of the rows in view: one per visual line and level. A guide within a pixel of the left edge is skipped,
    /// whether it starts there or is scrolled there, since it would merge with the gutter's separator into a doubled border;
    /// in plain code that is always level 0, while in a diff level 0 sits after the marker column and stays.
    /// </summary>
    public IReadOnlyList<IndentGuideSegment> Segments(TextView view)
    {
        if (!view.VisualLinesValid || view.Document is not { LineCount: > 0 } document) return [];
        var layout = Layout;
        var active = Active(layout, document);
        var rows = _editor.Rows;
        var tabSize = Math.Max(1, _editor.Options.IndentationSize);
        var right = view.Bounds.Width > 0 ? view.Bounds.Width : double.MaxValue;
        var placed = new List<(IndentGuideSegment Segment, bool Measured)>();
        IndentUnit? unit = null;
        foreach (var visual in view.VisualLines)
        {
            var line = visual.FirstDocumentLine;
            var row = line.LineNumber;
            var depth = layout.Depth(row);
            if (depth <= 0) continue;
            var start = rows?.ContentStart(row) ?? 0;
            // Separators break the guides. A metadata row such as "\ No newline at end of file" keeps its block's depth
            // for the rows around it, but a guide would cross its text.
            if (start < 0) continue;
            unit ??= layout.Unit;
            var top = visual.VisualTop - view.VerticalOffset;
            var bottom = (visual.TextLines.Count > 1
                ? visual.GetTextLineVisualYPosition(visual.TextLines[1], VisualYPosition.LineTop)
                : visual.VisualTop + visual.Height) - view.VerticalOffset;

            // One walk over the leading whitespace places every level where AvaloniaEdit draws that column. Its tabs
            // advance a full width even after a diff marker, so the column grid alone would miss them.
            var column = unit.Value.GuideColumn(start, 0);
            var expanded = start;
            var index = start;
            for (var level = 0; level < depth; level++)
            {
                while (expanded < column && index < line.Length)
                {
                    var c = document.GetCharAt(line.Offset + index);
                    if (c == ' ') expanded++;
                    else if (c == '\t') expanded = (expanded / tabSize + 1) * tabSize;
                    else break;
                    index++;
                }
                var measured = expanded == column && index <= line.Length;
                var x = measured ? visual.GetTextLineVisualXPosition(visual.TextLines[0], visual.GetVisualColumn(index)) : column * view.WideSpaceWidth;
                if (x - view.HorizontalOffset > right) break;
                placed.Add((new IndentGuideSegment(row, level, x, top, bottom,
                    active is { } block && block.Level == level && row >= block.FirstRow && row <= block.LastRow), measured));
                column = unit.Value.GuideColumn(column, 1);
            }
        }

        // A row with nothing to measure at a level, such as a blank row, continues the guide of the row next to it.
        Inherit(placed, forward: true);
        Inherit(placed, forward: false);
        var segments = new List<IndentGuideSegment>(placed.Count);
        foreach (var (segment, _) in placed)
            if (segment.X >= 1 && segment.X - view.HorizontalOffset is var x and >= 1)
                segments.Add(segment with { X = x });
        return segments;
    }

    private static void Inherit(List<(IndentGuideSegment Segment, bool Measured)> placed, bool forward)
    {
        var last = new Dictionary<int, IndentGuideSegment>();
        for (var i = 0; i < placed.Count; i++)
        {
            var at = forward ? i : placed.Count - 1 - i;
            var (segment, measured) = placed[at];
            if (!measured && last.TryGetValue(segment.Level, out var neighbour) && Math.Abs(neighbour.Row - segment.Row) == 1)
            {
                segment = segment with { X = neighbour.X };
                placed[at] = (segment, measured = true);
            }
            if (measured) last[segment.Level] = segment;
        }
    }

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        var segments = Segments(textView);
        if (segments.Count == 0) return;
        if (Brush(NormalKey) is not { } normal || Brush(ActiveKey) is not { } strong) return;
        foreach (var segment in segments)
            drawingContext.FillRectangle(segment.Active ? strong : normal,
                new Rect(Math.Round(segment.X), segment.Top, 1, Math.Max(0, segment.Bottom - segment.Top)));
    }

    private IBrush? Brush(string key) => _editor.FindResource(_editor.ActualThemeVariant, key) as IBrush;
}
