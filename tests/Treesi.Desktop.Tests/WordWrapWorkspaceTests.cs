using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using AvaloniaEdit;
using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Application;
using Treesi.Desktop.Appearance;
using Treesi.Domain;

namespace Treesi.Desktop.Tests;

/// <summary>
/// The "Wrap lines" preference: one persisted choice, off by default, toggled from the comparison toolbar and applied to
/// every code viewer of the window. The fixture is the side-by-side alignment comparison (thirty unchanged lines, twelve
/// added, four unchanged, twelve deleted, thirty unchanged) with one long unchanged row and one long added row.
/// </summary>
[TestFixture]
public sealed class WordWrapWorkspaceTests
{
    private const string Failed = "Wrap preference changed for this session; it could not be saved.";
    // Left rows: 1-34 unchanged, 35-46 deleted, 47-76 unchanged. Right rows: 1-30 unchanged, 31-42 added, 43-76 unchanged.
    private const int DeletedLeft = 35, DeletedInsertionRight = 47;
    private static readonly string[] Viewers = ["DiffEditor", "BeforeEditor", "AfterEditor", "SearchPreviewCode", "SearchPreviewDiff"];

    [Test]
    public void WrapPreferenceRoundTripsAndRejectsOversizedOrInvalidData()
    {
        var directory = Path.Combine(Path.GetTempPath(), "treesi-reading-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "reading.json");
        var store = new JsonReadingPreferenceStore(path);
        try
        {
            store.LoadWordWrap().Test().BeFalse();
            store.SaveWordWrap(true).Test().BeTrue(); store.LoadWordWrap().Test().BeTrue();
            store.SaveWordWrap(false).Test().BeTrue(); store.LoadWordWrap().Test().BeFalse();
            File.WriteAllText(path, "invalid"); store.LoadWordWrap().Test().BeFalse();
            // Valid JSON that asks for wrapping, padded past the size limit: only the size rejects it.
            File.WriteAllText(path, """{"WordWrap":true}""" + new string(' ', 4097)); store.LoadWordWrap().Test().BeFalse();
            Directory.GetFiles(directory, "*.tmp").Length.Test().Be(0);
        }
        finally { File.Delete(path); Directory.Delete(directory); }
    }

    [AvaloniaTest]
    public async Task WrapLinesIsOffByDefault()
    {
        var window = await OpenAsync(null);
        try
        {
            window.FindControl<ToggleButton>("WrapLinesToggle")!.IsChecked.Test().Be(false);
            foreach (var name in Viewers) Editor(window, name).WordWrap.Test().BeFalse();
            foreach (var name in new[] { "BeforeEditor", "AfterEditor" })
                Editor(window, name).HorizontalScrollBarVisibility.ToString().Test().Be(nameof(ScrollBarVisibility.Visible));
            TextLines(Editor(window, "DiffEditor"), "long added").Test().Be(1);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task WrapLinesTogglePersistsAndAppliesToEveryViewer()
    {
        var store = new ReadingStore(false);
        var themes = new ThemeController(Avalonia.Application.Current!, new Preferences());
        var window = await OpenAsync(store, themes, width: 900, height: 560);
        try
        {
            var toggle = window.FindControl<ToggleButton>("WrapLinesToggle")!;
            ToolTip.GetTip(toggle).Test().Be("Wrap lines");
            Avalonia.Automation.AutomationProperties.GetName(toggle).Test().Be("Wrap lines");
            ClickToggle(window, toggle);
            store.Saved.ToArray().Test().BeSequenceEqualTo(new[] { true });
            toggle.IsChecked.Test().Be(true);
            foreach (var name in Viewers) Editor(window, name).WordWrap.Test().BeTrue();
            (TextLines(Editor(window, "DiffEditor"), "long added") >= 2).Test().BeTrue();
            SaveFrame(window, "wrap-unified-dark.png");
            themes.Apply(ThemeCatalog.Light); Settle(window);
            SaveFrame(window, "wrap-unified-light.png");
            ClickToggle(window, toggle);
            store.Saved.ToArray().Test().BeSequenceEqualTo(new[] { true, false });
            foreach (var name in Viewers) Editor(window, name).WordWrap.Test().BeFalse();
            TextLines(Editor(window, "DiffEditor"), "long added").Test().Be(1);
        }
        finally { window.Close(); }

        var restored = await OpenAsync(new ReadingStore(true));
        try
        {
            restored.FindControl<ToggleButton>("WrapLinesToggle")!.IsChecked.Test().Be(true);
            foreach (var name in Viewers) Editor(restored, name).WordWrap.Test().BeTrue();
            (TextLines(Editor(restored, "DiffEditor"), "long added") >= 2).Test().BeTrue();
        }
        finally { restored.Close(); }
    }

    [AvaloniaTest]
    public async Task WrapPreferenceThatCannotBeSavedStaysForTheSession()
    {
        var store = new ReadingStore(false, saves: false);
        var window = await OpenAsync(store);
        try
        {
            ClickToggle(window, window.FindControl<ToggleButton>("WrapLinesToggle")!);
            store.Saved.ToArray().Test().BeSequenceEqualTo(new[] { true });
            window.FindControl<TextBlock>("OperationStatus")!.Text.Test().Be(Failed);
            foreach (var name in Viewers) Editor(window, name).WordWrap.Test().BeTrue();
            (TextLines(Editor(window, "DiffEditor"), "long added") >= 2).Test().BeTrue();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task TogglingWrapInSplitKeepsBothSidesLevel()
    {
        var window = await OpenAsync(new ReadingStore(false));
        try
        {
            window.FindControl<TabStrip>("DiffModeSelector")!.SelectedIndex = 1;
            Settle(window);
            var before = Editor(window, "BeforeEditor"); var after = Editor(window, "AfterEditor");
            after.TextArea.Focus();
            Click(window, "NextBlockButton"); Settle(window);
            Click(window, "NextBlockButton"); Settle(window);
            window.FindControl<TextBlock>("BlockPosition")!.Text.Test().Be("Block 2 of 2");
            Near(Top(window, before, DeletedLeft), Top(window, after, DeletedInsertionRight), 1).Test().BeTrue();
            var toggle = window.FindControl<ToggleButton>("WrapLinesToggle")!;
            foreach (var wrap in new[] { true, false })
            {
                ClickToggle(window, toggle);
                for (var frame = 0; frame < 4; frame++) Settle(window);
                after.WordWrap.Test().Be(wrap); before.WordWrap.Test().Be(wrap);
                // The focused side keeps its row at the reading line; the other side follows it instead of anchoring itself.
                AtReadingLine(window, after, DeletedInsertionRight).Test().BeTrue();
                Near(Top(window, before, DeletedLeft), Top(window, after, DeletedInsertionRight), 1).Test().BeTrue();
            }
        }
        finally { window.Close(); }
    }

    internal static void ClickToggle(Window window, ToggleButton toggle)
    {
        Settle(window);
        toggle.IsEffectivelyVisible.Test().BeTrue();
        var point = toggle.TranslatePoint(new Point(toggle.Bounds.Width / 2, toggle.Bounds.Height / 2), window)!.Value;
        (point.X > 0 && point.X < window.ClientSize.Width && point.Y > 0 && point.Y < window.ClientSize.Height).Test().BeTrue();
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Settle(window);
    }

    /// <summary>The number of text rows the first document line containing <paramref name="text"/> is drawn in.</summary>
    internal static int TextLines(TextEditor editor, string text)
    {
        var line = editor.Document.Lines.First(line => editor.Document.GetText(line).Contains(text, StringComparison.Ordinal));
        return editor.TextArea.TextView.GetOrConstructVisualLine(line).TextLines.Count;
    }

    internal static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        using (window.CaptureRenderedFrame()) { }
        Dispatcher.UIThread.RunJobs();
    }

    private static ReadOnlyDiffEditor Editor(Window window, string name) => window.FindControl<ReadOnlyDiffEditor>(name)!;

    private static bool Near(double actual, double expected, double tolerance) => Math.Abs(actual - expected) <= tolerance;

    private static bool AtReadingLine(Window window, TextEditor editor, int row)
    {
        var view = editor.TextArea.TextView;
        var top = view.TranslatePoint(default, window)!.Value.Y;
        return Math.Abs(Top(window, editor, row) - top - view.Bounds.Height / 3) <= view.DefaultLineHeight;
    }

    private static double Top(Window window, TextEditor editor, int row)
    {
        var view = editor.TextArea.TextView;
        return view.TranslatePoint(new Point(0, view.GetVisualTopByDocumentLine(row) - view.VerticalOffset), window)!.Value.Y;
    }

    private static void Click(Window window, string name) => window.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void SaveFrame(Window window, string name)
    {
        using var frame = window.CaptureRenderedFrame();
        frame.Test().NotBeNull();
        if (Environment.GetEnvironmentVariable("TREESI_RENDER_OUTPUT") is not { Length: > 0 } directory) return;
        Directory.CreateDirectory(directory);
        frame!.Save(Path.Combine(directory, name), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
    }

    private static async Task<MainWindow> OpenAsync(ReadingStore? store, ThemeController? themes = null, double width = 1200, double height = 800)
    {
        var window = new MainWindow(new LongInspector(), null, themes ?? new ThemeController(Avalonia.Application.Current!, new Preferences()),
            readingPreferences: store)
        { Width = width, Height = height };
        window.Show(); await window.OpenRepositoryAsync("fixture");
        window.FindControl<CheckBox>("ReduceMotionToggle")!.IsChecked = true;
        Settle(window);
        return window;
    }

    private sealed class Preferences : IThemePreferenceStore
    {
        public string? Load() => "dark";
        public bool Save(string themeId) => true;
    }

    private sealed class LongInspector : IInspectionService
    {
        private static readonly string Words = string.Join(" ", Enumerable.Repeat("words that keep going", 24));

        public Task<RepositorySnapshot> InspectAsync(string path, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RepositorySnapshot("fixture", "sample.txt", [new FileChange("sample.txt", null, ".", "M")]));

        public Task<FileDiff> DiffAsync(string repository, string path, Comparison comparison, CancellationToken cancellationToken = default, DiffOptions? options = null)
        {
            var lines = new List<DiffLine>();
            for (var i = 1; i <= 30; i++) lines.Add(new(DiffLineKind.Context, i, i, i == 10 ? "long context " + Words : $"unchanged before {i}"));
            for (var i = 1; i <= 12; i++) lines.Add(new(DiffLineKind.Added, null, 30 + i, i == 5 ? "long added " + Words : $"added {i}"));
            for (var i = 1; i <= 4; i++) lines.Add(new(DiffLineKind.Context, 30 + i, 42 + i, $"between {i}"));
            for (var i = 1; i <= 12; i++) lines.Add(new(DiffLineKind.Removed, 34 + i, null, $"deleted {i}"));
            for (var i = 1; i <= 30; i++) lines.Add(new(DiffLineKind.Context, 46 + i, 46 + i, $"unchanged after {i}"));
            var hunk = new DiffHunk("@@ -1,76 +1,76 @@", lines);
            var patch = string.Join("\n", new[] { hunk.Header }.Concat(lines.Select(line =>
                (line.Kind == DiffLineKind.Removed ? "-" : line.Kind == DiffLineKind.Added ? "+" : " ") + line.Text))) + "\n";
            return Task.FromResult(new FileDiff(path, comparison, patch, false, [hunk], Options: new DiffOptions(FullContext: true)));
        }
    }
}

/// <summary>A wrap preference held in memory that records every save.</summary>
internal sealed class ReadingStore(bool initial, bool saves = true) : IReadingPreferenceStore
{
    public List<bool> Saved { get; } = [];
    public bool LoadWordWrap() => initial;
    public bool SaveWordWrap(bool wrap) { Saved.Add(wrap); return saves; }
}
