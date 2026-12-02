using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using Treesi.Domain;

namespace Treesi.Desktop;

public sealed class DiffDecoration : DocumentColorizingTransformer, IBackgroundRenderer, IIndentRowSource, IDisposable
{
    private readonly TextEditor _editor;
    private readonly LineNumbers _numbers;
    private readonly DiffOverviewRuler? _ruler;
    private static readonly IReadOnlyDictionary<int, DiffLine> NoLines = new Dictionary<int, DiffLine>();
    private IReadOnlyDictionary<int, DiffLine> _lines = NoLines;
    private HashSet<int> _separators = [];
    private static readonly IReadOnlyDictionary<int, DiffBlockKind> NoKinds = new Dictionary<int, DiffBlockKind>();
    private IReadOnlyDictionary<int, DiffBlockKind> _kinds = NoKinds;
    private IReadOnlyDictionary<int, DiffBlockKind> _insertions = NoKinds;
    private int _flashRow, _flashCount;
    private double _flashStrength;
    private DiffColorScheme _scheme = DiffColorScheme.Classic;

    /// <summary>How changes are coloured: red and green, or block colours while reviewing a conflict.</summary>
    public DiffColorScheme ColorScheme
    {
        get => _scheme;
        set
        {
            if (_scheme == value) return;
            _scheme = value; ShowRuler(); Refresh();
        }
    }

    /// <summary>How visible the landing highlight is now, from 1 down to 0.</summary>
    internal double FlashStrength => _flashStrength;
    private DiffPresentation? _presentation;
    private DiffViewOptions _viewOptions = new();
    private int _digits = 4;
    private readonly int _numberColumn;
    public KnownLayer Layer => KnownLayer.Background;

    /// <param name="showNumbers">False when a <see cref="DiffConnectorGutter"/> draws the numbers between both sides.</param>
    public DiffDecoration(TextEditor editor, int numberColumn = 0, DiffOverviewRuler? ruler = null, bool showNumbers = true)
    {
        _editor = editor;
        _ruler = ruler;
        ruler?.Attach(editor);
        if (ruler is not null) ruler.Arrived = (row, count) => _ = Flash(row, count);
        _numberColumn = numberColumn;
        _numbers = new LineNumbers(this);
        editor.TextArea.TextView.LineTransformers.Add(this);
        editor.TextArea.TextView.BackgroundRenderers.Add(this);
        if (showNumbers) editor.TextArea.LeftMargins.Add(_numbers);
        if (editor is ReadOnlyDiffEditor reading) reading.Rows = this;
    }

    /// <summary>
    /// Code starts after the one-column diff marker. Separators and rows outside the diff break indentation runs, and
    /// Git's metadata rows count as blank: they keep their block's depth but no guide crosses their text.
    /// </summary>
    public int ContentStart(int row) =>
        _separators.Contains(row) || !_lines.TryGetValue(row, out var line) ? IndentGuideLayout.BreakRow
        : line.Kind == DiffLineKind.Metadata ? IndentGuideLayout.BlankRow
        : 1;

    /// <summary>Briefly highlights rows a person just moved to, fading out; nothing happens with reduced motion.</summary>
    internal Task Flash(int row, int rowCount)
    {
        _flashRow = row; _flashCount = Math.Max(1, rowCount);
        return DiffMotion.FlashAsync(this, _editor, strength =>
        {
            _flashStrength = strength;
            _editor.TextArea.TextView.InvalidateLayer(KnownLayer.Background);
        });
    }

    /// <summary>Highlights the run of changed rows that starts at a row, or that row alone.</summary>
    internal Task FlashRun(int row)
    {
        var count = 1;
        if (_kinds.TryGetValue(row, out var kind))
            while (_kinds.TryGetValue(row + count, out var next) && next == kind) count++;
        return Flash(row, count);
    }

    /// <summary>The block kind of each changed row in the document shown, for the gutter and ruler.</summary>
    internal IReadOnlyDictionary<int, DiffBlockKind> RowKinds => _kinds;

    public void SetDiff(FileDiff diff, DiffPresentation? presentation = null, DiffDocument? document = null) =>
        SetDocument(document ?? DiffSourceMap.UnifiedDocument(diff), presentation ?? DiffPresentation.Create(diff));

    public void Clear()
    {
        _lines = NoLines; _kinds = _insertions = NoKinds; _separators = []; _presentation = null; _editor.Text = "";
        ShowRuler(); Refresh();
        (_editor as ReadOnlyDiffEditor)?.IndentGuides.Invalidate();
    }

    public void SetDocument(DiffDocument document, DiffPresentation? presentation = null)
    {
        _presentation = presentation;
        _lines = document.Lines;
        _separators = [.. document.Separators ?? []];
        _kinds = document.RowKinds ?? NoKinds;
        _insertions = document.Insertions ?? NoKinds;
        ShowRuler();
        _editor.Text = document.Text;
        var maximum = 0;
        foreach (var line in document.Lines.Values) maximum = Math.Max(maximum, Math.Max(line.OldLine ?? 0, line.NewLine ?? 0));
        _digits = Math.Max(4, maximum.ToString(CultureInfo.InvariantCulture).Length);
        _numbers.InvalidateMeasure();
        _editor.ScrollToHome();
        Refresh();
        // Separators and metadata rows can change while the text stays the same.
        (_editor as ReadOnlyDiffEditor)?.IndentGuides.Invalidate();
    }
    public void Refresh() { _editor.TextArea.TextView.Redraw(); _numbers.InvalidateVisual(); }

    private DiffTone? Tone(int row) => DiffColors.Row(_scheme, _kinds.TryGetValue(row, out var kind) ? kind : null,
        _lines.TryGetValue(row, out var line) ? line.Kind : null);

    /// <summary>Gives the overview ruler the tone of every changed row.</summary>
    private void ShowRuler()
    {
        if (_ruler is null) return;
        var tones = new Dictionary<int, DiffTone>();
        foreach (var row in _kinds.Keys.Concat(_lines.Keys))
            if (!tones.ContainsKey(row) && Tone(row) is { } tone) tones[row] = tone;
        _ruler.Show(tones);
    }
    internal void SetPresentation(DiffPresentation presentation) { _presentation = presentation; Refresh(); }
    public void SetViewOptions(DiffViewOptions options) { _viewOptions = options; Refresh(); }
    private IBrush Brush(string name) => _editor.FindResource(_editor.ActualThemeVariant, name) as IBrush ?? _editor.Foreground ?? Brushes.Gray;

    protected override void ColorizeLine(DocumentLine line)
    {
        var tone = Tone(line.LineNumber);
        var key = _lines.TryGetValue(line.LineNumber, out var entry) ? entry.Kind switch
        {
            DiffLineKind.Metadata => "Text.Subtle",
            _ when tone is { } value => DiffColors.Text(value),
            _ => "Text.Primary"
        } : _separators.Contains(line.LineNumber) ? "Diff.HunkText" : "Text.Subtle";
        if (line.Length > 0) ChangeLinePart(line.Offset, line.EndOffset, element => element.TextRunProperties.SetForegroundBrush(Brush(key)));
        if (entry is null || entry.Kind == DiffLineKind.Metadata || _presentation?.ForLine(entry) is not { } style) return;
        var start = line.Offset + 1;
        if (_viewOptions.CodeColors && _presentation.Language != FragmentLanguage.Plain)
        {
            if (start < line.EndOffset) ChangeLinePart(start, line.EndOffset, element => element.TextRunProperties.SetForegroundBrush(Brush("Text.Primary")));
            foreach (var token in _numberColumn == 1 ? style.BeforeTokens ?? style.Tokens : style.Tokens)
                Part(token.Start, token.Length, () => Brush("Code." + token.Kind), false);
        }
        if (_viewOptions.InlineChanges)
            foreach (var span in style.Changes)
                Part(span.Start, span.Length, () => Brush(DiffColors.Inline(tone ?? (entry.Kind == DiffLineKind.Added ? DiffTone.Added : DiffTone.Removed))), true);
        void Part(int offset, int length, Func<IBrush> brush, bool background)
        {
            if (length <= 0 || offset < 0 || start + offset + length > line.EndOffset) return;
            ChangeLinePart(start + offset, start + offset + length, element =>
            {
                if (background) element.TextRunProperties.SetBackgroundBrush(brush());
                else element.TextRunProperties.SetForegroundBrush(brush());
            });
        }
    }

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (!textView.VisualLinesValid) return;
        foreach (var visual in textView.VisualLines)
        {
            var line = visual.FirstDocumentLine;
            var key = Tone(line.LineNumber) is { } tone ? DiffColors.Background(tone)
                : _separators.Contains(line.LineNumber) ? "Diff.HunkBackground" : null;
            if (key is not null) drawingContext.FillRectangle(Brush(key), new Rect(0, visual.VisualTop - textView.VerticalOffset, textView.Bounds.Width, visual.Height));
        }
        if (_flashStrength > 0 && textView.Document is { LineCount: > 0 } flashed && _flashRow <= flashed.LineCount)
        {
            var (top, bottom) = FlashBand(textView);
            using (drawingContext.PushOpacity(_flashStrength))
                drawingContext.FillRectangle(Brush("Diff.Flash"), new Rect(0, top, textView.Bounds.Width, bottom - top));
        }
        // Where the other side has lines this side lacks, a thin rule marks the insertion point.
        var lineCount = textView.Document?.LineCount ?? 0;
        foreach (var (row, kind) in _insertions)
        {
            if (lineCount == 0) break;
            var top = VisualRows.Top(textView, Math.Min(row, lineCount + 1));
            // Whole pixels keep the rule crisp instead of a blurred hairline.
            drawingContext.FillRectangle(Brush(DiffColors.Marker(DiffColors.Insertion(_scheme, kind))), new Rect(0, Math.Round(top - textView.VerticalOffset) - 1, textView.Bounds.Width, 2));
        }
    }

    /// <summary>
    /// Where the landing highlight sits in the view, from the top of its first row to the bottom of its last, so wrapped
    /// rows are covered whole.
    /// </summary>
    internal (double Top, double Bottom) FlashBand(TextView view)
    {
        var lineCount = view.Document?.LineCount ?? 0;
        var first = Math.Clamp(_flashRow, 1, Math.Max(1, lineCount));
        var last = Math.Clamp(_flashRow + _flashCount - 1, first, Math.Max(first, lineCount));
        return (VisualRows.Top(view, first) - view.VerticalOffset, VisualRows.Bottom(view, last) - view.VerticalOffset);
    }

    public void Dispose()
    {
        _editor.TextArea.TextView.LineTransformers.Remove(this);
        _editor.TextArea.TextView.BackgroundRenderers.Remove(this);
        _editor.TextArea.LeftMargins.Remove(_numbers);
        if (_editor is ReadOnlyDiffEditor reading && ReferenceEquals(reading.Rows, this)) reading.Rows = null;
    }


    private sealed class LineNumbers(DiffDecoration owner) : AbstractMargin
    {
        protected override Size MeasureOverride(Size availableSize) => new(owner._numberColumn == 0 ? Math.Max(88, 24 + (owner._digits * 2 + 1) * 6.7) : 20 + owner._digits * 6.7, 0);
        protected override void OnTextViewChanged(TextView oldTextView, TextView newTextView)
        {
            if (oldTextView is not null) oldTextView.VisualLinesChanged -= Changed;
            base.OnTextViewChanged(oldTextView, newTextView);
            if (newTextView is not null) newTextView.VisualLinesChanged += Changed;
        }
        private void Changed(object? sender, EventArgs args) => InvalidateVisual();

        public override void Render(DrawingContext context)
        {
            context.FillRectangle(owner.Brush("Diff.Gutter"), new Rect(Bounds.Size));
            context.FillRectangle(owner.Brush("Border.Default"), new Rect(Bounds.Width - 1, 0, 1, Bounds.Height));
            if (TextView is null || !TextView.VisualLinesValid) return;
            foreach (var visual in TextView.VisualLines)
            {
                if (!owner._lines.TryGetValue(visual.FirstDocumentLine.LineNumber, out var line)) continue;
                var oldNumber = line.OldLine?.ToString(CultureInfo.InvariantCulture) ?? "";
                var newNumber = line.NewLine?.ToString(CultureInfo.InvariantCulture) ?? "";
                var label = owner._numberColumn switch { 1 => oldNumber.PadLeft(owner._digits), 2 => newNumber.PadLeft(owner._digits), _ => $"{oldNumber.PadLeft(owner._digits)} {newNumber.PadLeft(owner._digits)}" };
                var text = new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface(owner._editor.FontFamily), 11, owner.Brush("Text.Subtle"));
                context.DrawText(text, new Point(8, visual.VisualTop - TextView.VerticalOffset + 1));
            }
        }
    }
}
