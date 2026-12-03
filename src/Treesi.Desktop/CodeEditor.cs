using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Editing;

namespace Treesi.Desktop;

/// <summary>
/// A code viewer or editor with the reading behaviour every Treesi code pane shares: indentation guides, wrapped rows
/// starting at the left edge, and a wrap switch that keeps the row being read in place.
/// </summary>
public class CodeEditor : TextEditor
{
    protected override Type StyleKeyOverride => typeof(TextEditor);
    private ScrollBarVisibility? _unwrappedScrollBar;
    private IIndentRowSource? _rows;

    public CodeEditor() : this(new TextArea()) { }

    protected CodeEditor(TextArea textArea) : base(textArea)
    {
        // AvaloniaEdit 12 does not draw an inherited wrap indent, so continuation rows start at the left edge and use
        // the full width.
        Options.InheritWordWrapIndentation = false;
        IndentGuides = new IndentGuideRenderer(this);
        TextArea.TextView.BackgroundRenderers.Add(IndentGuides);
    }

    /// <summary>The vertical indentation guides, always on.</summary>
    internal IndentGuideRenderer IndentGuides { get; }

    /// <summary>Where each row's code starts, so a diff marker is not taken as indentation; null for plain code.</summary>
    internal IIndentRowSource? Rows
    {
        get => _rows;
        set { _rows = value; IndentGuides.Invalidate(); }
    }

    /// <summary>Turns wrapping on or off, keeping the row at the reading line where it was.</summary>
    /// <param name="keepReadingRow">False when another editor decides where this one scrolls, such as the passive side of a split.</param>
    internal void ApplyWordWrap(bool wrap, bool keepReadingRow = true)
    {
        _unwrappedScrollBar ??= WordWrap ? ScrollBarVisibility.Auto : HorizontalScrollBarVisibility;
        if (WordWrap == wrap) return;
        // A side that follows another must not finish an earlier correction of its own against the one leading now.
        if (!keepReadingRow) DiffScrollLink.StopKeeping(this);
        var view = TextArea.TextView;
        var scroller = this.FindDescendantOfType<ScrollViewer>();
        int? row = null;
        // At the top of the text, or with the reading line past its end, there is no place to keep: the top stays.
        var readingY = scroller is null ? 0 : scroller.Offset.Y + scroller.Viewport.Height * DiffScrollLink.ReadingLine;
        if (keepReadingRow && IsEffectivelyVisible && scroller is { Offset.Y: > .5 } && Document is { LineCount: > 0 } && readingY < view.DocumentHeight)
            row = view.GetDocumentLineByVisualTop(readingY)?.LineNumber;
        WordWrap = wrap;
        HorizontalScrollBarVisibility = wrap ? ScrollBarVisibility.Disabled : _unwrappedScrollBar.Value;
        if (row is { } reading && scroller is not null) DiffScrollLink.KeepReading(this, scroller, reading);
    }
}
