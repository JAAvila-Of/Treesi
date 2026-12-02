using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;
using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Application;
using Treesi.Desktop.Appearance;
using Treesi.Domain;

namespace Treesi.Desktop.Tests;

[TestFixture]
public sealed class RepositoryFilesWorkspaceTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "file-browser");
    private static readonly string Id = new('a', 40);
    private static readonly string OlderId = new('b', 40);

    [AvaloniaTest, TestCase("light"), TestCase("dark")]
    public async Task FoldersLoadOnExpansionAndCodeHistoryAndBlameUseTheSameFile(string theme)
    {
        var reader = new Reader();
        var window = new MainWindow(reader, null, new ThemeController(Avalonia.Application.Current!, new Preferences(theme)),
            revisions: reader, history: reader, repositoryFiles: reader)
        { Width = 900, Height = 560 };
        try
        {
            window.Show();
            await window.OpenRepositoryAsync(Root);
            var host = window.FindControl<ContentControl>("RepositoryFilesHost")!;
            host.Content.Test().BeNull();
            window.FindControl<Button>("BrowseFilesViewButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await window.PendingInspection;
            var surface = (RepositoryFilesView)host.Content!;
            surface.IsVisible.Test().BeTrue();
            window.FindControl<Control>("WorkspaceFrame")!.IsVisible.Test().BeFalse();
            var tree = surface.FindControl<TreeView>("RepositoryFileTree")!;
            reader.Directories.Count.Test().Be(1);
            var branch = surface.FindControl<SearchablePicker>("FilesRevision")!;
            Choose(window, branch, "develop");
            await surface.Pending;
            reader.Revision.Test().Be("refs/heads/develop");
            var folder = (RepositoryFileNode)tree.Items[0]!;
            folder.IsDirectory.Test().BeTrue();
            using (window.CaptureRenderedFrame()) { }
            var toggle = tree.TreeContainerFromItem(folder)!;
            ((TreeViewItem)toggle).IsExpanded = true;
            await surface.Pending;
            reader.Directories.Last().Test().Be("src");
            tree.SelectedItem = folder.Children.Single();
            var code = surface.FindControl<TextEditor>("RepositoryFileCode")!;
            code.Text.Contains("line 101", StringComparison.Ordinal).Test().BeTrue();
            var offset = code.Text.IndexOf("line 1", StringComparison.Ordinal);
            code.Select(offset, "line 1".Length);
            await surface.Pending;
            code.SelectedText.Test().Be("line 1");
            code.IsReadOnly.Test().BeTrue();
            AssertSyntaxColors(window, code);
            surface.FindControl<TextBox>("RepositoryFileSearch")!.Text = "line 101";
            surface.FindControl<Button>("FindRepositoryFileText")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            code.SelectedText.Test().Be("line 101");

            var modes = surface.FindControl<TabStrip>("RepositoryFileModes")!;
            modes.SelectedIndex = 1;
            await surface.Pending;
            var patch = surface.FindControl<TextEditor>("RepositoryFilePatch")!;
            patch.Text.Test().Be("file patch");
            reader.HistoryPath.Test().Be("src/example.ts");
            var commitPicker = window.FindControl<SearchablePicker>("FileHistoryCommitPicker")!;
            commitPicker.IsEffectivelyVisible.Test().BeTrue();
            Choose(window, commitPicker, "older");
            await surface.Pending;
            reader.PatchCommit.Test().Be(OlderId);

            modes.SelectedIndex = 2;
            await surface.Pending;
            var blame = surface.FindControl<TextEditor>("RepositoryFileBlame")!;
            blame.Document.LineCount.Test().Be(341);
            blame.IsReadOnly.Test().BeTrue();
            commitPicker.IsEffectivelyVisible.Test().BeFalse();
            using (window.CaptureRenderedFrame()) { }
            AssertSyntaxColors(window, blame);
            blame.TextArea.TextView.VisualLines[0].Height.Test().BeLessThan(25d);
            await CheckBlameAttributionAsync(window, surface, blame);
            surface.FindControl<Button>("NextFilePage")!.IsVisible.Test().BeFalse();
            reader.BlameStarts.SequenceEqual([1]).Test().BeTrue();
            blame.ScrollToLine(228);
            using (window.CaptureRenderedFrame()) { }
            for (var attempt = 0; attempt < 60 && !reader.BlameStarts.Contains(201); attempt++)
            {
                await Task.Delay(20);
                Dispatcher.UIThread.RunJobs();
            }
            reader.BlameStarts.Contains(201).Test().BeTrue();
            reader.BlameStarts.Contains(101).Test().BeFalse();
            blame.Document.LineCount.Test().Be(341);
            blame.Text.Contains("line 341", StringComparison.Ordinal).Test().BeTrue();
            blame.TextArea.Caret.Line = 228;
            reader.BlamePath.Test().Be("src/example.ts");
            reader.CodeReads.Test().Be(1);
            surface.FindControl<Button>("InspectBlamedCommit")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await surface.Pending;
            modes.SelectedIndex.Test().Be(1);
            patch.Text.Test().Be("file patch");
            await window.OpenRepositoryAsync(Root + "-other");
            host.IsVisible.Test().BeFalse();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task HistoryDiffSharesTextMateAcrossLayoutsAndReloadsOnlyForContext()
    {
        var rejectFull = false;
        var reader = new Reader
        {
            PatchFactory = (path, options) =>
            {
                if (options.FullContext && rejectFull)
                    return new FileDiff(path, Comparison.Revisions, new string('x', TextPreview.CharacterLimit + 1), false, [], Options: options);
                const string oldText = "const value = `old`;";
                const string newText = "const value = `count: ${42}`;";
                var header = options.FullContext ? "@@ -1,2 +1,2 @@" : "@@ -2 +2 @@";
                var lines = new List<DiffLine>();
                var patch = header + "\n";
                if (options.FullContext)
                {
                    lines.Add(new(DiffLineKind.Context, 1, 1, "// before context"));
                    patch += " // before context\n";
                }
                lines.Add(new(DiffLineKind.Removed, 2, null, oldText));
                lines.Add(new(DiffLineKind.Added, null, 2, newText));
                return new FileDiff(path, Comparison.Revisions, patch + "-" + oldText + "\n+" + newText + "\n", false, [new(header, lines)], Options: options);
            },
        };
        var window = new MainWindow(reader, null, new ThemeController(Avalonia.Application.Current!, new Preferences("dark")),
            revisions: reader, history: reader, repositoryFiles: reader)
        { Width = 900, Height = 560 };
        try
        {
            window.Show();
            await window.OpenRepositoryAsync(Root);
            window.FindControl<Button>("BrowseFilesViewButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await window.PendingInspection;
            var surface = (RepositoryFilesView)window.FindControl<ContentControl>("RepositoryFilesHost")!.Content!;
            var tree = surface.FindControl<TreeView>("RepositoryFileTree")!;
            var folder = (RepositoryFileNode)tree.Items[0]!;
            using (window.CaptureRenderedFrame()) { }
            ((TreeViewItem)tree.TreeContainerFromItem(folder)!).IsExpanded = true;
            await surface.Pending;
            tree.SelectedItem = folder.Children.Single();
            await surface.Pending;
            surface.FindControl<TabStrip>("RepositoryFileModes")!.SelectedIndex = 1;
            await surface.Pending;
            var history = surface.FindControl<TextEditor>("RepositoryFilePatch")!;
            history.Select(history.Text.IndexOf("42", StringComparison.Ordinal), 2);
            await surface.PendingHistorySyntax;
            history.SelectedText.Test().Be("42");
            AssertEditorColor(window, history, CodeTokenKind.Number);
            // The overview ruler beside the history change marks its removed and added lines.
            var ruler = surface.FindControl<DiffOverviewRuler>("RepositoryFilePatchRuler")!;
            ruler.IsEffectivelyVisible.Test().BeTrue();
            ruler.Marks.SequenceEqual([new DiffOverviewMark(2, 1, DiffTone.Removed), new DiffOverviewMark(3, 1, DiffTone.Added)]).Test().BeTrue();

            var layout = surface.FindControl<TabStrip>("HistoryDiffLayout")!;
            var readCount = reader.PatchReads;
            layout.SelectedIndex = 1;
            reader.PatchReads.Test().Be(readCount);
            var before = surface.FindControl<TextEditor>("HistoryBeforeEditor")!;
            var after = surface.FindControl<TextEditor>("HistoryAfterEditor")!;
            before.Text.Contains("old", StringComparison.Ordinal).Test().BeTrue();
            ruler.IsEffectivelyVisible.Test().BeFalse();
            surface.FindControl<DiffOverviewRuler>("HistoryBeforeEditorRuler")!.Marks.SequenceEqual([new DiffOverviewMark(2, 1, DiffTone.Removed)]).Test().BeTrue();
            surface.FindControl<DiffOverviewRuler>("HistoryAfterEditorRuler")!.Marks.SequenceEqual([new DiffOverviewMark(2, 1, DiffTone.Added)]).Test().BeTrue();
            surface.FindControl<DiffConnectorGutter>("HistoryGutter")!.Split!.Blocks.Single().Kind.Test().Be(DiffBlockKind.Modified);
            after.Text.Contains("count", StringComparison.Ordinal).Test().BeTrue();
            AssertEditorColor(window, after, CodeTokenKind.Number);

            var full = surface.FindControl<CheckBox>("HistoryFullContext")!;
            async Task SwitchContext(bool value)
            {
                full.IsChecked = value;
                full.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await surface.Pending;
            }
            await SwitchContext(true);
            reader.LastPatchOptions!.FullContext.Test().BeTrue();
            reader.PatchReads.Test().Be(readCount + 1);
            after.Text.Contains("before context", StringComparison.Ordinal).Test().BeTrue();
            layout.SelectedIndex.Test().Be(1);
            await SwitchContext(false);
            reader.LastPatchOptions!.FullContext.Test().BeFalse();
            after.Text.Contains("before context", StringComparison.Ordinal).Test().BeFalse();
            rejectFull = true;
            var retained = after.Text;
            await SwitchContext(true);
            full.IsChecked.Test().Be(false);
            after.Text.Test().Be(retained);
            surface.FindControl<TextBlock>("RepositoryFileStatus")!.Text!.Contains("Previous comparison retained", StringComparison.Ordinal).Test().BeTrue();
        }
        finally { window.Close(); }
    }

    private static void AssertEditorColor(Window window, TextEditor editor, CodeTokenKind kind)
    {
        using var frame = window.CaptureRenderedFrame();
        var expected = ((ISolidColorBrush)window.FindResource(window.ActualThemeVariant, $"Code.{kind}")!).Color;
        editor.TextArea.TextView.VisualLines.SelectMany(line => line.Elements)
            .Any(element => (element.TextRunProperties.ForegroundBrush as ISolidColorBrush)?.Color == expected).Test().BeTrue();
    }

    private static void AssertSyntaxColors(Window window, TextEditor editor)
    {
        using var frame = window.CaptureRenderedFrame();
        var elements = editor.TextArea.TextView.VisualLines.SelectMany(line => line.Elements).ToArray();
        foreach (var kind in new[] { CodeTokenKind.Keyword, CodeTokenKind.Variable, CodeTokenKind.String })
        {
            var expected = ((ISolidColorBrush)window.FindResource(window.ActualThemeVariant, $"Code.{kind}")!).Color;
            elements.Any(element => (element.TextRunProperties.ForegroundBrush as ISolidColorBrush)?.Color == expected).Test().BeTrue();
        }
    }

    private static async Task CheckBlameAttributionAsync(Window window, RepositoryFilesView surface, TextEditor editor)
    {
        var margin = editor.TextArea.LeftMargins.OfType<Control>().Single();
        var view = editor.TextArea.TextView;
        var popup = surface.FindControl<Popup>("BlameTooltipPopup")!;
        var text = surface.FindControl<TextBlock>("BlameTooltipText")!;
        void HoverLine(int line, double x = 90)
        {
            var visual = view.VisualLines.Single(row => row.FirstDocumentLine.LineNumber == line);
            var y = visual.VisualTop - view.VerticalOffset + visual.Height / 2;
            window.MouseMove(margin.TranslatePoint(new Point(x, y), window)!.Value);
        }

        HoverLine(3);
        text.Text!.Contains("A long author name for the second commit", StringComparison.Ordinal).Test().BeTrue();
        for (var attempt = 0; attempt < 50 && !popup.IsOpen; attempt++) await Task.Delay(20);
        popup.IsOpen.Test().BeTrue();
        editor.TextArea.Caret.Line.Test().Be(1);
        text.Foreground = Avalonia.Media.Brushes.Magenta;
        Dispatcher.UIThread.RunJobs();
        var previousInk = VisualAlignmentTests.InkBounds(window, text);
        var previousPosition = popup.Child!.TranslatePoint(default, window)!.Value;
        var tip = text.Text;
        HoverLine(4, x: 112);
        Dispatcher.UIThread.RunJobs();
        using (window.CaptureRenderedFrame()) { }
        popup.IsOpen.Test().BeTrue();
        text.Text.Test().Be(tip);
        var currentPosition = popup.Child!.TranslatePoint(default, window)!.Value;
        currentPosition.Y.Test().BeGreaterThan(previousPosition.Y + 5);
        currentPosition.X.Test().BeGreaterThan(previousPosition.X + 5);
        var currentInk = VisualAlignmentTests.InkBounds(window, text);
        currentInk.Y.Test().BeGreaterThan(previousInk.Y + 5);
        currentInk.X.Test().BeGreaterThan(previousInk.X + 5);
        HoverLine(1);
        text.Text!.Contains(Id, StringComparison.Ordinal).Test().BeTrue();
        var numberPoint = margin.TranslatePoint(new Point(margin.Bounds.Width - 10, 8), window)!.Value;
        window.MouseMove(numberPoint);
        text.Text.Test().BeNull();
        popup.IsOpen.Test().BeFalse();

        var grip = surface.FindControl<Border>("BlameAttributionGrip")!;
        var point = grip.TranslatePoint(new Point(grip.Bounds.Width / 2, grip.Bounds.Height / 2), window)!.Value;
        var width = margin.Bounds.Width;
        var codeWidth = view.Bounds.Width;
        window.MouseDown(point, MouseButton.Left);
        window.MouseMove(point + new Vector(64, 0));
        window.MouseUp(point + new Vector(64, 0), MouseButton.Left);
        using (window.CaptureRenderedFrame()) { }
        Math.Abs(margin.Bounds.Width - width - 64).Test().BeLessThanOrEqualTo(1d);
        Math.Abs(codeWidth - view.Bounds.Width - 64).Test().BeLessThanOrEqualTo(1d);
        editor.TextArea.Caret.Line.Test().Be(1);
        grip.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Home });
        using (window.CaptureRenderedFrame()) { }
        Math.Abs(margin.Bounds.Width - width).Test().BeLessThanOrEqualTo(1d);
    }

    [AvaloniaTest, TestCase("light"), TestCase("dark")]
    public async Task FilesShowsTheViewedBranchAsReadOnlyAndTheCheckedOutBranch(string theme)
    {
        var reader = new Reader();
        var window = new MainWindow(reader, null, new ThemeController(Avalonia.Application.Current!, new Preferences(theme)),
            revisions: reader, history: reader, repositoryFiles: reader)
        { Width = 900, Height = 560 };
        try
        {
            window.Show();
            await window.OpenRepositoryAsync(Root);
            window.FindControl<Button>("BrowseFilesViewButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await window.PendingInspection;
            var surface = (RepositoryFilesView)window.FindControl<ContentControl>("RepositoryFilesHost")!.Content!;
            await surface.Pending;
            var checkedOut = surface.FindControl<TextBlock>("FilesCheckedOut")!;
            // Viewing the checked-out branch needs no note.
            checkedOut.Text.Test().BeNull();
            checkedOut.IsVisible.Test().BeFalse();
            var branch = surface.FindControl<SearchablePicker>("FilesRevision")!;
            Avalonia.Automation.AutomationProperties.GetName(branch).Test().Be("Viewed branch (read-only)");
            Choose(window, branch, "develop");
            await surface.Pending;
            checkedOut.Text.Test().Be("Checked out: main · Viewing does not change the folder");
            checkedOut.IsVisible.Test().BeTrue();
            Dispatcher.UIThread.RunJobs();
            using var frame = window.CaptureRenderedFrame();
            if (Environment.GetEnvironmentVariable("TREESI_RENDER_OUTPUT") is { Length: > 0 } output)
            {
                Directory.CreateDirectory(output);
                frame!.Save(Path.Combine(output, "files-viewing-" + theme + ".png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaTest, TestCase("light"), TestCase("dark")]
    public async Task SearchFindsFilesInFoldersThatWereNeverExpandedAndOpensThem(string theme)
    {
        var reader = new Reader();
        var window = new MainWindow(reader, null, new ThemeController(Avalonia.Application.Current!, new Preferences(theme)),
            revisions: reader, history: reader, repositoryFiles: reader)
        { Width = 900, Height = 560 };
        try
        {
            window.Show();
            await window.OpenRepositoryAsync(Root);
            window.FindControl<Button>("BrowseFilesViewButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await window.PendingInspection;
            var surface = (RepositoryFilesView)window.FindControl<ContentControl>("RepositoryFilesHost")!.Content!;
            await surface.Pending;
            var filter = surface.FindControl<TextBox>("RepositoryFileFilter")!;
            var matches = surface.FindControl<ListBox>("RepositoryFileMatches")!;
            var tree = surface.FindControl<TreeView>("RepositoryFileTree")!;

            filter.Text = "EXAMPLE";
            await surface.Pending;
            tree.IsVisible.Test().BeFalse();
            matches.IsVisible.Test().BeTrue();
            matches.Items.Cast<RepositoryFileMatch>().Single().Path.Test().Be("src/example.ts");
            matches.Items.Cast<RepositoryFileMatch>().Single().Directory.Test().Be("src");
            // The search listed the whole tree once (root and src), without expanding folders in the view.
            reader.Directories.Count.Test().Be(3);
            filter.Text = "src ts";
            await surface.Pending;
            matches.Items.Count.Test().Be(1);
            reader.Directories.Count.Test().Be(3);

            matches.SelectedIndex = 0;
            await surface.Pending;
            surface.FindControl<TextBlock>("RepositoryFilePath")!.Text.Test().Be("src/example.ts");
            surface.FindControl<TextEditor>("RepositoryFileCode")!.Text.Contains("line 101", StringComparison.Ordinal).Test().BeTrue();
            using (window.CaptureRenderedFrame()) { }
            SaveFiles(window, "files-search-" + theme + ".png");

            filter.Text = "missing";
            await surface.Pending;
            matches.Items.Count.Test().Be(0);
            surface.FindControl<TextBlock>("RepositoryFileMatchesNotice")!.Text.Test().Be("No files match “missing”.");
            filter.Focus();
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.None, null);
            window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.None, null);
            await surface.Pending;
            filter.Text.Test().Be("");
            tree.IsVisible.Test().BeTrue();
            matches.IsVisible.Test().BeFalse();
        }
        finally { window.Close(); }
    }

    [Test]
    public void SearchRanksNamesBeforeFoldersAndLimitsResults()
    {
        RepositoryEntry File(string path) => new(path, path[(path.LastIndexOf('/') + 1)..], RepositoryEntryKind.File);
        var files = new[] { File("app/view/readme.md"), File("view.cs"), File("docs/preview.txt"), File("src/view.cs") };

        var (matches, total) = RepositoryFilesView.MatchFiles(files, "view", 3);

        total.Test().Be(4);
        string.Join(" ", matches.Select(match => match.Path)).Test().Be("view.cs src/view.cs docs/preview.txt");
    }

    [AvaloniaTest]
    public async Task TheViewedBranchGlyphIsCentredOnTheBranchSelector()
    {
        var reader = new Reader();
        var window = new MainWindow(reader, null, new ThemeController(Avalonia.Application.Current!, new Preferences("dark")),
            revisions: reader, history: reader, repositoryFiles: reader)
        { Width = 900, Height = 560 };
        try
        {
            window.Show();
            await window.OpenRepositoryAsync(Root);
            window.FindControl<Button>("BrowseFilesViewButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await window.PendingInspection;
            var surface = (RepositoryFilesView)window.FindControl<ContentControl>("RepositoryFilesHost")!.Content!;
            await surface.Pending;
            using (window.CaptureRenderedFrame()) { }
            var glyph = surface.FindControl<Avalonia.Controls.Shapes.Path>("FilesRevisionGlyph")!;
            var picker = surface.FindControl<Control>("FilesRevision")!;
            // Compare the drawn eye, not its layout box: a wide glyph can sit at the top of a square box.
            var ink = glyph.TranslatePoint(new Point(0, glyph.RenderedGeometry!.Bounds.Center.Y), window)!.Value.Y;
            var middle = picker.TranslatePoint(new Point(0, picker.Bounds.Height / 2), window)!.Value.Y;
            Math.Abs(ink - middle).Test().BeLessThanOrEqualTo(0.75);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task FilesFollowsTheWrapPreferenceFromItsToolbar()
    {
        var reader = new Reader();
        var store = new ReadingStore(true);
        var window = new MainWindow(reader, null, new ThemeController(Avalonia.Application.Current!, new Preferences("dark")),
            revisions: reader, history: reader, repositoryFiles: reader, readingPreferences: store)
        { Width = 900, Height = 560 };
        try
        {
            window.Show();
            await window.OpenRepositoryAsync(Root);
            window.FindControl<Button>("BrowseFilesViewButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await window.PendingInspection;
            var surface = (RepositoryFilesView)window.FindControl<ContentControl>("RepositoryFilesHost")!.Content!;
            await surface.Pending;
            var editors = new[] { "RepositoryFileCode", "RepositoryFilePatch", "RepositoryFileBlame", "HistoryBeforeEditor", "HistoryAfterEditor" }
                .Select(name => surface.FindControl<ReadOnlyDiffEditor>(name)!).ToArray();
            var toggle = surface.FindControl<ToggleButton>("FilesWrapLinesToggle")!;
            toggle.IsChecked.Test().Be(true);
            ToolTip.GetTip(toggle).Test().Be("Wrap lines");
            Avalonia.Automation.AutomationProperties.GetName(toggle).Test().Be("Wrap lines");
            foreach (var editor in editors) editor.WordWrap.Test().BeTrue();
            WordWrapWorkspaceTests.ClickToggle(window, toggle);
            toggle.IsChecked.Test().Be(false);
            foreach (var editor in editors) editor.WordWrap.Test().BeFalse();
            store.Saved[^1].Test().BeFalse();
            window.FindControl<ToggleButton>("WrapLinesToggle")!.IsChecked.Test().Be(false);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task HistorySplitWithWrapKeepsTheSidesLevelInsideAWrappedRow()
    {
        var reader = new Reader { PatchFactory = (path, _) => WrappedSplitTests.WrappedInspector.Diff(path, Comparison.Revisions) };
        var window = new MainWindow(reader, null, new ThemeController(Avalonia.Application.Current!, new Preferences("dark")),
            revisions: reader, history: reader, repositoryFiles: reader, readingPreferences: new ReadingStore(true))
        { Width = 900, Height = 560 };
        try
        {
            window.Show();
            await window.OpenRepositoryAsync(Root);
            window.FindControl<Button>("BrowseFilesViewButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await window.PendingInspection;
            var surface = (RepositoryFilesView)window.FindControl<ContentControl>("RepositoryFilesHost")!.Content!;
            var tree = surface.FindControl<TreeView>("RepositoryFileTree")!;
            var folder = (RepositoryFileNode)tree.Items[0]!;
            using (window.CaptureRenderedFrame()) { }
            ((TreeViewItem)tree.TreeContainerFromItem(folder)!).IsExpanded = true;
            await surface.Pending;
            tree.SelectedItem = folder.Children.Single();
            await surface.Pending;
            surface.FindControl<TabStrip>("RepositoryFileModes")!.SelectedIndex = 1;
            await surface.Pending;
            surface.FindControl<TabStrip>("HistoryDiffLayout")!.SelectedIndex = 1;
            for (var frame = 0; frame < 4; frame++) WordWrapWorkspaceTests.Settle(window);
            var before = surface.FindControl<ReadOnlyDiffEditor>("HistoryBeforeEditor")!;
            var after = surface.FindControl<ReadOnlyDiffEditor>("HistoryAfterEditor")!;
            after.WordWrap.Test().BeTrue();
            var view = after.TextArea.TextView;
            var line = view.GetVisualLine(10)!;
            (line.Height > 3 * view.DefaultLineHeight).Test().BeTrue();
            // The reading line a few visual rows into the long unchanged row, which wraps alike on both sides.
            var scroller = after.FindDescendantOfType<ScrollViewer>()!;
            scroller.Offset = scroller.Offset.WithY(line.VisualTop + 2.5 * view.DefaultLineHeight - scroller.Viewport.Height / 3);
            for (var frame = 0; frame < 4; frame++) WordWrapWorkspaceTests.Settle(window);
            var beforeView = before.TextArea.TextView;
            var left = beforeView.TranslatePoint(new Point(0, beforeView.GetVisualTopByDocumentLine(10) - beforeView.VerticalOffset), window)!.Value.Y;
            var right = view.TranslatePoint(new Point(0, view.GetVisualTopByDocumentLine(10) - view.VerticalOffset), window)!.Value.Y;
            Math.Abs(left - right).Test().BeLessThanOrEqualTo(1);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task BlameAttributionFollowsTheFirstVisualRowWhenWrapped()
    {
        var reader = new Reader { LineThree = "const three = \"" + string.Join(" ", Enumerable.Repeat("words that keep going", 30)) + "\";" };
        var window = new MainWindow(reader, null, new ThemeController(Avalonia.Application.Current!, new Preferences("dark")),
            revisions: reader, history: reader, repositoryFiles: reader, readingPreferences: new ReadingStore(true))
        { Width = 900, Height = 560 };
        try
        {
            window.Show();
            await window.OpenRepositoryAsync(Root);
            window.FindControl<Button>("BrowseFilesViewButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await window.PendingInspection;
            var surface = (RepositoryFilesView)window.FindControl<ContentControl>("RepositoryFilesHost")!.Content!;
            await surface.OpenFileAsync(Root, "HEAD", "src/example.ts");
            surface.FindControl<TabStrip>("RepositoryFileModes")!.SelectedIndex = 2;
            await surface.Pending;
            var blame = surface.FindControl<ReadOnlyDiffEditor>("RepositoryFileBlame")!;
            blame.WordWrap.Test().BeTrue();
            for (var frame = 0; frame < 3; frame++) WordWrapWorkspaceTests.Settle(window);
            var view = blame.TextArea.TextView;
            var visual3 = view.GetVisualLine(3)!;
            visual3.TextLines.Count.Test().BeGreaterThan(1);
            // Commit, author, date and number sit beside the first visual row, not in the middle of the wrapped line.
            var band = BlameMargin.LabelBand(visual3);
            Math.Abs(band - view.DefaultLineHeight).Test().BeLessThanOrEqualTo(1d);
            band.Test().BeLessThan(visual3.Height);
            BlameMargin.LabelBand(view.GetVisualLine(1)!).Test().Be(view.GetVisualLine(1)!.Height);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task ASearchHitDeepInAWrappedLineLandsOnItsRow()
    {
        var (window, surface) = await OpenWrappedFilesAsync();
        try
        {
            var text = WrappedTarget;
            await surface.OpenFileAsync(Root, "HEAD", "src/example.ts", new TextLocation(TargetRow, text.IndexOf("needle", StringComparison.Ordinal) + 1, "needle".Length));
            for (var frame = 0; frame < 4; frame++) WordWrapWorkspaceTests.Settle(window);
            MatchSitsAtTheReadingLine(surface.FindControl<ReadOnlyDiffEditor>("RepositoryFileCode")!);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task FindLandsOnTheWrappedRowOfTheMatchInFiles()
    {
        var (window, surface) = await OpenWrappedFilesAsync();
        try
        {
            await surface.OpenFileAsync(Root, "HEAD", "src/example.ts");
            for (var frame = 0; frame < 3; frame++) WordWrapWorkspaceTests.Settle(window);
            surface.FindControl<TextBox>("RepositoryFileSearch")!.Text = "needle";
            surface.FindControl<Button>("FindRepositoryFileText")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for (var frame = 0; frame < 4; frame++) WordWrapWorkspaceTests.Settle(window);
            MatchSitsAtTheReadingLine(surface.FindControl<ReadOnlyDiffEditor>("RepositoryFileCode")!);
        }
        finally { window.Close(); }
    }

    private const int TargetRow = 200;
    private static readonly string WrappedWords = string.Join(" ", Enumerable.Repeat("words that keep going", 30));
    private static readonly string WrappedTarget = "const target = \"" + WrappedWords + " needle\";";

    /// <summary>
    /// Files with wrap on, showing a file whose rows 150 to 200 wrap to many visual rows, so a row's place estimated from
    /// default heights is far from where it is drawn; the match sits at the end of row 200.
    /// </summary>
    private static async Task<(MainWindow Window, RepositoryFilesView Surface)> OpenWrappedFilesAsync()
    {
        var reader = new Reader { Line = row => row == TargetRow ? WrappedTarget : row is >= 150 and < TargetRow ? $"const value{row} = \"{WrappedWords}\";" : null };
        var window = new MainWindow(reader, null, new ThemeController(Avalonia.Application.Current!, new Preferences("dark")),
            revisions: reader, history: reader, repositoryFiles: reader, readingPreferences: new ReadingStore(true))
        { Width = 900, Height = 560 };
        window.Show();
        await window.OpenRepositoryAsync(Root);
        window.FindControl<CheckBox>("ReduceMotionToggle")!.IsChecked = true;
        window.FindControl<Button>("BrowseFilesViewButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await window.PendingInspection;
        return (window, (RepositoryFilesView)window.FindControl<ContentControl>("RepositoryFilesHost")!.Content!);
    }

    /// <summary>The selected match is the one deep in row 200, and its own visual row sits at the reading line.</summary>
    private static void MatchSitsAtTheReadingLine(ReadOnlyDiffEditor editor)
    {
        editor.WordWrap.Test().BeTrue();
        editor.SelectedText.Test().Be("needle");
        var view = editor.TextArea.TextView;
        var scroller = editor.FindDescendantOfType<ScrollViewer>()!;
        var location = editor.Document.GetLocation(editor.SelectionStart);
        location.Line.Test().Be(TargetRow);
        var y = view.GetVisualPosition(new TextViewPosition(location.Line, location.Column), VisualYPosition.LineTop).Y;
        (y - view.GetVisualTopByDocumentLine(TargetRow)).Test().BeGreaterThan(1.5 * view.DefaultLineHeight);
        Math.Abs(y - view.VerticalOffset - scroller.Viewport.Height * DiffScrollLink.ReadingLine).Test().BeLessThanOrEqualTo(view.DefaultLineHeight);
    }

    private static void SaveFiles(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("TREESI_RENDER_OUTPUT") is not { Length: > 0 } output) return;
        using var frame = window.CaptureRenderedFrame();
        Directory.CreateDirectory(output);
        frame!.Save(Path.Combine(output, name), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
    }

    [AvaloniaTest]
    public async Task FilesStillBrowsesWhenTheCheckedOutBranchCannotBeRead()
    {
        var reader = new Reader { FailCheckedOut = true };
        var window = new MainWindow(reader, null, new ThemeController(Avalonia.Application.Current!, new Preferences("dark")),
            revisions: reader, history: reader, repositoryFiles: reader)
        { Width = 900, Height = 560 };
        try
        {
            window.Show();
            await window.OpenRepositoryAsync(Root);
            window.FindControl<Button>("BrowseFilesViewButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await window.PendingInspection;
            var surface = (RepositoryFilesView)window.FindControl<ContentControl>("RepositoryFilesHost")!.Content!;
            await surface.Pending;
            surface.FindControl<TreeView>("RepositoryFileTree")!.Items.Count.Test().Be(1);
            surface.FindControl<TextBlock>("RepositoryFileEmpty")!.Text.Test().Be("Choose a file from the tree.");
            surface.FindControl<TextBlock>("FilesCheckedOut")!.Text.Test().BeNull();
        }
        finally { window.Close(); }
    }

    private static void Choose(Window window, SearchablePicker picker, string filter)
    {
        picker.IsDropDownOpen = true;
        using (window.CaptureRenderedFrame()) { }
        var popup = picker.GetVisualDescendants().OfType<Popup>().Single();
        var root = TopLevel.GetTopLevel(popup.Child!)!;
        var search = popup.Child!.GetVisualDescendants().OfType<TextBox>().Single();
        var list = popup.Child!.GetVisualDescendants().OfType<ListBox>().Single();
        search.Text = filter;
        Dispatcher.UIThread.RunJobs();
        using (root.CaptureRenderedFrame()) { }
        list.Items.Count.Test().Be(1);
        var row = list.ContainerFromIndex(0)!;
        var point = row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), root)!.Value;
        root.MouseDown(point, MouseButton.Left);
        root.MouseUp(point, MouseButton.Left);
        picker.IsDropDownOpen.Test().BeFalse();
    }

    private sealed class Preferences(string theme) : IThemePreferenceStore
    {
        public string? Load() => theme;
        public bool Save(string id) => true;
    }

    private sealed class Reader : IInspectionService, IRepositoryFilesReader, IHistoryService, IRevisionService
    {
        public List<string?> Directories { get; } = [];
        public int CodeReads { get; private set; }
        public string? HistoryPath { get; private set; }
        public string? BlamePath { get; private set; }
        public List<int> BlameStarts { get; } = [];
        public string? Revision { get; private set; }
        public string? PatchCommit { get; private set; }
        public Func<string, DiffOptions, FileDiff>? PatchFactory { get; init; }
        public DiffOptions? LastPatchOptions { get; private set; }
        public int PatchReads { get; private set; }
        public Task<RepositorySnapshot> InspectAsync(string path, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RepositorySnapshot(path, null, []));
        public Task<FileDiff> DiffAsync(string repository, string path, Comparison comparison, CancellationToken cancellationToken = default, DiffOptions? options = null) =>
            throw new NotSupportedException();
        public Task<RepositoryTree> ResolveTreeAsync(string repository, string revision, CancellationToken token = default)
        {
            Revision = revision;
            return Task.FromResult(new RepositoryTree(repository, revision, Id));
        }
        public Task<IReadOnlyList<RepositoryEntry>> ListDirectoryAsync(RepositoryTree tree, string? path, CancellationToken token = default)
        {
            Directories.Add(path);
            return Task.FromResult<IReadOnlyList<RepositoryEntry>>(path is null
                ? [new("src", "src", RepositoryEntryKind.Directory)] : [new("src/example.ts", "example.ts", RepositoryEntryKind.File)]);
        }
        public Task<RepositoryFileContent> ReadFileAsync(RepositoryTree tree, string path, CancellationToken token = default)
        {
            CodeReads++;
            var text = string.Join('\n', Enumerable.Range(1, 341).Select(line => Line?.Invoke(line)
                ?? (line == 3 && LineThree is { } three ? three : $"const value{line} = \"line {line}\";")));
            return Task.FromResult(new RepositoryFileContent(text, 341));
        }
        public bool FailCheckedOut { get; init; }
        public string? LineThree { get; init; }
        /// <summary>Replaces the text of the rows it returns a value for.</summary>
        public Func<int, string?>? Line { get; init; }
        public Task<CheckedOutRevision> ReadCheckedOutAsync(string repository, CancellationToken token = default) =>
            FailCheckedOut ? throw new InspectionException("git_failed", "HEAD is unavailable.")
                : Task.FromResult(new CheckedOutRevision("refs/heads/main", Id));
        public Task<IReadOnlyList<BlameLine>> BlameAsync(RepositoryTree tree, string path, int first, int count, CancellationToken token = default)
        {
            BlamePath = path;
            BlameStarts.Add(first);
            return Task.FromResult<IReadOnlyList<BlameLine>>(Enumerable.Range(first, count)
                .Select(line => line is 3 or 4
                    ? new BlameLine(line, OlderId, "A long author name for the second commit", "2024-12-31", "Older version", "line " + line)
                    : new BlameLine(line, Id, "Author", "2025-01-01", "Add file", "line " + line)).ToArray());
        }
        public Task<HistoryPage> PageAsync(string repository, HistoryQuery query, CancellationToken cancellationToken = default)
        {
            HistoryPath = query.Path;
            return Task.FromResult(new HistoryPage(repository, query.Start, query.Path, query.Offset, query.Limit,
                [new(Id, "Add file", "Author", "2025-01-01"), new(OlderId, "Older version", "Other author", "2024-12-31")], null));
        }
        public Task<CommitDetail> CommitAsync(string repository, string revision, CancellationToken cancellationToken = default) =>
            Task.FromResult(new CommitDetail(repository, revision, [], "Author", "Author", "Add file"));
        public Task<FileDiff> DiffAsync(RevisionEndpoints endpoints, string path, DiffOptions? options = null, CancellationToken cancellationToken = default)
        {
            PatchCommit = endpoints.TargetCommitId;
            PatchReads++;
            LastPatchOptions = options ?? DiffOptions.Default;
            var patch = PatchFactory?.Invoke(path, LastPatchOptions) ?? new FileDiff(path, Comparison.Revisions, "file patch", false, []);
            return Task.FromResult(patch with { Revisions = endpoints });
        }
        public Task<RevisionReferences> ReferencesAsync(string repository, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RevisionReferences([new("refs/heads/main", Id, "branch"), new("refs/heads/develop", Id, "branch")], false));
        public Task<RevisionEndpoints> ResolveAsync(string repository, RevisionSelection selection, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<RevisionComparison> CompareAsync(RevisionEndpoints endpoints, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
