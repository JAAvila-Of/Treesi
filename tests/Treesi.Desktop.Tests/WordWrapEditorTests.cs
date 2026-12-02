using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Domain;

namespace Treesi.Desktop.Tests;

/// <summary>
/// Wrap mechanics of one read-only code viewer: one row per line when off; when on, continuation rows start at the left
/// edge and use the full width, and the row at the reading line stays there when wrap is toggled.
/// </summary>
[TestFixture]
public sealed class WordWrapEditorTests
{
    private static readonly string Long = new('x', 300);

    [AvaloniaTest]
    public void WrapOffKeepsOneVisualRowPerLine()
    {
        var (window, editor) = Host($"short\n{Long}\nend");
        try
        {
            var view = editor.TextArea.TextView;
            var visibility = editor.HorizontalScrollBarVisibility;
            view.VisualLines.All(line => line.TextLines.Count == 1).Test().BeTrue();
            editor.ApplyWordWrap(true); Settle(window);
            (Visual(view, 2).TextLines.Count > 1).Test().BeTrue();
            editor.HorizontalScrollBarVisibility.ToString().Test().Be(nameof(ScrollBarVisibility.Disabled));
            editor.ApplyWordWrap(false); Settle(window);
            Visual(view, 2).TextLines.Count.Test().Be(1);
            view.VisualLines.All(line => line.TextLines.Count == 1).Test().BeTrue();
            editor.HorizontalScrollBarVisibility.ToString().Test().Be(visibility.ToString());
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public void WrappedContinuationUsesTheFullWidth()
    {
        // Indented code made of one-column words, so the formatter can fill a row to within two columns.
        var (window, editor) = Host("head\n        " + string.Join(" ", Enumerable.Repeat("x", 200)) + "\nend");
        try
        {
            editor.ApplyWordWrap(true); Settle(window);
            var view = editor.TextArea.TextView; var visual = Visual(view, 2);
            (visual.TextLines.Count >= 2).Test().BeTrue();
            // Continuations start at the left edge, so they must also reach the right edge: an indent that narrows rows
            // without moving them would leave a gap at the end of every continuation.
            Near(visual.GetVisualPosition(visual.GetTextLineVisualStartColumn(visual.TextLines[1]), VisualYPosition.LineTop).X, 0, 1).Test().BeTrue();
            visual.TextLines[1].WidthIncludingTrailingWhitespace.Test().BeGreaterThanOrEqualTo(view.Bounds.Width - 2 * view.WideSpaceWidth - 1);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public void DiffDecorationTellsWhereCodeStarts()
    {
        var (window, editor) = Host("");
        try
        {
            var decoration = new DiffDecoration(editor);
            editor.Rows.Test().BeSameAs(decoration);
            var rows = new Dictionary<int, DiffLine>
            {
                [2] = new(DiffLineKind.Context, 1, 1, "same"),
                [3] = new(DiffLineKind.Added, null, 2, "added"),
                [4] = new(DiffLineKind.Metadata, null, null, "No newline at end of file")
            };
            decoration.SetDocument(new DiffDocument("@@ hunk\n same\n+added\n(no newline at end of file)\n", rows, [1], Separators: [1]));
            // Row by row: the separator, context, added, metadata, and the empty row after the last newline.
            Enumerable.Range(1, 5).Select(decoration.ContentStart).ToArray().Test().BeSequenceEqualTo(
                [IndentGuideLayout.BreakRow, 1, 1, IndentGuideLayout.BlankRow, IndentGuideLayout.BreakRow]);
            decoration.Dispose();
            editor.Rows.Test().BeNull();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public void ContinuationRowsShowNoLineNumber()
    {
        var (window, editor) = Host("");
        try
        {
            var decoration = new DiffDecoration(editor);
            decoration.SetDocument(Unified(new DiffLine(DiffLineKind.Context, 1, 1, "head"), new DiffLine(DiffLineKind.Added, null, 2, Long)));
            editor.ApplyWordWrap(true); Settle(window);
            var margin = editor.TextArea.LeftMargins.OfType<AbstractMargin>().Single();
            ContinuationBandIsUniform(window, editor, margin, 2).Test().BeTrue();
            FirstRowBandIsUniform(window, editor, margin, 2).Test().BeFalse();
        }
        finally { window.Close(); }

        // Files and the search preview use AvaloniaEdit's own line numbers.
        (window, editor) = Host($"head\n{Long}\nend", lineNumbers: true);
        try
        {
            editor.ApplyWordWrap(true); Settle(window);
            var margin = editor.TextArea.LeftMargins.OfType<LineNumberMargin>().Single();
            ContinuationBandIsUniform(window, editor, margin, 2).Test().BeTrue();
            FirstRowBandIsUniform(window, editor, margin, 2).Test().BeFalse();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public void TogglingWrapKeepsTheReadingRow()
    {
        var (window, editor) = Host(Rows(400));
        try
        {
            var scroller = editor.FindDescendantOfType<ScrollViewer>()!;
            DiffScrollLink.KeepReading(editor, scroller, 300);
            for (var frame = 0; frame < 4; frame++) Settle(window);
            ReadingRow(editor, scroller).Test().Be(300);
            editor.ApplyWordWrap(true);
            for (var frame = 0; frame < 4; frame++) Settle(window);
            ReadingRow(editor, scroller).Test().Be(300);
            editor.ApplyWordWrap(false);
            for (var frame = 0; frame < 4; frame++) Settle(window);
            ReadingRow(editor, scroller).Test().Be(300);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public void KeepReadingPutsAWrappedColumnAtTheReadingLine()
    {
        var (window, editor) = Host(Rows(400));
        try
        {
            editor.ApplyWordWrap(true);
            for (var frame = 0; frame < 2; frame++) Settle(window);
            var view = editor.TextArea.TextView;
            var scroller = editor.FindDescendantOfType<ScrollViewer>()!;
            var visual = view.GetOrConstructVisualLine(editor.Document.GetLineByNumber(300));
            (visual.TextLines.Count >= 3).Test().BeTrue();
            var column = visual.GetRelativeOffset(visual.GetTextLineVisualStartColumn(visual.TextLines[2]) + 2) + 1;
            DiffScrollLink.KeepReading(editor, scroller, 300, column);
            for (var frame = 0; frame < 4; frame++) Settle(window);
            var y = view.GetVisualPosition(new TextViewPosition(300, column), VisualYPosition.LineTop).Y - scroller.Offset.Y;
            Near(y, scroller.Viewport.Height * DiffScrollLink.ReadingLine, view.DefaultLineHeight).Test().BeTrue();
        }
        finally { window.Close(); }
    }

    private static bool Near(double actual, double expected, double tolerance) => Math.Abs(actual - expected) <= tolerance;

    /// <summary>Four hundred rows; every fifth one is long enough to wrap several times.</summary>
    private static string Rows(int count) =>
        string.Join("\n", Enumerable.Range(1, count).Select(row => row % 5 == 0 ? $"row {row} {Long}" : $"row {row}"));

    private static DiffDocument Unified(params DiffLine[] lines)
    {
        var rows = new Dictionary<int, DiffLine>();
        for (var index = 0; index < lines.Length; index++) rows[index + 1] = lines[index];
        var text = string.Join("\n", lines.Select(line => (line.Kind switch { DiffLineKind.Added => "+", DiffLineKind.Removed => "-", _ => " " }) + line.Text));
        return new DiffDocument(text, rows, [1]);
    }

    private static int ReadingRow(TextEditor editor, ScrollViewer scroller) =>
        editor.TextArea.TextView.GetDocumentLineByVisualTop(scroller.Offset.Y + scroller.Viewport.Height * DiffScrollLink.ReadingLine)!.LineNumber;

    private static VisualLine Visual(TextView view, int row) => view.VisualLines.First(line => line.FirstDocumentLine.LineNumber == row);

    private static bool ContinuationBandIsUniform(Window window, TextEditor editor, Control margin, int row)
    {
        var view = editor.TextArea.TextView; var visual = Visual(view, row);
        var top = visual.GetTextLineVisualYPosition(visual.TextLines[1], VisualYPosition.LineTop);
        return Uniform(window, view, margin, top, visual.VisualTop + visual.Height);
    }

    private static bool FirstRowBandIsUniform(Window window, TextEditor editor, Control margin, int row)
    {
        var view = editor.TextArea.TextView; var visual = Visual(view, row);
        return Uniform(window, view, margin, visual.VisualTop, visual.GetTextLineVisualYPosition(visual.TextLines[1], VisualYPosition.LineTop));
    }

    /// <summary>True when every pixel of the margin between two document y positions has one colour.</summary>
    private static bool Uniform(Window window, TextView view, Control margin, double documentTop, double documentBottom)
    {
        var top = view.TranslatePoint(new Point(0, documentTop - view.VerticalOffset), window)!.Value.Y;
        var bottom = view.TranslatePoint(new Point(0, documentBottom - view.VerticalOffset), window)!.Value.Y;
        var left = margin.TranslatePoint(default, window)!.Value.X;
        using var frame = window.CaptureRenderedFrame(); using var pixels = frame!.Lock();
        double scaleX = frame.PixelSize.Width / window.ClientSize.Width, scaleY = frame.PixelSize.Height / window.ClientSize.Height;
        int x0 = (int)Math.Ceiling(left * scaleX) + 1, x1 = (int)Math.Floor((left + margin.Bounds.Width) * scaleX) - 2;
        int y0 = (int)Math.Ceiling(top * scaleY) + 1, y1 = (int)Math.Floor(bottom * scaleY) - 2;
        (x1 > x0 && y1 > y0).Test().BeTrue();
        var first = Pixel(pixels, x0, y0);
        for (var y = y0; y <= y1; y++)
            for (var x = x0; x <= x1; x++)
                if (Pixel(pixels, x, y) != first) return false;
        return true;
    }

    private static uint Pixel(ILockedFramebuffer pixels, int x, int y) =>
        (uint)System.Runtime.InteropServices.Marshal.ReadInt32(pixels.Address + y * pixels.RowBytes + x * 4);

    private static (Window Window, ReadOnlyDiffEditor Editor) Host(string text, bool lineNumbers = false)
    {
        var editor = new ReadOnlyDiffEditor
        {
            FontSize = 13,
            FontFamily = new FontFamily("Cascadia Mono,Consolas,Menlo,monospace"),
            ShowLineNumbers = lineNumbers,
            Text = text
        };
        var window = new Window { Width = 600, Height = 400, Content = editor };
        window.Show(); Settle(window);
        return (window, editor);
    }

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        using (window.CaptureRenderedFrame()) { }
        Dispatcher.UIThread.RunJobs();
    }
}
