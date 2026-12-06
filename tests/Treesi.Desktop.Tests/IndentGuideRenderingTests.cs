using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;
using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Domain;

namespace Treesi.Desktop.Tests;

/// <summary>
/// Indent guides in every read-only code viewer: a faint vertical line where each level's text begins, a stronger one
/// for the block around the caret, drawn only for the rows in view and never across wrapped continuation rows.
/// </summary>
[TestFixture]
public sealed class IndentGuideRenderingTests
{
    private const string Sample = "class A\n{\n    void M()\n    {\n        x();\n\n        y();\n    }\n}";
    private static readonly ThemeVariant[] Themes = [ThemeVariant.Light, ThemeVariant.Dark];
    private static readonly string Words = string.Join(" ", Enumerable.Repeat("word", 80));

    [AvaloniaTest]
    public void GuidesSitWhereEachLevelsTextBegins()
    {
        var (window, editor) = Host(Sample + "\n" + Words);
        try
        {
            var view = editor.TextArea.TextView;
            // Level 0 of plain code would sit on the gutter edge and read as a doubled border, so it is not drawn.
            var row = editor.IndentGuides.Segments(view).Where(segment => segment.Row == 5).ToArray();
            row.Select(segment => segment.Level).ToArray().Test().BeSequenceEqualTo([1]);
            Near(row[0].X, view.GetVisualPosition(new TextViewPosition(3, 5), VisualYPosition.LineTop).X, 1).Test().BeTrue();

            // A guide scrolled to within a pixel of the left edge is dropped as well.
            var scroller = editor.FindDescendantOfType<ScrollViewer>()!;
            scroller.Offset = scroller.Offset.WithX(row[0].X - .5); Settle(window);
            view.HorizontalOffset.Test().BeGreaterThan(0d);
            var scrolled = editor.IndentGuides.Segments(view);
            scrolled.Any(segment => segment.X < 1).Test().BeFalse();
            scrolled.Any(segment => segment.Level == 1).Test().BeFalse();
        }
        finally { window.Close(); }

        // In a diff, level 0 sits after the marker column, clear of the gutter, and stays.
        var (diffWindow, diffEditor) = Host("");
        try
        {
            new DiffDecoration(diffEditor).SetDiff(Diff(new DiffHunk("@@ -1,2 +1,3 @@", [
                new DiffLine(DiffLineKind.Context, 1, 1, "{"), new DiffLine(DiffLineKind.Added, null, 2, "    a"),
                new DiffLine(DiffLineKind.Context, 2, 3, "}")])));
            Settle(diffWindow);
            var view = diffEditor.TextArea.TextView;
            var row = diffEditor.IndentGuides.Segments(view).Where(segment => segment.Row == 2).ToArray();
            row.Select(segment => segment.Level).ToArray().Test().BeSequenceEqualTo([0]);
            Near(row[0].X, view.GetVisualPosition(new TextViewPosition(2, 2), VisualYPosition.LineTop).X, 1).Test().BeTrue();
        }
        finally { diffWindow.Close(); }
    }

    [AvaloniaTest]
    public void UnifiedDiffGuidesIgnoreThePrefixColumn()
    {
        var (window, editor) = Host("");
        try
        {
            var decoration = new DiffDecoration(editor);
            var spaces = Diff(
                new DiffHunk("@@ -1,2 +1,4 @@", [
                    new DiffLine(DiffLineKind.Context, 1, 1, "{"), new DiffLine(DiffLineKind.Added, null, 2, "    a"),
                    new DiffLine(DiffLineKind.Added, null, 3, "        b"), new DiffLine(DiffLineKind.Context, 2, 4, "}")]),
                new DiffHunk("@@ -60,2 +62,3 @@", [
                    new DiffLine(DiffLineKind.Context, 60, 62, "{"), new DiffLine(DiffLineKind.Added, null, 63, "    c"),
                    new DiffLine(DiffLineKind.Context, 61, 64, "}")]));
            decoration.SetDiff(spaces); Settle(window);
            var view = editor.TextArea.TextView;
            editor.Document.GetText(editor.Document.GetLineByNumber(3)).Test().Be("+        b");
            var segments = editor.IndentGuides.Segments(view);
            var deep = segments.Where(segment => segment.Row == 3).ToArray();
            deep.Select(segment => segment.Level).ToArray().Test().BeSequenceEqualTo([0, 1]);
            Near(deep[0].X, view.GetVisualPosition(new TextViewPosition(3, 2), VisualYPosition.LineTop).X, 1).Test().BeTrue();
            Near(deep[1].X, view.GetVisualPosition(new TextViewPosition(3, 6), VisualYPosition.LineTop).X, 1).Test().BeTrue();
            var separator = DiffSourceMap.UnifiedDocument(spaces).Separators!.Single();
            editor.Document.GetText(editor.Document.GetLineByNumber(separator)).Contains("unchanged", StringComparison.Ordinal).Test().BeTrue();
            segments.Any(segment => segment.Row == separator).Test().BeFalse();

            // The marker shifts tab stops: the second tab of "+\t\tb" ends where the text of "+\tb" begins.
            decoration.SetDiff(Diff(new DiffHunk("@@ -1,2 +1,6 @@", [
                new DiffLine(DiffLineKind.Context, 1, 1, "{"), new DiffLine(DiffLineKind.Added, null, 2, "\tb"),
                new DiffLine(DiffLineKind.Added, null, 3, "\t\tb"), new DiffLine(DiffLineKind.Added, null, 4, ""),
                new DiffLine(DiffLineKind.Added, null, 5, "\t\tc"), new DiffLine(DiffLineKind.Context, 2, 6, "}")])));
            Settle(window);
            editor.Document.GetText(editor.Document.GetLineByNumber(3)).Test().Be("+\t\tb");
            var tabbed = editor.IndentGuides.Segments(view).Where(segment => segment.Row == 3).ToArray();
            tabbed.Select(segment => segment.Level).ToArray().Test().BeSequenceEqualTo([0, 1]);
            Near(tabbed[1].X, view.GetVisualPosition(new TextViewPosition(2, 3), VisualYPosition.LineTop).X, 1).Test().BeTrue();
            Near(tabbed[0].X, view.GetVisualPosition(new TextViewPosition(2, 2), VisualYPosition.LineTop).X, 1).Test().BeTrue();
            // A blank row has no tabs to measure, so it continues its block's guides where the rows around it draw them.
            var blank = editor.IndentGuides.Segments(view).Where(segment => segment.Row == 4).ToArray();
            blank.Select(segment => segment.Level).ToArray().Test().BeSequenceEqualTo([0, 1]);
            Near(blank[1].X, tabbed[1].X, .01).Test().BeTrue();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public void TheCaretsBlockGuideIsStronger()
    {
        foreach (var theme in Themes)
        {
            var (window, editor) = Host(Sample, theme);
            try
            {
                var view = editor.TextArea.TextView;
                editor.TextArea.Caret.Line = 5; Settle(window);
                Active(editor).Test().BeSequenceEqualTo(["5:1", "6:1", "7:1"]);
                // Row 6 is blank, so its level 1 guide has nothing but the canvas around it.
                var guide = editor.IndentGuides.Segments(view).Single(segment => segment.Row == 6 && segment.Level == 1);
                var active = Pixel(window, view, guide.X, guide);
                var canvas = Pixel(window, view, guide.X + 3, guide);

                // The block around line 3 is level 0, which plain code does not draw, so row 6 keeps a faint guide.
                editor.TextArea.Caret.Line = 3; Settle(window);
                Active(editor).Length.Test().Be(0);
                var inactive = Pixel(window, view, guide.X, guide);
                active.Test().NotBe(inactive);
                active.Test().NotBe(canvas);
                inactive.Test().NotBe(canvas);
            }
            finally { window.Close(); }
        }
    }

    [AvaloniaTest]
    public void GuidesContinueThroughBlankLinesAndStopAtWrappedRows()
    {
        var (window, editor) = Host(Sample.Replace("y();", "y(" + Words + ");", StringComparison.Ordinal));
        try
        {
            var view = editor.TextArea.TextView;
            editor.IndentGuides.Segments(view).Any(segment => segment.Row == 6 && segment.Level == 1).Test().BeTrue();
            editor.ApplyWordWrap(true); Settle(window);
            var visual = Visual(view, 7);
            (visual.TextLines.Count > 1).Test().BeTrue();
            // The first visual row ends where AvaloniaEdit places the second one: the row pitch, not the glyph height.
            var first = visual.GetTextLineVisualYPosition(visual.TextLines[1], VisualYPosition.LineTop) - visual.VisualTop;
            (first < visual.Height - .5).Test().BeTrue();
            foreach (var segment in editor.IndentGuides.Segments(view).Where(segment => segment.Row == 7))
            {
                Near(segment.Top, visual.VisualTop - view.VerticalOffset, .5).Test().BeTrue();
                Near(segment.Bottom - segment.Top, first, .5).Test().BeTrue();
            }
            // A blank row still carries its block's guide while wrapping.
            editor.IndentGuides.Segments(view).Any(segment => segment.Row == 6 && segment.Level == 1).Test().BeTrue();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public void GuidesNeverCrossWrappedContinuationRows()
    {
        var text = string.Join("\n", "a", "    b", "        c", "            d", "                e(" + Words + ");", "            f", "        g", "    h", "i");
        var (window, editor) = Host(text);
        try
        {
            editor.ApplyWordWrap(true); Settle(window);
            var view = editor.TextArea.TextView;
            var visual = Visual(view, 5);
            (visual.TextLines.Count >= 3).Test().BeTrue();
            var continuationTop = visual.GetTextLineVisualYPosition(visual.TextLines[1], VisualYPosition.LineTop) - view.VerticalOffset;
            var continuationBottom = visual.VisualTop + visual.Height - view.VerticalOffset;
            var segments = editor.IndentGuides.Segments(view);
            segments.Count(segment => segment.Row == 5).Test().Be(3);
            segments.Any(segment => segment.Top < continuationBottom - .5 && segment.Bottom > continuationTop + .5).Test().BeFalse();
            // The rows after the wrapped line pick their guides up again.
            segments.Count(segment => segment.Row == 6).Test().Be(2);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public void AFullLineSelectionKeepsItsOwnBlock()
    {
        var (window, editor) = Host(Sample);
        try
        {
            // Rows 5 to 7 selected whole, as a triple click or Shift+Down leaves them: the selection ends at column 1 of row 8.
            var document = editor.Document;
            var start = document.GetLineByNumber(5).Offset;
            editor.Select(start, document.GetLineByNumber(8).Offset - start);
            Settle(window);
            Active(editor).Test().BeSequenceEqualTo(["5:1", "6:1", "7:1"]);

            // A selection that reaches into row 8 takes it in, so the enclosing level 0 block is active, which plain code
            // does not draw.
            editor.Select(start, document.GetLineByNumber(8).Offset + 2 - start);
            Settle(window);
            Active(editor).Length.Test().Be(0);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public void MetadataRowsDrawNoGuidesButKeepTheirBlock()
    {
        var (window, editor) = Host("");
        try
        {
            var decoration = new DiffDecoration(editor);
            decoration.SetDiff(Diff(new DiffHunk("@@ -1,3 +1,3 @@", [
                new DiffLine(DiffLineKind.Context, 1, 1, "{"), new DiffLine(DiffLineKind.Context, 2, 2, "    a"),
                new DiffLine(DiffLineKind.Removed, 3, null, "        old"),
                new DiffLine(DiffLineKind.Metadata, null, null, "\\ No newline at end of file"),
                new DiffLine(DiffLineKind.Added, null, 3, "        new"), new DiffLine(DiffLineKind.Context, 4, 4, "}")])));
            Settle(window);
            var document = editor.Document;
            var metadata = document.Lines.Single(line => document.GetText(line).Contains("No newline", StringComparison.Ordinal)).LineNumber;
            document.GetText(document.GetLineByNumber(metadata)).StartsWith('\\').Test().BeTrue();
            // The row continues the block for depth, so the guides above and below it stay one run.
            editor.IndentGuides.Layout.Depth(metadata).Test().Be(2);
            var segments = editor.IndentGuides.Segments(editor.TextArea.TextView);
            segments.Any(segment => segment.Row == metadata).Test().BeFalse();
            segments.Count(segment => segment.Row == metadata - 1).Test().Be(2);
            segments.Count(segment => segment.Row == metadata + 1).Test().Be(2);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public void GuidesExamineOnlyTheRowsInView()
    {
        var block = "block\n{\n    a\n        b\n\n        c\n    d\n}";
        var (window, editor) = Host(string.Join("\n", Enumerable.Repeat(block, 2_500)));
        try
        {
            editor.Document.LineCount.Test().Be(20_000);
            var view = editor.TextArea.TextView;
            var layout = editor.IndentGuides.Layout;
            layout.Unit.Test().Be(new IndentUnit(4, false));
            layout.ResetCounter();
            editor.ScrollToLine(10_000); Settle(window);
            editor.IndentGuides.Layout.Test().BeSameAs(layout);
            view.VisualLines.Any(line => line.FirstDocumentLine.LineNumber == 10_000).Test().BeTrue();
            layout.RowsMeasured.Test().BePositive();
            layout.RowsMeasured.Test().BeLessThanOrEqualTo(3 * view.VisualLines.Count);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public void EmptyAndHunklessDocumentsDrawNoGuides()
    {
        foreach (var text in new[] { "", "    \n\t\n        \n" })
        {
            var (window, editor) = Host(text);
            try { editor.IndentGuides.Segments(editor.TextArea.TextView).Count.Test().Be(0); Settle(window); }
            finally { window.Close(); }
        }

        var (diffWindow, diffEditor) = Host("");
        try
        {
            var decoration = new DiffDecoration(diffEditor);
            decoration.SetDiff(new FileDiff("tool.sh", Comparison.Head, "diff --git a/tool.sh b/tool.sh\nold mode 100644\nnew mode 100755\n", false, []));
            Settle(diffWindow);
            diffEditor.Text.Contains("new mode", StringComparison.Ordinal).Test().BeTrue();
            diffEditor.IndentGuides.Segments(diffEditor.TextArea.TextView).Count.Test().Be(0);
            decoration.Clear(); Settle(diffWindow);
            diffEditor.IndentGuides.Segments(diffEditor.TextArea.TextView).Count.Test().Be(0);
        }
        finally { diffWindow.Close(); }
    }

    [AvaloniaTest]
    public void IndentGuideTokensAreSubtleInBothThemes()
    {
        foreach (var theme in Themes)
        {
            var normal = Avalonia.Application.Current!.FindResource(theme, "Code.IndentGuide") as ISolidColorBrush;
            var active = Avalonia.Application.Current!.FindResource(theme, "Code.IndentGuideActive") as ISolidColorBrush;
            normal.Test().NotBeNull();
            active.Test().NotBeNull();
            ((int)normal!.Color.A).Test().BeLessThanOrEqualTo(0x50);
            ((int)active!.Color.A).Test().BeLessThanOrEqualTo(0x50);
            ((int)active.Color.A).Test().BeGreaterThan(normal.Color.A);
        }
    }

    [AvaloniaTest]
    public void IndentGuidesRenderInBothThemes()
    {
        const string code = "namespace Reports\n{\n    public sealed class Summary\n    {\n        public int Total(int[] values)\n        {\n            var sum = 0;\n            foreach (var value in values)\n            {\n                if (value > 0)\n                    sum += value;\n\n                Trace(value);\n            }\n            return sum;\n        }\n    }\n}";
        var diff = Diff(new DiffHunk("@@ -5,9 +5,11 @@", [
            new DiffLine(DiffLineKind.Context, 5, 5, "        public int Total(int[] values)"), new DiffLine(DiffLineKind.Context, 6, 6, "        {"),
            new DiffLine(DiffLineKind.Removed, 7, null, "            int sum = 0;"), new DiffLine(DiffLineKind.Added, null, 7, "            var sum = 0;"),
            new DiffLine(DiffLineKind.Context, 8, 8, "            foreach (var value in values)"), new DiffLine(DiffLineKind.Context, 9, 9, "            {"),
            new DiffLine(DiffLineKind.Added, null, 10, "                if (value > 0)"), new DiffLine(DiffLineKind.Context, 10, 11, "                    sum += value;"),
            new DiffLine(DiffLineKind.Added, null, 12, ""), new DiffLine(DiffLineKind.Added, null, 13, "                Trace(value);"),
            new DiffLine(DiffLineKind.Context, 11, 14, "            }"), new DiffLine(DiffLineKind.Context, 12, 15, "            return sum;"),
            new DiffLine(DiffLineKind.Context, 13, 16, "        }")]));
        foreach (var theme in Themes)
        {
            var unified = Editor(""); var files = Editor(code); files.ShowLineNumbers = true;
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
            Grid.SetColumn(files, 1); grid.Children.Add(unified); grid.Children.Add(files);
            var window = new Window { Width = 900, Height = 560, Content = grid, RequestedThemeVariant = theme };
            try
            {
                window.Show();
                Paint(window, unified); Paint(window, files);
                var decoration = new DiffDecoration(unified);
                decoration.SetDiff(diff);
                files.TextArea.Caret.Line = 10;
                Settle(window);
                var name = theme == ThemeVariant.Dark ? "dark" : "light";
                unified.IndentGuides.Segments(unified.TextArea.TextView).Count.Test().BePositive();
                files.IndentGuides.Segments(files.TextArea.TextView).Any(segment => segment.Active).Test().BeTrue();
                SaveFrame(window, $"indent-guides-{name}.png");
                decoration.ColorScheme = DiffColorScheme.Blocks; Settle(window);
                SaveFrame(window, $"indent-guides-blocks-{name}.png");
            }
            finally { window.Close(); }
        }
    }

    [AvaloniaTest]
    public void NewTextInfersItsOwnIndentation()
    {
        const string TwoSpaces = "class A\n{\n  void M()\n  {\n    x();\n  }\n}\n";
        const string FourSpaces = "class B\n{\n    void M()\n    {\n        y();\n    }\n}\n";
        var (window, editor) = Host(TwoSpaces);
        try
        {
            editor.IndentGuides.Layout.Unit.Size.Test().Be(2);
            // Setting the text replaces the whole document in one small change; it is new text all the same.
            editor.Text = FourSpaces; Settle(window);
            editor.IndentGuides.Layout.Unit.Size.Test().Be(4);
            // The search preview and the merge panes set their text through the syntax colours.
            new FileSyntaxColors(editor).SetText(TwoSpaces); Settle(window);
            editor.IndentGuides.Layout.Unit.Size.Test().Be(2);
            // A small edit keeps the unit already read.
            editor.Document.Insert(editor.Document.GetLineByNumber(3).Offset, "    "); Settle(window);
            editor.IndentGuides.Layout.Unit.Size.Test().Be(2);
        }
        finally { window.Close(); }
    }

    private static string[] Active(ReadOnlyDiffEditor editor) =>
        [.. editor.IndentGuides.Segments(editor.TextArea.TextView).Where(segment => segment.Active).Select(segment => $"{segment.Row}:{segment.Level}")];

    private static FileDiff Diff(params DiffHunk[] hunks) =>
        new("src/Sample.cs", Comparison.WorkingTree, "diff --git a/src/Sample.cs b/src/Sample.cs\n", false, hunks);

    private static bool Near(double actual, double expected, double tolerance) => Math.Abs(actual - expected) <= tolerance;

    private static VisualLine Visual(TextView view, int row) => view.VisualLines.First(line => line.FirstDocumentLine.LineNumber == row);

    /// <summary>The rendered pixel in the middle of a segment's rows, at a view x position.</summary>
    private static uint Pixel(Window window, TextView view, double x, IndentGuideSegment segment)
    {
        var point = view.TranslatePoint(new Point(Math.Round(x) + .5, (segment.Top + segment.Bottom) / 2), window)!.Value;
        using var frame = window.CaptureRenderedFrame(); using var pixels = frame!.Lock();
        double scaleX = frame.PixelSize.Width / window.ClientSize.Width, scaleY = frame.PixelSize.Height / window.ClientSize.Height;
        return (uint)System.Runtime.InteropServices.Marshal.ReadInt32(pixels.Address + (int)(point.Y * scaleY) * pixels.RowBytes + (int)(point.X * scaleX) * 4);
    }

    private static void SaveFrame(Window window, string name)
    {
        using var frame = window.CaptureRenderedFrame();
        frame.Test().NotBeNull();
        if (Environment.GetEnvironmentVariable("TREESI_RENDER_OUTPUT") is not { Length: > 0 } directory) return;
        Directory.CreateDirectory(directory);
        frame!.Save(Path.Combine(directory, name), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
    }

    private static ReadOnlyDiffEditor Editor(string text) => new()
    {
        FontSize = 13,
        FontFamily = new FontFamily("Cascadia Mono,Consolas,Menlo,monospace"),
        ShowLineNumbers = false,
        Text = text
    };

    /// <summary>The viewer colours the workspace gives it: the diff canvas behind primary text.</summary>
    private static void Paint(Window window, TextEditor editor)
    {
        editor.Background = (IBrush)window.FindResource(window.ActualThemeVariant, "Diff.Canvas")!;
        editor.Foreground = (IBrush)window.FindResource(window.ActualThemeVariant, "Text.Primary")!;
        window.Background = editor.Background;
    }

    private static (Window Window, ReadOnlyDiffEditor Editor) Host(string text, ThemeVariant? theme = null)
    {
        var editor = Editor(text);
        var window = new Window { Width = 600, Height = 400, Content = editor, RequestedThemeVariant = theme ?? ThemeVariant.Light };
        window.Show(); Paint(window, editor); Settle(window);
        return (window, editor);
    }

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        using (window.CaptureRenderedFrame()) { }
        Dispatcher.UIThread.RunJobs();
    }
}
