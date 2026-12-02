using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.NUnit;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;
using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Application;
using Treesi.Desktop.Appearance;
using Treesi.Domain;

namespace Treesi.Desktop.Tests;

/// <summary>
/// With wrap on, one document row can be several visual rows tall. Change backgrounds, the landing highlight, the overview
/// ruler, block navigation and find follow the measured heights instead of one line height per row. The fixture is a
/// unified diff with full context: sixty rows, rows 20 and 21 long added rows, and a removed row at 40.
/// </summary>
[TestFixture]
public sealed class WrappedDecorationTests
{
    private const int LongRow = 20, BlockRow = 40;
    private const string Token = "zebracornneedle";

    [AvaloniaTest]
    public async Task VisualRowsFollowWrappedHeights()
    {
        var window = await OpenAsync();
        try
        {
            var view = Editor(window).TextArea.TextView;
            // Wrap off: every row is one line height tall.
            for (var row = 1; row <= view.Document.LineCount; row++)
                Math.Abs(VisualRows.Bottom(view, row) - VisualRows.Top(view, row) - view.DefaultLineHeight).Test().BeLessThanOrEqualTo(1e-6);
            WrapOn(window);
            var wrapped = view.GetVisualLine(LongRow)!.Height;
            Math.Abs(VisualRows.Bottom(view, LongRow) - VisualRows.Top(view, LongRow) - wrapped).Test().BeLessThanOrEqualTo(1e-6);
            wrapped.Test().BeGreaterThan(2 * view.DefaultLineHeight);
            VisualRows.Top(view, view.Document.LineCount + 1).Test().Be(view.DocumentHeight);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task FlashAndOverviewMarksCoverTheWrappedHeight()
    {
        var window = await OpenAsync();
        try
        {
            WrapOn(window);
            var view = Editor(window).TextArea.TextView;
            var first = view.GetVisualLine(LongRow)!.Height; var second = view.GetVisualLine(LongRow + 1)!.Height;
            (second > 2 * view.DefaultLineHeight).Test().BeTrue();
            _ = window.UnifiedDiffDecoration.Flash(LongRow, 2);
            var band = window.UnifiedDiffDecoration.FlashBand(view);
            Math.Abs(band.Top - (VisualRows.Top(view, LongRow) - view.VerticalOffset)).Test().BeLessThanOrEqualTo(.5);
            Math.Abs(band.Bottom - band.Top - (first + second)).Test().BeLessThanOrEqualTo(.5);

            var ruler = window.FindControl<DiffOverviewRuler>("DiffEditorRuler")!;
            var mark = ruler.Marks.Single(item => item.FirstRow == LongRow);
            mark.RowCount.Test().Be(2);
            var scale = ruler.Bounds.Height / Math.Max(view.DocumentHeight, view.Bounds.Height);
            var span = ruler.MarkSpan(mark)!.Value;
            Math.Abs(span.Height - (VisualRows.Bottom(view, LongRow + 1) - VisualRows.Top(view, LongRow)) * scale).Test().BeLessThanOrEqualTo(1);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task BlockNavigationLandsWrappedRowsAtTheReadingLine()
    {
        var window = await OpenAsync();
        try
        {
            WrapOn(window);
            var editor = Editor(window);
            var scroller = editor.FindDescendantOfType<ScrollViewer>()!;
            Click(window, "NextBlockButton"); WordWrapWorkspaceTests.Settle(window);
            Click(window, "NextBlockButton");
            for (var frame = 0; frame < 4; frame++) WordWrapWorkspaceTests.Settle(window);
            window.FindControl<TextBlock>("BlockPosition")!.Text.Test().Be("Block 2 of 2");
            ReadingLineDistance(editor, scroller, BlockRow).Test().BeLessThanOrEqualTo(1);

            // With motion the jump eases into place and still lands the row at the reading line.
            window.FindControl<CheckBox>("ReduceMotionToggle")!.IsChecked = false;
            scroller.Offset = default;
            WordWrapWorkspaceTests.Settle(window);
            Click(window, "NextBlockButton");
            await DiffMotion.Pending; WordWrapWorkspaceTests.Settle(window); await DiffMotion.Pending;
            window.FindControl<TextBlock>("BlockPosition")!.Text.Test().Be("Block 1 of 2");
            Click(window, "NextBlockButton");
            await DiffMotion.Pending; WordWrapWorkspaceTests.Settle(window); await DiffMotion.Pending;
            for (var frame = 0; frame < 4; frame++) WordWrapWorkspaceTests.Settle(window);
            window.FindControl<TextBlock>("BlockPosition")!.Text.Test().Be("Block 2 of 2");
            ReadingLineDistance(editor, scroller, BlockRow).Test().BeLessThanOrEqualTo(1);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task FindLandsOnTheWrappedRowOfTheMatch()
    {
        var window = await OpenAsync();
        try
        {
            WrapOn(window);
            var editor = Editor(window);
            var view = editor.TextArea.TextView;
            var scroller = editor.FindDescendantOfType<ScrollViewer>()!;
            window.FindControl<TextBox>("DiffSearch")!.Text = Token;
            Click(window, "FindNextButton");
            for (var frame = 0; frame < 4; frame++) WordWrapWorkspaceTests.Settle(window);
            editor.SelectedText.Test().Be(Token);
            var location = editor.Document.GetLocation(editor.SelectionStart);
            location.Line.Test().Be(LongRow);
            // The match sits a few visual rows into its line, so the line's first row would land too high.
            var y = view.GetVisualPosition(new TextViewPosition(location.Line, location.Column), VisualYPosition.LineTop).Y;
            (y - view.GetVisualTopByDocumentLine(LongRow)).Test().BeGreaterThan(1.5 * view.DefaultLineHeight);
            Math.Abs(y - view.VerticalOffset - scroller.Viewport.Height * DiffScrollLink.ReadingLine).Test().BeLessThanOrEqualTo(view.DefaultLineHeight);
            scroller.Offset.X.Test().Be(0);
        }
        finally { window.Close(); }
    }

    private static double ReadingLineDistance(TextEditor editor, ScrollViewer scroller, int row)
    {
        var view = editor.TextArea.TextView;
        return Math.Abs(view.GetVisualTopByDocumentLine(row) - view.VerticalOffset - scroller.Viewport.Height * DiffScrollLink.ReadingLine);
    }

    private static void WrapOn(Window window)
    {
        WordWrapWorkspaceTests.ClickToggle(window, window.FindControl<ToggleButton>("WrapLinesToggle")!);
        for (var frame = 0; frame < 3; frame++) WordWrapWorkspaceTests.Settle(window);
        Editor(window).WordWrap.Test().BeTrue();
    }

    private static ReadOnlyDiffEditor Editor(Window window) => window.FindControl<ReadOnlyDiffEditor>("DiffEditor")!;

    private static void Click(Window window, string name) => window.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    /// <summary>
    /// Tall enough to show rows 1 to 21 wrapped at the top, and short enough that row 40 reaches the reading line before
    /// the end of the document clamps the scroll.
    /// </summary>
    private static async Task<MainWindow> OpenAsync()
    {
        var window = new MainWindow(new WrappedInspector(), null, new ThemeController(Avalonia.Application.Current!, new Preferences()),
            readingPreferences: new ReadingStore(false))
        { Width = 1200, Height = 720 };
        window.Show(); await window.OpenRepositoryAsync("fixture");
        window.FindControl<CheckBox>("ReduceMotionToggle")!.IsChecked = true;
        WordWrapWorkspaceTests.Settle(window);
        return window;
    }

    private sealed class Preferences : IThemePreferenceStore
    {
        public string? Load() => "dark";
        public bool Save(string themeId) => true;
    }

    private sealed class WrappedInspector : IInspectionService
    {
        private static readonly string Filler = string.Join(" ", Enumerable.Repeat("words that keep going", 30));

        public Task<RepositorySnapshot> InspectAsync(string path, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RepositorySnapshot("fixture", "sample.txt", [new FileChange("sample.txt", null, ".", "M")]));

        public Task<FileDiff> DiffAsync(string repository, string path, Comparison comparison, CancellationToken cancellationToken = default, DiffOptions? options = null)
        {
            var lines = new List<DiffLine>();
            int before = 0, after = 0;
            for (var row = 1; row <= 60; row++)
                lines.Add(row switch
                {
                    LongRow => new(DiffLineKind.Added, null, ++after, Filler[..250] + " " + Token + " " + Filler[..150]),
                    LongRow + 1 => new(DiffLineKind.Added, null, ++after, "long second " + Filler[..380]),
                    BlockRow => new(DiffLineKind.Removed, ++before, null, "removed forty"),
                    _ => new(DiffLineKind.Context, ++before, ++after, $"unchanged {row}")
                });
            var hunk = new DiffHunk($"@@ -1,{before} +1,{after} @@", lines);
            var patch = string.Join("\n", new[] { hunk.Header }.Concat(lines.Select(line =>
                (line.Kind == DiffLineKind.Removed ? "-" : line.Kind == DiffLineKind.Added ? "+" : " ") + line.Text))) + "\n";
            return Task.FromResult(new FileDiff(path, comparison, patch, false, [hunk], Options: new DiffOptions(FullContext: true)));
        }
    }
}
