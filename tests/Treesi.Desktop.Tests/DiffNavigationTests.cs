using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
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

[TestFixture]
public sealed class DiffNavigationTests
{
    [AvaloniaTest]
    public async Task BlockNavigationWrapsAndKeepsItsPositionAcrossLayoutsAndThemes()
    {
        // Both hunks change a line, so each is one change block.
        var inspector = new Inspector { ChangeFirstLine = true };
        var themes = new ThemeController(Avalonia.Application.Current!, new Preferences());
        var window = new MainWindow(inspector, null, themes);
        try
        {
            window.Show(); await window.OpenRepositoryAsync("fixture");
            // Motion has its own test; here each jump lands at once.
            window.FindControl<CheckBox>("ReduceMotionToggle")!.IsChecked = true;
            using var initialFrame = window.CaptureRenderedFrame();
            Click(window, "NextBlockButton");
            window.FindControl<TextEditor>("DiffEditor")!.SelectedText.Test().Be("-old 1");
            Click(window, "NextBlockButton");
            window.FindControl<TextBlock>("BlockPosition")!.Text.Test().Be("Block 2 of 2");
            (window.FindControl<TextEditor>("DiffEditor")!.VerticalOffset > 0).Test().BeTrue();
            // Git's file header is gone; the second hunk opens with a quiet separator instead of its @@ header.
            window.FindControl<TextEditor>("DiffEditor")!.Text.Contains("@@", StringComparison.Ordinal).Test().BeFalse();
            SaveFrame(window, "diff-separator-dark-unified.png");
            window.FindControl<TabStrip>("DiffModeSelector")!.SelectedIndex = 1;
            Dispatcher.UIThread.RunJobs();
            using var frame = window.CaptureRenderedFrame();
            var before = window.FindControl<TextEditor>("BeforeEditor")!;
            var after = window.FindControl<TextEditor>("AfterEditor")!;
            // A block starts at its first changed row, on both sides.
            before.SelectedText.Test().Be("-before");
            after.SelectedText.Test().Be("+after");
            (after.VerticalOffset > 0).Test().BeTrue();
            themes.Apply(ThemeCatalog.Light); Dispatcher.UIThread.RunJobs();
            after.SelectedText.Test().Be("+after");
            SaveFrame(window, "diff-separator-light-split.png");
            Click(window, "NextBlockButton");
            window.FindControl<TextBlock>("BlockPosition")!.Text.Test().Be("Block 1 of 2");
            Click(window, "PreviousBlockButton");
            window.FindControl<TextBlock>("BlockPosition")!.Text.Test().Be("Block 2 of 2");
            inspector.Calls.Test().Be(1);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest, TestCase("light"), TestCase("dark")]
    public async Task ChangedLinesReadAsRemovedAndAddedAndTheRulerMovesTheCaretToTheirFirstRow(string theme)
    {
        var themes = new ThemeController(Avalonia.Application.Current!, new Preferences());
        var window = new MainWindow(new Inspector(), null, themes);
        try
        {
            themes.Apply(theme == "light" ? ThemeCatalog.Light : ThemeCatalog.Dark);
            window.Show(); await window.OpenRepositoryAsync("fixture");
            using (window.CaptureRenderedFrame()) { }
            var editor = window.FindControl<TextEditor>("DiffEditor")!;
            var ruler = window.FindControl<DiffOverviewRuler>("DiffEditorRuler")!;
            ruler.IsEffectivelyVisible.Test().BeTrue();
            // Rows 1-60 are context and row 61 the separator; the removed line is red and the added line green.
            ruler.Marks.SequenceEqual([new DiffOverviewMark(62, 1, DiffTone.Removed), new DiffOverviewMark(63, 1, DiffTone.Added)]).Test().BeTrue();
            // The ruler sits beside the editor's right edge instead of covering code, with a quiet tick.
            var rulerLeft = ruler.TranslatePoint(default, window)!.Value.X;
            var editorRight = editor.TranslatePoint(new Point(editor.Bounds.Width, 0), window)!.Value.X;
            (rulerLeft >= editorRight - .5).Test().BeTrue();
            (ruler.Bounds.Width <= 14).Test().BeTrue();
            HasColor(window, ruler, window.FindResource(window.ActualThemeVariant, "Diff.RemoveMarker")).Test().BeTrue();
            HasColor(window, ruler, window.FindResource(window.ActualThemeVariant, "Diff.AddMarker")).Test().BeTrue();
            SaveFrame(window, $"diff-ruler-{theme}-unified.png");

            // Choosing the mark moves the caret to the start of the block's first row and brings it into view.
            window.FindControl<CheckBox>("ReduceMotionToggle")!.IsChecked = true;
            editor.VerticalOffset.Test().Be(0);
            var point = MarkPoint(window, ruler, editor, 62);
            window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            editor.TextArea.Caret.Line.Test().Be(62); editor.TextArea.Caret.Column.Test().Be(1);
            (editor.VerticalOffset > 0).Test().BeTrue();
            using (window.CaptureRenderedFrame()) { }
            HasColor(window, editor, window.FindResource(window.ActualThemeVariant, "Diff.RemoveBackground")).Test().BeTrue();
            HasColor(window, editor, window.FindResource(window.ActualThemeVariant, "Diff.AddBackground")).Test().BeTrue();

            // Side by side: each side marks its own rows and the channel between them joins the block.
            window.FindControl<TabStrip>("DiffModeSelector")!.SelectedIndex = 1;
            Dispatcher.UIThread.RunJobs();
            using (window.CaptureRenderedFrame()) { }
            ruler.IsEffectivelyVisible.Test().BeFalse();
            var before = window.FindControl<DiffOverviewRuler>("BeforeEditorRuler")!;
            var after = window.FindControl<DiffOverviewRuler>("AfterEditorRuler")!;
            before.IsEffectivelyVisible.Test().BeTrue(); after.IsEffectivelyVisible.Test().BeTrue();
            before.Marks.SequenceEqual([new DiffOverviewMark(62, 1, DiffTone.Removed)]).Test().BeTrue();
            after.Marks.SequenceEqual([new DiffOverviewMark(62, 1, DiffTone.Added)]).Test().BeTrue();
            var gutter = window.FindControl<DiffConnectorGutter>("SplitGutter")!;
            gutter.IsEffectivelyVisible.Test().BeTrue();
            gutter.Split!.Blocks.Single().Test().Be(new DiffBlock(62, 1, 62, 1, DiffBlockKind.Modified));
            var beforeEditor = window.FindControl<TextEditor>("BeforeEditor")!; var afterEditor = window.FindControl<TextEditor>("AfterEditor")!;
            (gutter.TranslatePoint(default, window)!.Value.X >= beforeEditor.TranslatePoint(new Point(beforeEditor.Bounds.Width, 0), window)!.Value.X - .5).Test().BeTrue();
            (gutter.TranslatePoint(new Point(gutter.Bounds.Width, 0), window)!.Value.X <= afterEditor.TranslatePoint(default, window)!.Value.X + .5).Test().BeTrue();
            // The channel carries the line numbers, so neither editor keeps its own number margin.
            beforeEditor.TextArea.LeftMargins.Any(margin => margin.GetType().Name == "LineNumbers").Test().BeFalse();
            Click(window, "NextBlockButton"); Click(window, "NextBlockButton");
            Dispatcher.UIThread.RunJobs();
            using (window.CaptureRenderedFrame()) { }
            // The channel runs from the removed red on the left to the added green on the right.
            HasColor(window, gutter, window.FindResource(window.ActualThemeVariant, "Diff.RemoveBackground")).Test().BeTrue();
            HasColor(window, gutter, window.FindResource(window.ActualThemeVariant, "Diff.AddBackground")).Test().BeTrue();
            gutter.ColorScheme.Test().Be(DiffColorScheme.Classic);
            SaveFrame(window, $"diff-ruler-{theme}-split.png");
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task JumpsEaseIntoPlaceAndHighlightWhereTheyLandUnlessMotionIsReduced()
    {
        var window = new MainWindow(new Inspector(), null, new ThemeController(Avalonia.Application.Current!, new Preferences()));
        try
        {
            window.Show(); await window.OpenRepositoryAsync("fixture");
            using (window.CaptureRenderedFrame()) { }
            var editor = window.FindControl<TextEditor>("DiffEditor")!;
            var ruler = window.FindControl<DiffOverviewRuler>("DiffEditorRuler")!;
            var scroller = editor.FindDescendantOfType<ScrollViewer>()!;
            var path = new List<double>();
            scroller.PropertyChanged += (_, change) => { if (change.Property == ScrollViewer.OffsetProperty) path.Add(scroller.Offset.Y); };
            // Clicking just below the green tick of the replaced line still lands on its first row.
            var point = MarkPoint(window, ruler, editor, 63) + new Point(0, 4);
            window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left);
            // Nothing is highlighted while travelling; the highlight starts where the jump lands.
            window.UnifiedDiffDecoration.FlashStrength.Test().Be(0);
            await DiffMotion.Pending;
            Dispatcher.UIThread.RunJobs();
            window.UnifiedDiffDecoration.FlashStrength.Test().BePositive();
            await DiffMotion.Pending;
            // The scroll eases through several intermediate positions, the caret waits for it, and the highlight fades away.
            var landed = editor.VerticalOffset;
            (landed > 0).Test().BeTrue();
            (path.Count(offset => offset > 1 && offset < landed - 1) >= 3).Test().BeTrue();
            path.Zip(path.Skip(1)).All(step => step.Second >= step.First - .01).Test().BeTrue();
            editor.TextArea.Caret.Line.Test().Be(63); editor.TextArea.Caret.Column.Test().Be(1);
            window.UnifiedDiffDecoration.FlashStrength.Test().Be(0);

            window.FindControl<CheckBox>("ReduceMotionToggle")!.IsChecked = true;
            scroller.Offset = default;
            using (window.CaptureRenderedFrame()) { }
            editor.VerticalOffset.Test().Be(0);
            path.Clear();
            window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left);
            using (window.CaptureRenderedFrame()) { }
            // With reduced motion the jump is a single step and nothing flashes.
            (Math.Abs(editor.VerticalOffset - landed) < .5).Test().BeTrue();
            (path.Count == 1 && Math.Abs(path[0] - landed) < .5).Test().BeTrue();
            window.UnifiedDiffDecoration.FlashStrength.Test().Be(0);
        }
        finally { window.Close(); }
    }

    /// <summary>The window point at the middle of a row's tick on the ruler.</summary>
    private static Point MarkPoint(Window window, DiffOverviewRuler ruler, TextEditor editor, int row)
    {
        var view = editor.TextArea.TextView;
        var y = (view.GetVisualTopByDocumentLine(row) + view.DefaultLineHeight / 2) / Math.Max(view.DocumentHeight, view.Bounds.Height) * ruler.Bounds.Height;
        return ruler.TranslatePoint(new Point(ruler.Bounds.Width / 2, y), window)!.Value;
    }

    /// <summary>True when the rendered control contains a pixel close to the brush's colour.</summary>
    private static bool HasColor(Window window, Control region, object? resource)
    {
        var color = ((ISolidColorBrush)resource!).Color;
        using var frame = window.CaptureRenderedFrame(); using var pixels = frame!.Lock();
        var bgra = pixels.Format == Avalonia.Platform.PixelFormat.Bgra8888;
        var scaleX = frame.PixelSize.Width / window.ClientSize.Width; var scaleY = frame.PixelSize.Height / window.ClientSize.Height;
        var origin = region.TranslatePoint(default, window)!.Value;
        for (var y = (int)(origin.Y * scaleY); y < (int)((origin.Y + region.Bounds.Height) * scaleY); y++)
            for (var x = (int)(origin.X * scaleX); x < (int)((origin.X + region.Bounds.Width) * scaleX); x++)
            {
                var address = pixels.Address + y * pixels.RowBytes + x * 4;
                var first = System.Runtime.InteropServices.Marshal.ReadByte(address); var green = System.Runtime.InteropServices.Marshal.ReadByte(address + 1);
                var third = System.Runtime.InteropServices.Marshal.ReadByte(address + 2);
                var (red, blue) = bgra ? (third, first) : (first, third);
                if (Math.Abs(red - color.R) <= 6 && Math.Abs(green - color.G) <= 6 && Math.Abs(blue - color.B) <= 6) return true;
            }
        return false;
    }

    [AvaloniaTest]
    public async Task SplitScrollingStaysAlignedInBothDirections()
    {
        var window = new MainWindow(new Inspector(), null, new ThemeController(Avalonia.Application.Current!, new Preferences()));
        try
        {
            window.Show(); await window.OpenRepositoryAsync("fixture");
            window.FindControl<TabStrip>("DiffModeSelector")!.SelectedIndex = 1;
            Dispatcher.UIThread.RunJobs();
            using var frame = window.CaptureRenderedFrame();
            var before = window.FindControl<TextEditor>("BeforeEditor")!;
            var after = window.FindControl<TextEditor>("AfterEditor")!;
            var scroller = before.FindDescendantOfType<ScrollViewer>()!;
            scroller.Offset = scroller.Offset.WithY(350); Dispatcher.UIThread.RunJobs();
            (before.VerticalOffset > 0).Test().BeTrue();
            (Math.Abs(before.VerticalOffset - after.VerticalOffset) < 1).Test().BeTrue();
            var otherScroller = after.FindDescendantOfType<ScrollViewer>()!;
            otherScroller.Offset = otherScroller.Offset.WithY(80); Dispatcher.UIThread.RunJobs();
            (Math.Abs(before.VerticalOffset - after.VerticalOffset) < 1).Test().BeTrue();
            before.IsReadOnly.Test().BeTrue(); after.IsReadOnly.Test().BeTrue();
            before.Options.EnableHyperlinks.Test().BeFalse(); after.Options.EnableEmailHyperlinks.Test().BeFalse();
        }
        finally { window.Close(); }
    }

    private static void SaveFrame(Window window, string name)
    {
        using var frame = window.CaptureRenderedFrame();
        if (Environment.GetEnvironmentVariable("TREESI_RENDER_OUTPUT") is not { Length: > 0 } directory) return;
        Directory.CreateDirectory(directory);
        frame!.Save(Path.Combine(directory, name), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
    }

    private static void Click(Window window, string name) => window.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    [AvaloniaTest]
    public async Task MetadataOnlyChangesRemainVisibleInUnifiedMode()
    {
        var window = new MainWindow(new Inspector(), null, new ThemeController(Avalonia.Application.Current!, new Preferences()));
        try
        {
            window.Show(); await window.OpenRepositoryAsync("fixture");
            window.FindControl<TabStrip>("DiffModeSelector")!.SelectedIndex = 1;
            window.FindControl<ComboBox>("ComparisonSelector")!.SelectedIndex = 2;
            await window.PendingInspection;
            window.FindControl<Control>("SplitView")!.IsVisible.Test().BeFalse();
            window.FindControl<TextEditor>("DiffEditor")!.IsVisible.Test().BeTrue();
            window.FindControl<TextEditor>("DiffEditor")!.Text.Test().Contain("new mode 100755");
            window.FindControl<TabStrip>("DiffModeSelector")!.IsEnabled.Test().BeFalse();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest, TestCase("light"), TestCase("dark")]
    public async Task ComparisonsUseRedAndGreenAndOnlyConflictsUseBlockColours(string theme)
    {
        var themes = new ThemeController(Avalonia.Application.Current!, new Preferences());
        var window = new MainWindow(new MixedInspector(), null, themes);
        try
        {
            themes.Apply(theme == "light" ? ThemeCatalog.Light : ThemeCatalog.Dark);
            window.Show(); await window.OpenRepositoryAsync("fixture");
            window.FindControl<CheckBox>("ReduceMotionToggle")!.IsChecked = true;
            window.FindControl<TabStrip>("DiffModeSelector")!.SelectedIndex = 1;
            Dispatcher.UIThread.RunJobs();
            using (window.CaptureRenderedFrame()) { }
            var gutter = window.FindControl<DiffConnectorGutter>("SplitGutter")!;
            gutter.Split!.Blocks.Select(block => block.Kind).SequenceEqual([DiffBlockKind.Modified, DiffBlockKind.Added, DiffBlockKind.Deleted]).Test().BeTrue();
            var before = window.FindControl<TextEditor>("BeforeEditor")!; var after = window.FindControl<TextEditor>("AfterEditor")!;
            object? Resource(string key) => window.FindResource(window.ActualThemeVariant, key);
            // A comparison reads the traditional way: removed lines red on the left, added lines green on the right.
            HasColor(window, before, Resource("Diff.RemoveBackground")).Test().BeTrue();
            HasColor(window, after, Resource("Diff.AddBackground")).Test().BeTrue();
            foreach (var name in new[] { "BeforeEditorRuler", "AfterEditorRuler" })
                window.FindControl<DiffOverviewRuler>(name)!.Marks.All(mark => mark.Tone is DiffTone.Removed or DiffTone.Added).Test().BeTrue();
            // Where one side has no rows, a thin rule in the other side's colour marks the insertion point.
            HasColor(window, before, Resource("Diff.AddMarker")).Test().BeTrue();
            HasColor(window, after, Resource("Diff.RemoveMarker")).Test().BeTrue();
            HasColor(window, gutter, Resource("Diff.RemoveBackground")).Test().BeTrue();
            HasColor(window, gutter, Resource("Diff.AddBackground")).Test().BeTrue();
            SaveFrame(window, $"diff-classic-{theme}-split.png");

            // A conflict reads as blocks: replaced lines blue on both sides, new lines green, removed lines grey.
            window.ApplyDiffColorScheme(DiffColorScheme.Blocks);
            Dispatcher.UIThread.RunJobs();
            using (window.CaptureRenderedFrame()) { }
            HasColor(window, before, Resource("Diff.ModifiedBackground")).Test().BeTrue();
            HasColor(window, after, Resource("Diff.AddBackground")).Test().BeTrue();
            HasColor(window, before, Resource("Diff.DeletedBackground")).Test().BeTrue();
            // Where one side has no rows, a thin rule marks the insertion point.
            HasColor(window, before, Resource("Diff.AddMarker")).Test().BeTrue();
            HasColor(window, after, Resource("Diff.DeletedMarker")).Test().BeTrue();
            foreach (var key in new[] { "Diff.ModifiedBackground", "Diff.AddBackground", "Diff.DeletedBackground" })
                HasColor(window, gutter, Resource(key)).Test().BeTrue();
            SaveFrame(window, $"diff-blocks-{theme}-split.png");
            window.FindControl<TabStrip>("DiffModeSelector")!.SelectedIndex = 0;
            Dispatcher.UIThread.RunJobs();
            SaveFrame(window, $"diff-blocks-{theme}-unified.png");
        }
        finally { window.Close(); }
    }

    private sealed class MixedInspector : IInspectionService
    {
        public Task<RepositorySnapshot> InspectAsync(string path, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RepositorySnapshot("fixture", "sample.txt", [new FileChange("sample.txt", null, ".", "M")]));
        public Task<FileDiff> DiffAsync(string repository, string path, Comparison comparison, CancellationToken cancellationToken = default, DiffOptions? options = null)
        {
            DiffLine[] lines =
            [
                new(DiffLineKind.Context, 1, 1, "alpha"),
                new(DiffLineKind.Removed, 2, null, "beta"),
                new(DiffLineKind.Added, null, 2, "beta two"),
                new(DiffLineKind.Context, 3, 3, "gamma"),
                new(DiffLineKind.Added, null, 4, "delta"),
                new(DiffLineKind.Added, null, 5, "epsilon"),
                new(DiffLineKind.Context, 4, 6, "zeta"),
                new(DiffLineKind.Removed, 5, null, "eta"),
                new(DiffLineKind.Context, 6, 7, "theta"),
            ];
            var hunk = new DiffHunk("@@ -1,6 +1,7 @@", lines);
            var patch = hunk.Header + "\n" + string.Join("\n", lines.Select(line =>
                (line.Kind == DiffLineKind.Removed ? "-" : line.Kind == DiffLineKind.Added ? "+" : " ") + line.Text)) + "\n";
            return Task.FromResult(new FileDiff(path, comparison, patch, false, [hunk]));
        }
    }

    private sealed class Preferences : IThemePreferenceStore
    {
        public string? Load() => "dark";
        public bool Save(string themeId) => true;
    }

    private sealed class Inspector : IInspectionService
    {
        public int Calls { get; private set; }
        public bool ChangeFirstLine { get; init; }
        public Task<RepositorySnapshot> InspectAsync(string path, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RepositorySnapshot("fixture", "sample.txt", [new FileChange("sample.txt", null, ".", "M")]));
        public Task<FileDiff> DiffAsync(string repository, string path, Comparison comparison, CancellationToken cancellationToken = default, DiffOptions? options = null)
        {
            Calls++;
            if (comparison == Comparison.Head) return Task.FromResult(new FileDiff(path, comparison,
                "diff --git a/sample.txt b/sample.txt\nold mode 100644\nnew mode 100755\n", false, []));
            var context = Enumerable.Range(1, 60).Select(i => new DiffLine(DiffLineKind.Context, i, i, $"context {i}")).ToArray();
            if (ChangeFirstLine) context = [new(DiffLineKind.Removed, 1, null, "old 1"), new(DiffLineKind.Added, null, 1, "new 1"), .. context[1..]];
            var hunks = new[] { new DiffHunk("@@ -1,60 +1,60 @@", context),
                new DiffHunk("@@ -900 +900 @@", [new DiffLine(DiffLineKind.Removed, 900, null, "before"), new DiffLine(DiffLineKind.Added, null, 900, "after")]) };
            var patch = string.Join("\n", hunks.SelectMany(hunk => new[] { hunk.Header }.Concat(hunk.Lines.Select(line =>
                (line.Kind == DiffLineKind.Removed ? "-" : line.Kind == DiffLineKind.Added ? "+" : " ") + line.Text)))) + "\n";
            return Task.FromResult(new FileDiff(path, comparison, patch, false, hunks));
        }
    }
}
