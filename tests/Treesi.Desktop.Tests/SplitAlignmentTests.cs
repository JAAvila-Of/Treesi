using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Interactivity;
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
/// Side-by-side alignment and motion with blocks of different heights: thirty unchanged lines, twelve added lines,
/// four unchanged lines, twelve deleted lines and thirty unchanged lines, shown with full context.
/// </summary>
[TestFixture]
public sealed class SplitAlignmentTests
{
    // Left rows: 1-34 unchanged, 35-46 deleted, 47-76 unchanged. Right rows: 1-30 unchanged, 31-42 added, 43-76 unchanged.
    private const int AddedRight = 31, AddedInsertionLeft = 31, DeletedLeft = 35, DeletedInsertionRight = 47;

    [AvaloniaTest]
    public async Task NavigatingToABlockLinesItUpAtTheSameHeightOnBothSides()
    {
        var window = await OpenSplitAsync(reduceMotion: true);
        try
        {
            var (before, after) = Editors(window);
            Click(window, "NextBlockButton");
            Settle(window);
            Near(Top(window, before, AddedInsertionLeft), Top(window, after, AddedRight), 1).Test().BeTrue();
            AtReadingLine(window, after, AddedRight).Test().BeTrue();
            Click(window, "NextBlockButton");
            Settle(window);
            // The added block above is twelve rows taller on the right; the destination must still line up,
            // at the reading line a third of the way down, without either side being pulled away from it.
            Near(Top(window, before, DeletedLeft), Top(window, after, DeletedInsertionRight), 1).Test().BeTrue();
            AtReadingLine(window, after, DeletedInsertionRight).Test().BeTrue();
            AtReadingLine(window, before, DeletedLeft).Test().BeTrue();
            before.SelectedText.Test().Be("-deleted 1");
            after.SelectedText.Test().Be(" unchanged after 1");
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task ScrollingOneSideNeverPullsItselfBack()
    {
        var window = await OpenSplitAsync(reduceMotion: true);
        try
        {
            var (before, after) = Editors(window);
            var scroller = after.FindDescendantOfType<ScrollViewer>()!;
            // Stop with the reading line inside the added block, where the left side has no rows to follow line by line.
            var wanted = after.TextArea.TextView.GetVisualTopByDocumentLine(AddedRight + 5) - scroller.Viewport.Height / 3;
            scroller.Offset = scroller.Offset.WithY(wanted);
            for (var frame = 0; frame < 4; frame++) Settle(window);
            Near(scroller.Offset.Y, wanted, .5).Test().BeTrue();
            // The left side waits at the insertion point, level with the block's place on the right.
            Near(Top(window, before, AddedInsertionLeft), Top(window, after, AddedRight + 5), 1 + after.TextArea.TextView.DefaultLineHeight * 5).Test().BeTrue();
            var left = before.FindDescendantOfType<ScrollViewer>()!.Offset.Y;
            for (var frame = 0; frame < 4; frame++) Settle(window);
            Near(before.FindDescendantOfType<ScrollViewer>()!.Offset.Y, left, .5).Test().BeTrue();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task AnimatedNavigationMovesBothSidesSmoothlyAndOnlyTheLastJumpLands()
    {
        var window = await OpenSplitAsync(reduceMotion: false);
        try
        {
            var (before, after) = Editors(window);
            var left = Track(before, out var leftTimes); var right = Track(after, out var rightTimes);
            // Two quick presses: the first jump is replaced, so only the second may select or highlight anything.
            Click(window, "NextBlockButton"); Click(window, "NextBlockButton");
            await SettleMotionAsync(window);
            window.FindControl<TextBlock>("BlockPosition")!.Text.Test().Be("Block 2 of 2");
            before.SelectedText.Test().Be("-deleted 1");
            after.SelectedText.Test().Be(" unchanged after 1");
            Near(Top(window, before, DeletedLeft), Top(window, after, DeletedInsertionRight), 1).Test().BeTrue();
            foreach (var (path, times) in new[] { (left, leftTimes), (right, rightTimes) })
            {
                // Each side travels forward, never snapping back.
                Steady(path).Test().BeTrue();
                var distance = path[^1] - path[0];
                (distance > 0).Test().BeTrue();
                // An eased scroll lands no sooner than its shortest duration after the press; an instant jump lands within it.
                (times[^1] - times[0] >= ShortestTravel).Test().BeTrue();
                // The motion follows the wall clock, so how many frames show it depends on the host. A host that kept every
                // frame shows several on the way; one that dropped frames (a slow runner) still shows the scroll mid-way.
                var steps = path.Zip(path.Skip(1)).Select((step, index) => (Jump: step.Second - step.First, Gap: times[index + 1] - times[index])).ToArray();
                var midway = path.Count(offset => offset > path[0] + 1 && offset < path[^1] - 1);
                (midway >= (steps.Any(step => step.Gap >= DroppedFrame) ? 1 : 3)).Test().BeTrue();
                // Only a step that arrived after a dropped frame may be large; a leap between normal frames is a real defect.
                steps.All(step => step.Jump <= distance * .6 || step.Gap >= DroppedFrame).Test().BeTrue();
            }
        }
        finally { window.Close(); }
    }

    // A sample that took this long to arrive missed at least one frame at 25 per second, the slowest rate motion still reads
    // as smooth. In Stopwatch ticks, as Track records them.
    private static readonly long DroppedFrame = Stopwatch.Frequency / 25;

    // The shortest eased scroll less one dropped frame, for the render clock's granularity.
    private static readonly long ShortestTravel = (long)(DiffMotion.ShortestScroll.TotalSeconds * Stopwatch.Frequency) - DroppedFrame;

    private static bool Near(double actual, double expected, double tolerance) => Math.Abs(actual - expected) <= tolerance;

    /// <summary>True when a row sits at the reading line, a third of the way down the editor.</summary>
    private static bool AtReadingLine(Window window, TextEditor editor, int row)
    {
        var view = editor.TextArea.TextView;
        var top = view.TranslatePoint(default, window)!.Value.Y;
        return Math.Abs(Top(window, editor, row) - top - view.Bounds.Height / 3) <= view.DefaultLineHeight;
    }

    private static bool Steady(List<double> path) => path.Zip(path.Skip(1)).All(step => step.Second >= step.First - .5);

    private static List<double> Track(TextEditor editor, out List<long> times)
    {
        var scroller = editor.FindDescendantOfType<ScrollViewer>()!;
        var path = new List<double> { scroller.Offset.Y };
        var stamps = times = [Stopwatch.GetTimestamp()];
        scroller.PropertyChanged += (_, change) =>
        {
            if (change.Property != ScrollViewer.OffsetProperty) return;
            path.Add(scroller.Offset.Y); stamps.Add(Stopwatch.GetTimestamp());
        };
        return path;
    }

    private static async Task SettleMotionAsync(Window window)
    {
        for (var round = 0; round < 10; round++)
        {
            var pending = DiffMotion.Pending;
            await pending;
            Settle(window);
            if (ReferenceEquals(pending, DiffMotion.Pending)) return;
        }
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

    private static async Task<MainWindow> OpenSplitAsync(bool reduceMotion)
    {
        var window = new MainWindow(new TallInspector(), null, new ThemeController(Avalonia.Application.Current!, new Preferences()));
        window.Show(); await window.OpenRepositoryAsync("fixture");
        window.FindControl<CheckBox>("ReduceMotionToggle")!.IsChecked = reduceMotion;
        window.FindControl<TabStrip>("DiffModeSelector")!.SelectedIndex = 1;
        Settle(window);
        return window;
    }

    private static void Click(Window window, string name) => window.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private sealed class Preferences : IThemePreferenceStore
    {
        public string? Load() => "dark";
        public bool Save(string themeId) => true;
    }

    private sealed class TallInspector : IInspectionService
    {
        public Task<RepositorySnapshot> InspectAsync(string path, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RepositorySnapshot("fixture", "sample.txt", [new FileChange("sample.txt", null, ".", "M")]));

        public Task<FileDiff> DiffAsync(string repository, string path, Comparison comparison, CancellationToken cancellationToken = default, DiffOptions? options = null)
        {
            var lines = new List<DiffLine>();
            for (var i = 1; i <= 30; i++) lines.Add(new(DiffLineKind.Context, i, i, $"unchanged before {i}"));
            for (var i = 1; i <= 12; i++) lines.Add(new(DiffLineKind.Added, null, 30 + i, $"added {i}"));
            for (var i = 1; i <= 4; i++) lines.Add(new(DiffLineKind.Context, 30 + i, 42 + i, $"between {i}"));
            for (var i = 1; i <= 12; i++) lines.Add(new(DiffLineKind.Removed, 34 + i, null, $"deleted {i}"));
            for (var i = 1; i <= 30; i++) lines.Add(new(DiffLineKind.Context, 46 + i, 46 + i, $"unchanged after {i}"));
            var hunk = new DiffHunk("@@ -1,76 +1,76 @@", lines);
            var patch = string.Join("\n", new[] { hunk.Header }.Concat(lines.Select(line =>
                (line.Kind == DiffLineKind.Removed ? "-" : line.Kind == DiffLineKind.Added ? "+" : " ") + line.Text))) + "\n";
            // Full context navigates block by block instead of hunk by hunk.
            return Task.FromResult(new FileDiff(path, comparison, patch, false, [hunk], Options: new DiffOptions(FullContext: true)));
        }
    }
}
