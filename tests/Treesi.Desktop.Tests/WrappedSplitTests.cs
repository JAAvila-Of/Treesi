using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Application;
using Treesi.Desktop.Appearance;
using Treesi.Domain;

namespace Treesi.Desktop.Tests;

/// <summary>
/// Side by side with wrap on: rows wrap to different heights on each side, so the scroll link, the connectors and the
/// line numbers work in pixels rather than rows. The fixture has full context: rows 1-30 unchanged on both sides, with
/// row 10 a long unchanged row; row 31 replaced, short on the left and long on the right; rows 32-71 unchanged.
/// </summary>
[TestFixture]
public sealed class WrappedSplitTests
{
    private const int LongContext = 10, Replaced = 31;

    [AvaloniaTest]
    public async Task LongContextRowsWrapEquallyOnBothSides()
    {
        var window = await OpenWrappedSplitAsync();
        try
        {
            var (before, after) = Editors(window);
            var left = before.TextArea.TextView.GetVisualLine(LongContext)!.Height;
            var right = after.TextArea.TextView.GetVisualLine(LongContext)!.Height;
            Near(left, right, .5).Test().BeTrue();
            (right > 2 * after.TextArea.TextView.DefaultLineHeight).Test().BeTrue();
            ScrollToReadingLine(after, 20);
            for (var frame = 0; frame < 4; frame++) Settle(window);
            Near(Top(window, before, 20), Top(window, after, 20), 1).Test().BeTrue();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task NavigatingToAOneSidedWrappedBlockLinesUpBothSides()
    {
        var window = await OpenWrappedSplitAsync();
        try
        {
            var (before, after) = NavigateToReplaced(window);
            Near(Top(window, before, Replaced), Top(window, after, Replaced), 1).Test().BeTrue();
            AtReadingLine(window, after, Replaced).Test().BeTrue();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task ContextBelowAWrappedBlockStaysLevel()
    {
        var window = await OpenWrappedSplitAsync();
        try
        {
            // Navigating shows the block first, so the long row is measured before the offset below it is worked out.
            var (before, after) = NavigateToReplaced(window);
            ScrollToReadingLine(after, 36);
            for (var frame = 0; frame < 4; frame++) Settle(window);
            AtReadingLine(window, after, 36).Test().BeTrue();
            Near(Top(window, before, 36), Top(window, after, 36), 1).Test().BeTrue();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task ConnectorsSpanEachSidesWrappedHeight()
    {
        var window = await OpenWrappedSplitAsync();
        try
        {
            var (before, after) = NavigateToReplaced(window);
            var gutter = window.FindControl<DiffConnectorGutter>("SplitGutter")!;
            var left = before.TextArea.TextView; var right = after.TextArea.TextView;
            var (rightTop, rightBottom) = gutter.Range(right, Replaced, 1);
            Near(rightBottom - rightTop, right.GetVisualLine(Replaced)!.Height, 1).Test().BeTrue();
            (rightBottom - rightTop > 3 * right.DefaultLineHeight).Test().BeTrue();
            var (leftTop, leftBottom) = gutter.Range(left, Replaced, 1);
            Near(leftBottom - leftTop, left.DefaultLineHeight, 1).Test().BeTrue();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest, TestCase("dark"), TestCase("light")]
    public async Task WrappedSplitRendersInBothThemes(string theme)
    {
        var window = await OpenWrappedSplitAsync(theme);
        try
        {
            // The replaced block at the reading line: one short row on the left joined to a long wrapped row on the right.
            var (before, after) = NavigateToReplaced(window);
            var gutter = window.FindControl<DiffConnectorGutter>("SplitGutter")!;
            var (rightTop, rightBottom) = gutter.Range(after.TextArea.TextView, Replaced, 1);
            (rightBottom - rightTop > 3 * after.TextArea.TextView.DefaultLineHeight).Test().BeTrue();
            Near(Top(window, before, Replaced), Top(window, after, Replaced), 1).Test().BeTrue();
            SaveFrame(window, $"wrap-split-{theme}.png");
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task SplitNumbersMarkOnlyTheFirstVisualRow()
    {
        var window = await OpenWrappedSplitAsync();
        try
        {
            var (_, after) = NavigateToReplaced(window);
            var gutter = window.FindControl<DiffConnectorGutter>("SplitGutter")!;
            var view = after.TextArea.TextView;
            var visual = view.GetVisualLine(Replaced)!;
            var first = visual.TextLines[0].Height;
            (visual.TextLines.Count > 3).Test().BeTrue();
            // The right number column, inside its borders.
            var columnLeft = gutter.NumberWidth + 30 + 1; var columnRight = gutter.Bounds.Width - 3;
            var rowTop = visual.VisualTop - view.VerticalOffset;
            using var frame = window.CaptureRenderedFrame(); using var pixels = frame!.Lock();
            var continuation = Band(window, pixels, frame.PixelSize, gutter, view, columnLeft, columnRight, rowTop + first + 2, rowTop + visual.Height - 2);
            continuation.Count.Test().Be(1);
            var fill = continuation.Single();
            // The first row carries the number over the same fill; the continuation rows carry nothing but the fill.
            var number = Band(window, pixels, frame.PixelSize, gutter, view, columnLeft, columnRight, rowTop + 1, rowTop + first - 1);
            (number.Count > 1).Test().BeTrue();
            number.Contains(fill).Test().BeTrue();
            var below = view.GetVisualLine(Replaced + 2)!;
            var context = Band(window, pixels, frame.PixelSize, gutter, view, columnRight - 2, columnRight, below.VisualTop - view.VerticalOffset + 1, below.VisualTop - view.VerticalOffset + 3);
            context.Contains(fill).Test().BeFalse();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task ScrollingTheWrappedSideNeverPullsItselfBack()
    {
        var window = await OpenWrappedSplitAsync();
        try
        {
            var (before, after) = NavigateToReplaced(window);
            var view = after.TextArea.TextView;
            var scroller = after.FindDescendantOfType<ScrollViewer>()!;
            // The reading line half way down the long replaced row, where the left side has a single short row.
            var wanted = view.GetVisualTopByDocumentLine(Replaced) + view.GetVisualLine(Replaced)!.Height / 2 - scroller.Viewport.Height / 3;
            scroller.Offset = scroller.Offset.WithY(wanted);
            for (var frame = 0; frame < 8; frame++) Settle(window);
            Near(scroller.Offset.Y, wanted, .5).Test().BeTrue();
            var left = before.FindDescendantOfType<ScrollViewer>()!.Offset.Y;
            for (var frame = 0; frame < 4; frame++) Settle(window);
            Near(before.FindDescendantOfType<ScrollViewer>()!.Offset.Y, left, .5).Test().BeTrue();
            Near(scroller.Offset.Y, wanted, .5).Test().BeTrue();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task ResizingWithWrapKeepsTheSidesLevel()
    {
        var window = await OpenWrappedSplitAsync();
        try
        {
            var (before, after) = NavigateToReplaced(window);
            var moves = Track(before);
            window.Width = 900;
            for (var frame = 0; frame < 4; frame++) Settle(window);
            Near(Top(window, before, Replaced), Top(window, after, Replaced), 1).Test().BeTrue();
            (moves.Count - 1 <= 3).Test().BeTrue();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task ResizingRewrapsAboveTheReadingLineAndTheFollowerSettles()
    {
        var window = await OpenWrappedSplitAsync();
        try
        {
            var (before, after) = NavigateToReplaced(window);
            ScrollToReadingLine(after, 40);
            for (var frame = 0; frame < 4; frame++) Settle(window);
            var scroller = after.FindDescendantOfType<ScrollViewer>()!;
            var leader = scroller.Offset.Y;
            var moves = Track(before);
            // Narrower sides wrap the long row above the reading line into more rows, moving what the right side reads
            // without any scrolling; the left side must settle level with it, and the right side stays where it is.
            window.Width = 900;
            for (var frame = 0; frame < 4; frame++) Settle(window);
            Near(scroller.Offset.Y, leader, .5).Test().BeTrue();
            var view = after.TextArea.TextView;
            var reading = view.GetDocumentLineByVisualTop(scroller.Offset.Y + scroller.Viewport.Height / 3)!.LineNumber;
            (reading > Replaced && reading < 40).Test().BeTrue();
            Near(Top(window, before, reading), Top(window, after, reading), 1).Test().BeTrue();
            (moves.Count - 1 is >= 1 and <= 3).Test().BeTrue();
            var settled = before.FindDescendantOfType<ScrollViewer>()!.Offset.Y;
            for (var frame = 0; frame < 4; frame++) Settle(window);
            Near(before.FindDescendantOfType<ScrollViewer>()!.Offset.Y, settled, .5).Test().BeTrue();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task ScrollingTheFollowingSideMakesItLead()
    {
        var window = await OpenWrappedSplitAsync();
        try
        {
            // The right side led the navigation; each scroll of the left side must stay where the person put it, and the
            // right side must follow it.
            var (before, after) = NavigateToReplaced(window);
            var scroller = before.FindDescendantOfType<ScrollViewer>()!;
            var other = after.FindDescendantOfType<ScrollViewer>()!;
            var step = 3 * before.TextArea.TextView.DefaultLineHeight;
            for (var notch = 1; notch <= 4; notch++)
            {
                var following = other.Offset.Y;
                var wanted = scroller.Offset.Y + step;
                scroller.Offset = scroller.Offset.WithY(wanted);
                for (var frame = 0; frame < 4; frame++) Settle(window);
                Near(scroller.Offset.Y, wanted, .5).Test().BeTrue();
                (Math.Abs(other.Offset.Y - following) > .5).Test().BeTrue();
                var reading = ReadingRow(before);
                Near(Top(window, before, reading), Top(window, after, reading), 1).Test().BeTrue();
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task RepeatedResizingKeepsTheSidesLevel()
    {
        var window = await OpenWrappedSplitAsync();
        try
        {
            var (before, after) = NavigateToReplaced(window);
            ScrollToReadingLine(after, 38);
            for (var frame = 0; frame < 4; frame++) Settle(window);
            // More rewraps than the corrections one move allows: each resize gets its own.
            foreach (var width in new[] { 900, 700, 1200, 800, 1300, 650 })
            {
                window.Width = width;
                for (var frame = 0; frame < 6; frame++) Settle(window);
                var reading = ReadingRow(after);
                Near(Top(window, before, reading), Top(window, after, reading), 1).Test().BeTrue();
            }
        }
        finally { window.Close(); }
    }

    private static int ReadingRow(TextEditor editor)
    {
        var scroller = editor.FindDescendantOfType<ScrollViewer>()!;
        return editor.TextArea.TextView.GetDocumentLineByVisualTop(scroller.Offset.Y + scroller.Viewport.Height / 3)!.LineNumber;
    }

    private static (TextEditor Before, TextEditor After) NavigateToReplaced(Window window)
    {
        var (before, after) = Editors(window);
        after.TextArea.Focus();
        window.FindControl<Button>("NextBlockButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        for (var frame = 0; frame < 4; frame++) Settle(window);
        window.FindControl<TextBlock>("BlockPosition")!.Text.Test().Be("Block 1 of 1");
        return (before, after);
    }

    private static void ScrollToReadingLine(TextEditor editor, int row)
    {
        var scroller = editor.FindDescendantOfType<ScrollViewer>()!;
        scroller.Offset = scroller.Offset.WithY(editor.TextArea.TextView.GetVisualTopByDocumentLine(row) - scroller.Viewport.Height / 3);
    }

    /// <summary>The distinct colours of a rectangle given in gutter x and text view y coordinates.</summary>
    private static HashSet<uint> Band(Window window, ILockedFramebuffer pixels, PixelSize size, Control gutter, Visual view, double left, double right, double top, double bottom)
    {
        var colours = new HashSet<uint>();
        var origin = view.TranslatePoint(default, window)!.Value.Y;
        var gutterLeft = gutter.TranslatePoint(default, window)!.Value.X;
        double scaleX = size.Width / window.ClientSize.Width, scaleY = size.Height / window.ClientSize.Height;
        for (var y = (int)Math.Ceiling((origin + top) * scaleY); y <= (int)Math.Floor((origin + bottom) * scaleY); y++)
            for (var x = (int)Math.Ceiling((gutterLeft + left) * scaleX); x <= (int)Math.Floor((gutterLeft + right) * scaleX); x++)
                colours.Add((uint)System.Runtime.InteropServices.Marshal.ReadInt32(pixels.Address + y * pixels.RowBytes + x * 4));
        return colours;
    }

    private static bool Near(double actual, double expected, double tolerance) => Math.Abs(actual - expected) <= tolerance;

    /// <summary>True when a row sits at the reading line, a third of the way down the editor.</summary>
    private static bool AtReadingLine(Window window, TextEditor editor, int row)
    {
        var view = editor.TextArea.TextView;
        var top = view.TranslatePoint(default, window)!.Value.Y;
        return Math.Abs(Top(window, editor, row) - top - view.Bounds.Height / 3) <= view.DefaultLineHeight;
    }

    private static List<double> Track(TextEditor editor)
    {
        var scroller = editor.FindDescendantOfType<ScrollViewer>()!;
        var path = new List<double> { scroller.Offset.Y };
        scroller.PropertyChanged += (_, change) => { if (change.Property == ScrollViewer.OffsetProperty) path.Add(scroller.Offset.Y); };
        return path;
    }

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        using (window.CaptureRenderedFrame()) { }
        Dispatcher.UIThread.RunJobs();
    }

    private static double Top(Window window, TextEditor editor, int row)
    {
        var view = editor.TextArea.TextView;
        return view.TranslatePoint(new Point(0, view.GetVisualTopByDocumentLine(row) - view.VerticalOffset), window)!.Value.Y;
    }

    private static (TextEditor Before, TextEditor After) Editors(Window window) =>
        (window.FindControl<TextEditor>("BeforeEditor")!, window.FindControl<TextEditor>("AfterEditor")!);

    private static void SaveFrame(Window window, string name)
    {
        using var frame = window.CaptureRenderedFrame();
        frame.Test().NotBeNull();
        if (Environment.GetEnvironmentVariable("TREESI_RENDER_OUTPUT") is not { Length: > 0 } directory) return;
        Directory.CreateDirectory(directory);
        frame!.Save(Path.Combine(directory, name), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
    }

    private static async Task<MainWindow> OpenWrappedSplitAsync(string theme = "dark")
    {
        var window = new MainWindow(new WrappedInspector(), null, new ThemeController(Avalonia.Application.Current!, new Preferences(theme)),
            readingPreferences: new ReadingStore(false))
        { Width = 1200, Height = 760 };
        window.Show(); await window.OpenRepositoryAsync("fixture");
        window.FindControl<CheckBox>("ReduceMotionToggle")!.IsChecked = true;
        window.FindControl<TabStrip>("DiffModeSelector")!.SelectedIndex = 1;
        Settle(window);
        WordWrapWorkspaceTests.ClickToggle(window, window.FindControl<ToggleButton>("WrapLinesToggle")!);
        for (var frame = 0; frame < 4; frame++) Settle(window);
        Editors(window).After.WordWrap.Test().BeTrue();
        return window;
    }

    private sealed class Preferences(string theme) : IThemePreferenceStore
    {
        public string? Load() => theme;
        public bool Save(string themeId) => true;
    }

    internal sealed class WrappedInspector : IInspectionService
    {
        private static readonly string Words = string.Join(" ", Enumerable.Repeat("words that keep going", 24));

        public Task<RepositorySnapshot> InspectAsync(string path, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RepositorySnapshot("fixture", "sample.txt", [new FileChange("sample.txt", null, ".", "M")]));

        public Task<FileDiff> DiffAsync(string repository, string path, Comparison comparison, CancellationToken cancellationToken = default, DiffOptions? options = null) =>
            Task.FromResult(Diff(path, comparison));

        /// <summary>The wrapped split comparison, shared with the file history split.</summary>
        internal static FileDiff Diff(string path, Comparison comparison)
        {
            var lines = new List<DiffLine>();
            for (var i = 1; i <= 30; i++) lines.Add(new(DiffLineKind.Context, i, i, i == LongContext ? "long context " + Words : $"unchanged before {i}"));
            lines.Add(new(DiffLineKind.Removed, 31, null, "old"));
            lines.Add(new(DiffLineKind.Added, null, 31, "new " + new string('y', 400)));
            for (var i = 32; i <= 71; i++) lines.Add(new(DiffLineKind.Context, i, i, $"unchanged after {i}"));
            var hunk = new DiffHunk("@@ -1,71 +1,71 @@", lines);
            var patch = string.Join("\n", new[] { hunk.Header }.Concat(lines.Select(line =>
                (line.Kind == DiffLineKind.Removed ? "-" : line.Kind == DiffLineKind.Added ? "+" : " ") + line.Text))) + "\n";
            // Full context navigates block by block instead of hunk by hunk.
            return new FileDiff(path, comparison, patch, false, [hunk], Options: new DiffOptions(FullContext: true));
        }
    }
}
