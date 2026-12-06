using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Application;
using Treesi.Desktop.Appearance;
using Treesi.Desktop.Merging;
using Treesi.Domain;
using Treesi.Git;
using Treesi.Tests;

namespace Treesi.Desktop.Tests;

[TestFixture]
public sealed class MergeEditorViewTests
{
    private static readonly string[] Quiet = ["-c", "commit.gpgSign=false", "-c", "core.hooksPath=", "-c", "core.editor=true"];
    internal const string OrdersPath = "src/Orders.cs";

    // Unchanged methods between and after the conflicts, so the file is taller than the editor.
    internal static readonly string Filler = string.Concat(Enumerable.Range(1, 40).Select(index => $"        public int Value{index}() => {index};\n"));

    internal static readonly string OrdersBase =
        "namespace Playground.Orders\n{\n    public sealed class OrderService\n    {\n" +
        "        private readonly decimal _taxRate = 0.21m;\n\n" +
        "        public decimal Total(IReadOnlyList<decimal> lines)\n        {\n            var sum = 0m;\n" +
        "            foreach (var line in lines)\n            {\n                if (line > 0)\n                {\n" +
        "                    sum += line;\n                }\n            }\n" +
        "            return sum * (1 + _taxRate);\n        }\n\n" + Filler +
        "        public string Describe(int id) => $\"Order {id}\";\n\n" + Filler + "    }\n}\n";

    internal static readonly string OrdersIncoming = OrdersBase
        .Replace("_taxRate = 0.21m;\n", "_taxRate = 0.21m;\n        private readonly decimal _discount = 0.10m;\n", StringComparison.Ordinal)
        .Replace("sum += line;", "sum += line * (1 - _discount);", StringComparison.Ordinal)
        .Replace("return sum * (1 + _taxRate);", "return Math.Round(sum * (1 + _taxRate), 2, MidpointRounding.AwayFromZero);", StringComparison.Ordinal)
        .Replace("$\"Order {id}\"", "$\"Order {id} (discount {_discount:P0})\"", StringComparison.Ordinal);

    internal static readonly string OrdersCurrent = OrdersBase
        .Replace("_taxRate = 0.21m;", "_taxRate = 0.19m;", StringComparison.Ordinal)
        .Replace("if (line > 0)", "if (line >= 0)", StringComparison.Ordinal)
        .Replace("return sum * (1 + _taxRate);", "return decimal.Round(sum * (1 + _taxRate), 2);", StringComparison.Ordinal)
        .Replace("$\"Order {id}\"", "$\"Order #{id:D6}\"", StringComparison.Ordinal);

    [AvaloniaTest]
    public async Task ConflictedFileOpensTheThreePaneEditor()
    {
        foreach (var (theme, width, height) in new[] { ("dark", 1400d, 800d), ("light", 900d, 560d) })
        {
            using var repo = Playground();
            var window = CreateWindow(theme, width, height);
            try
            {
                await OpenConflict(window, repo);
                var view = Get<MergeEditorView>(window, "MergeEditor");
                view.IsEffectivelyVisible.Test().BeTrue();
                Get<Control>(window, "SplitView").IsVisible.Test().BeFalse();
                Get<TextEditor>(window, "DiffEditor").IsVisible.Test().BeFalse();
                Get<Control>(window, "EmptyState").IsVisible.Test().BeFalse();
                var main = repo.Git("rev-parse", "main").Trim()[..7];
                var topic = repo.Git("rev-parse", "topic").Trim()[..7];
                AutomationProperties.GetName(Part<Control>(view, "CurrentHeader")).Test().Be($"Current · main {main}");
                AutomationProperties.GetName(Part<Control>(view, "IncomingHeader")).Test().Be($"Incoming · topic {topic}");
                AutomationProperties.GetName(Part<Control>(view, "ResultHeader")).Test().Be("Result · " + OrdersPath);
                // The sides show each stage as it is, the result starts from what Git left, with the base in every conflict.
                (view.CurrentSide.Text == OrdersCurrent).Test().BeTrue();
                (view.IncomingSide.Text == OrdersIncoming).Test().BeTrue();
                (view.Result.Text == view.Session.Result).Test().BeTrue();
                view.Result.Text.Contains("<<<<<<<", StringComparison.Ordinal).Test().BeFalse();
                view.Result.Text.Contains("_taxRate = 0.21m;", StringComparison.Ordinal).Test().BeTrue();
                view.Result.Text.Contains("if (line >= 0)", StringComparison.Ordinal).Test().BeTrue();
                view.Result.IsReadOnly.Test().BeFalse();
                view.CurrentSide.IsReadOnly.Test().BeTrue();
                view.IncomingSide.IsReadOnly.Test().BeTrue();
                view.Session.UnresolvedConflicts.Test().Be(3);
                Part<Control>(view, "MergeToolbar").Test().NotBeNull();
                SaveFrame(window, $"merge-editor-{theme}-{width:0}.png");
            }
            finally { window.Close(); }
        }
    }

    [AvaloniaTest]
    public async Task HeaderShowsCommitDetails()
    {
        foreach (var theme in new[] { "dark", "light" })
        {
            using var repo = Playground();
            var window = CreateWindow(theme, 1400, 800);
            try
            {
                await OpenConflict(window, repo);
                var view = Get<MergeEditorView>(window, "MergeEditor");
                var sha = repo.Git("rev-parse", "topic").Trim();
                var authored = repo.Git("log", "-1", "--format=%aI", "topic").Trim();
                // Hovering the header still shows the details; a click on it still folds the side (FoldingASideLeavesAStripAndPersists).
                var tip = ToolTip.GetTip(Part<Button>(view, "IncomingHeader"))!.ToString()!;
                tip.Contains(sha, StringComparison.Ordinal).Test().BeTrue();
                // The date reads as in the details flyout, not as Git's ISO text.
                tip.Contains(CommitDates.Describe(authored), StringComparison.Ordinal).Test().BeTrue();
                tip.Contains(authored, StringComparison.Ordinal).Test().BeFalse();

                var info = Part<Button>(view, "IncomingDetailsButton");
                AutomationProperties.GetName(info).Test().Be("Incoming commit details");
                info.Focusable.Test().BeTrue();
                Click(window, info);
                Frame(window);
                view.IncomingFolded.Test().BeFalse();
                var flyout = (Flyout)info.Flyout!;
                flyout.IsOpen.Test().BeTrue();
                var details = (Control)flyout.Content!;
                var texts = details.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text).ToArray();
                texts.Test().Contain("feat: apply discounts to order totals");
                texts.Test().Contain("Treesi Test");
                texts.Test().Contain(CommitDates.Describe(authored));
                texts.Test().Contain(sha);
                var copy = details.GetVisualDescendants().OfType<Button>().Single();
                copy.Content.Test().Be("Copy commit ID");
                AutomationProperties.GetName(copy).Test().Be("Copy the incoming commit ID");
                // Opening moves the focus into the details, so the keyboard reaches the copy button.
                copy.IsFocused.Test().BeTrue();
                SaveFrame(window, $"merge-side-details-{theme}.png");
                var popup = TopLevel.GetTopLevel(copy)!;
                Click(popup, copy);
                await view.PendingCopy;
                (await window.Clipboard!.TryGetTextAsync()).Test().Be(sha);
                copy.Content.Test().Be("Copied");

                // Escape closes the details and gives the focus back to the button that opened them.
                popup.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.None, null);
                popup.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.None, null);
                Dispatcher.UIThread.RunJobs();
                flyout.IsOpen.Test().BeFalse();
                info.IsFocused.Test().BeTrue();

                // Enter on the focused button opens them again from the keyboard, for the current side too.
                var current = Part<Button>(view, "CurrentDetailsButton");
                current.Focus(NavigationMethod.Tab);
                Press(window, Key.Enter);
                Frame(window);
                ((Flyout)current.Flyout!).IsOpen.Test().BeTrue();
                ((Control)((Flyout)current.Flyout!).Content!).GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text)
                    .Test().Contain(repo.Git("rev-parse", "main").Trim());
                view.CurrentFolded.Test().BeFalse();
            }
            finally { window.Close(); }
        }
    }

    [AvaloniaTest]
    public async Task ResultTakesHalfTheWidth()
    {
        using var repo = Playground();
        var window = CreateWindow("dark", 1400, 800);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            view.CurrentFolded.Test().BeFalse();
            view.IncomingFolded.Test().BeFalse();
            var result = view.Result.Bounds.Width;
            Math.Abs(result - 2 * view.CurrentSide.Bounds.Width).Test().BeLessThanOrEqualTo(4);
            Math.Abs(result - 2 * view.IncomingSide.Bounds.Width).Test().BeLessThanOrEqualTo(4);
            // The channels between the panes stay narrow so the code keeps the width.
            (view.CurrentSide.Bounds.Width + result + view.IncomingSide.Bounds.Width).Test().BeGreaterThan(view.Bounds.Width * 0.85);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task FoldingASideLeavesAStripAndPersists()
    {
        using var repo = Playground();
        var store = new MergeStore();
        var window = CreateWindow("dark", 1400, 800, store);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            var wide = view.Result.Bounds.Width;
            Click(window, Part<Control>(view, "CurrentHeader"));
            Frame(window);
            view.CurrentFolded.Test().BeTrue();
            var strip = Part<Control>(view, "CurrentFoldStrip");
            strip.IsEffectivelyVisible.Test().BeTrue();
            strip.Bounds.Width.Test().Be(22);
            view.CurrentSide.IsEffectivelyVisible.Test().BeFalse();
            view.Result.Bounds.Width.Test().BeGreaterThan(wide);
            store.Saved.Last().MergeCurrentFolded.Test().BeTrue();
            store.Saved.Last().MergeIncomingFolded.Test().BeFalse();
        }
        finally { window.Close(); }

        var reopened = CreateWindow("dark", 1400, 800, store);
        try
        {
            await OpenConflict(reopened, repo);
            var view = Get<MergeEditorView>(reopened, "MergeEditor");
            view.CurrentFolded.Test().BeTrue();
            Part<Control>(view, "CurrentFoldStrip").IsEffectivelyVisible.Test().BeTrue();
            // Another click on the strip unfolds the side again.
            Click(reopened, Part<Control>(view, "CurrentFoldStrip"));
            Frame(reopened);
            view.CurrentFolded.Test().BeFalse();
            view.CurrentSide.IsEffectivelyVisible.Test().BeTrue();
            store.Saved.Last().MergeCurrentFolded.Test().BeFalse();
        }
        finally { reopened.Close(); }
    }

    [AvaloniaTest]
    public async Task ConflictRowsAreRedAndChangesPurple()
    {
        foreach (var theme in new[] { "dark", "light" })
        {
            using var repo = Playground();
            var window = CreateWindow(theme, 1400, 800);
            try
            {
                await OpenConflict(window, repo);
                var view = Get<MergeEditorView>(window, "MergeEditor");
                var layout = view.Layout;
                var regions = view.Session.Regions;
                var conflict = Enumerable.Range(0, regions.Count).First(index => regions[index].Region.Kind == MergeRegionKind.Conflict);
                var change = Enumerable.Range(0, regions.Count).First(index => regions[index].Region.Kind == MergeRegionKind.Current);
                var red = Resource(window, "Merge.ConflictBackground");
                var purple = Resource(window, "Merge.ChangeBackground");
                var applied = Resource(window, "Merge.ChangeAppliedBackground");
                Frame(window);
                RowPixel(window, view.Result, layout.Result[conflict].Start).Test().Be(red);
                RowPixel(window, view.CurrentSide, layout.Current[conflict].Start).Test().Be(red);
                RowPixel(window, view.IncomingSide, layout.Incoming[conflict].Start).Test().Be(red);
                RowPixel(window, view.CurrentSide, layout.Current[change].Start).Test().Be(purple);
                // Applied in the result: the same family, fainter.
                RowPixel(window, view.Result, layout.Result[change].Start).Test().Be(applied);
                // The incoming side shows the base there and stays uncoloured.
                (RowPixel(window, view.IncomingSide, layout.Incoming[change].Start) == purple).Test().BeFalse();
                // Blue is for interaction: every change colour is clearly purple, never a blue-violet.
                foreach (var key in new[] { "Merge.ChangeBackground", "Merge.ChangeAppliedBackground", "Merge.ChangeMarker" })
                    Hue(Resource(window, key)).Test().BeInRange(258, 290);
                (red == purple).Test().BeFalse();
                SaveFrame(window, $"merge-colours-{theme}.png");
            }
            finally { window.Close(); }
        }
    }

    [AvaloniaTest]
    public async Task ResizingStopsBeforeTheResultIsNarrowerThanASide()
    {
        using var repo = Playground();
        var store = new MergeStore();
        var window = CreateWindow("dark", 1400, 800, store);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            // Dragging the current side's separator far into the result stops at a third of the shared width.
            var grip = Part<Control>(view, "CurrentGrip");
            Frame(window);
            var start = grip.TranslatePoint(new Point(grip.Bounds.Width / 2, grip.Bounds.Height / 2), window)!.Value;
            window.MouseMove(start);
            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(start.WithX(window.ClientSize.Width - 20));
            window.MouseUp(start.WithX(window.ClientSize.Width - 20), MouseButton.Left);
            Frame(window);
            view.SideWidth.Test().Be(MergeLayoutPreference.MaximumSideWidth);
            store.Saved.Last().MergeSideWidth.Test().Be(MergeLayoutPreference.MaximumSideWidth);
            WidestIsTheResult(view);

            // The arrow keys stop at the same cap, with either side folded too.
            Click(window, Part<Control>(view, "IncomingHeader"));
            Frame(window);
            grip.Focus().Test().BeTrue();
            Press(window, Key.Home);
            view.SideWidth.Test().Be(MergeLayoutPreference.Default.MergeSideWidth);
            for (var press = 0; press < 30; press++) Press(window, Key.Right);
            Frame(window);
            view.SideWidth.Test().Be(MergeLayoutPreference.MaximumSideWidth);
            WidestIsTheResult(view);
        }
        finally { window.Close(); }

        // A width remembered above the cap, such as one saved before it existed, loads at the cap.
        store.Saved.Add(new MergeLayoutPreference(0.4, false, false));
        var reopened = CreateWindow("dark", 1400, 800, store);
        try
        {
            await OpenConflict(reopened, repo);
            var view = Get<MergeEditorView>(reopened, "MergeEditor");
            view.SideWidth.Test().Be(MergeLayoutPreference.MaximumSideWidth);
            WidestIsTheResult(view);
        }
        finally { reopened.Close(); }

        static void WidestIsTheResult(MergeEditorView view)
        {
            foreach (var side in new TextEditor[] { view.CurrentSide, view.IncomingSide })
                if (side.IsEffectivelyVisible) view.Result.Bounds.Width.Test().BeGreaterThanOrEqualTo(side.Bounds.Width - 1);
        }
    }

    [AvaloniaTest]
    public async Task ScrollingTheResultScrollsBothSides()
    {
        using var repo = Playground();
        var window = CreateWindow("dark", 1400, 800);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            var layout = view.Layout;
            var regions = view.Session.Regions;
            var last = Enumerable.Range(0, regions.Count).Last(index => regions[index].Region.Kind == MergeRegionKind.Conflict);
            var scroller = view.Result.FindDescendantOfType<ScrollViewer>()!;
            Frame(window);
            scroller.Offset = scroller.Offset.WithY(DiffScrollLink.ReadingOffset(view.Result, scroller, layout.Result[last].Start));
            Frame(window); Frame(window);
            scroller.Offset.Y.Test().BeGreaterThan(0);
            ReadingRow(view.Result).Test().Be(layout.Result[last].Start);
            // The incoming side added a line above, so copying the offset would land a row off: the link maps by region.
            (layout.Incoming[last].Start - layout.Result[last].Start).Test().Be(1);
            ReadingRow(view.CurrentSide).Test().Be(layout.Current[last].Start);
            ReadingRow(view.IncomingSide).Test().Be(layout.Incoming[last].Start);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task ScrollingAnyPaneSidewaysScrollsAllThree()
    {
        using var repo = Playground();
        var window = CreateWindow("dark", 1400, 800);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            // Lines long enough that every pane scrolls sideways, the result further than the sides.
            var long1 = new string('x', 400);
            view.Result.Document.Insert(0, "// " + long1 + long1 + "\n");
            view.CurrentSide.Document.Insert(0, "// " + long1 + "\n");
            view.IncomingSide.Document.Insert(0, "// " + long1 + "\n");
            Frame(window); Frame(window);
            var current = view.CurrentSide.FindDescendantOfType<ScrollViewer>()!;
            var result = view.Result.FindDescendantOfType<ScrollViewer>()!;
            var incoming = view.IncomingSide.FindDescendantOfType<ScrollViewer>()!;
            foreach (var scroller in new[] { current, result, incoming }) scroller.Offset.X.Test().Be(0);

            // Any pane leads, and the other two follow to the same column.
            current.Offset = current.Offset.WithX(120);
            Frame(window);
            result.Offset.X.Test().Be(120);
            incoming.Offset.X.Test().Be(120);
            incoming.Offset = incoming.Offset.WithX(60);
            Frame(window);
            current.Offset.X.Test().Be(60);
            result.Offset.X.Test().Be(60);

            // Past the end of the sides' lines they stop at their own end, and come back with the result.
            result.Offset = result.Offset.WithX(result.Extent.Width - result.Viewport.Width);
            Frame(window); Frame(window);
            var sideEnd = current.Extent.Width - current.Viewport.Width;
            result.Offset.X.Test().BeGreaterThan(sideEnd + 100);
            current.Offset.X.Test().Be(sideEnd);
            result.Offset = result.Offset.WithX(30);
            Frame(window);
            current.Offset.X.Test().Be(30);
            incoming.Offset.X.Test().Be(30);

            // A folded side catches up when it is shown again.
            Click(window, Part<Control>(view, "IncomingHeader"));
            Frame(window);
            result.Offset = result.Offset.WithX(90);
            Frame(window);
            current.Offset.X.Test().Be(90);
            Click(window, Part<Control>(view, "IncomingFoldStrip"));
            Frame(window); Frame(window);
            incoming.Offset.X.Test().Be(90);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task TypingALineIntoUnchangedTextKeepsTheSidesOnMatchingRows()
    {
        using var repo = Playground();
        var window = CreateWindow("dark", 1400, 800);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            var regions = view.Session.Regions;
            var plain = Enumerable.Range(0, regions.Count).Last(index => regions[index].Region.Kind == MergeRegionKind.Conflict) - 1;
            regions[plain].Region.Kind.Test().Be(MergeRegionKind.Unchanged);
            // A new line typed at the start of the unchanged text's last row, so the rows below it move down by one.
            var (start, length) = view.Session.Spans[plain];
            view.Result.Document.Insert(view.Result.Document.GetLineByOffset(start + length - 1).Offset, "\n");
            Frame(window);
            view.Session.Regions[plain].Status.Test().Be(MergeRegionStatus.Edited);
            var layout = view.Layout;
            (layout.Result[plain].Count - layout.Current[plain].Count).Test().Be(1);
            var scroller = view.Result.FindDescendantOfType<ScrollViewer>()!;
            scroller.Offset = scroller.Offset.WithY(DiffScrollLink.ReadingOffset(view.Result, scroller, layout.Result[plain].Start + layout.Result[plain].Count - 1));
            Frame(window); Frame(window);
            // The last row of the edited text in the result still meets the same row of each side, not the conflict after it.
            ReadingRow(view.Result).Test().Be(layout.Result[plain].Start + layout.Result[plain].Count - 1);
            ReadingRow(view.CurrentSide).Test().Be(layout.Current[plain].Start + layout.Current[plain].Count - 1);
            ReadingRow(view.IncomingSide).Test().Be(layout.Incoming[plain].Start + layout.Incoming[plain].Count - 1);
        }
        finally { window.Close(); }
    }

    [Test]
    public void LayoutLinksHandEditedUnchangedText()
    {
        var model = new MergeModel([
            new MergeRegion(MergeRegionKind.Unchanged, "a\nb\n", "a\nb\n", "a\nb\n"),
            new MergeRegion(MergeRegionKind.Conflict, "c\n", "c1\n", "c2\n")], MergeSourceMode.Exact);
        var session = MergeSession.Start(model).Edit(0, 0, "a\nnew\nb\n");
        var layout = MergeLayout.Create(session);
        layout.Blocks(MergeSide.Current).Select(block => (block.BeforeRow, block.BeforeCount, block.AfterRow, block.AfterCount)).ToArray()
            .Test().BeSequenceEqualTo([(1, 2, 1, 3), (3, 1, 4, 1)]);
        MergeLayout.Create(MergeSession.Start(model)).Blocks(MergeSide.Current).Count.Test().Be(1);
    }

    [AvaloniaTest]
    public async Task UnsupportedConflictKeepsTheNotice()
    {
        using var repo = new GitFixture();
        repo.Git("switch", "-c", "topic");
        repo.Git("rm", "-q", "sample.txt");
        repo.Git([.. Quiet, "commit", "-m", "test: delete on the topic"]);
        repo.Git("switch", "main");
        repo.Write("sample.txt", "first\nmain\nlast\n");
        repo.Git("add", "--", "sample.txt");
        repo.Git([.. Quiet, "commit", "-m", "test: edit on main"]);
        repo.GitAllowingFailure([.. Quiet, "merge", "topic"]);
        var window = CreateWindow("dark", 1400, 800);
        try
        {
            await OpenRecent(window, repo);
            await SelectFile(window, "sample.txt");
            Get<MergeEditorView>(window, "MergeEditor").IsVisible.Test().BeFalse();
            Get<Control>(window, "EmptyState").IsVisible.Test().BeTrue();
            Get<TextBlock>(window, "EmptyTitle").Text.Test().Be("This selection could not be inspected.");
            Get<TextBlock>(window, "EmptyDescription").Text!.Contains("missing side", StringComparison.Ordinal).Test().BeTrue();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task FindStartsInTheResult()
    {
        using var repo = Playground();
        var window = CreateWindow("dark", 1400, 800);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            view.Find("Total(", backwards: false).Test().BeTrue();
            Selected(view.Result).Test().Be("Total(");
            view.CurrentSide.SelectionLength.Test().Be(0);
            view.IncomingSide.SelectionLength.Test().Be(0);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task FindMovesAcrossPanesAndWraps()
    {
        using var repo = Playground();
        var window = CreateWindow("dark", 1400, 800);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            // The term occurs once in each pane, in any letter case.
            foreach (var pane in new[] { view.Result, view.IncomingSide, view.CurrentSide, view.Result })
            {
                view.Find("total(", backwards: false).Test().BeTrue();
                Selected(pane).Test().Be("Total(");
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task FindBackwards()
    {
        using var repo = Playground();
        var window = CreateWindow("dark", 1400, 800);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            foreach (var pane in new TextEditor[] { view.CurrentSide, view.IncomingSide, view.Result, view.CurrentSide })
            {
                view.Find("Total(", backwards: true).Test().BeTrue();
                Selected(pane).Test().Be("Total(");
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task FindUnfoldsAFoldedSide()
    {
        using var repo = Playground();
        var window = CreateWindow("dark", 1400, 800);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            view.Result.Text.Contains("{_discount:P0}", StringComparison.Ordinal).Test().BeFalse();
            view.CurrentSide.Text.Contains("{_discount:P0}", StringComparison.Ordinal).Test().BeFalse();
            view.Fold(MergeSide.Incoming, true);
            view.IncomingFolded.Test().BeTrue();
            view.Find("{_discount:P0}", backwards: false).Test().BeTrue();
            view.IncomingFolded.Test().BeFalse();
            Selected(view.IncomingSide).Test().Be("{_discount:P0}");
            view.Find("no such text anywhere", backwards: false).Test().BeFalse();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task FindStartsInTheLastFocusedPane()
    {
        using var repo = Playground();
        var window = CreateWindow("dark", 1400, 800);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            window.Activate();
            Frame(window);
            view.IncomingSide.TextArea.Focus();
            Frame(window);
            view.Find("Total(", backwards: false).Test().BeTrue();
            Selected(view.IncomingSide).Test().Be("Total(");
            view.Result.SelectionLength.Test().Be(0);
            view.CurrentSide.SelectionLength.Test().Be(0);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task FindAdvancesWithinOnePane()
    {
        using var repo = Playground();
        var window = CreateWindow("dark", 1400, 800);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            var text = view.Result.Text;
            var first = text.IndexOf("line", StringComparison.OrdinalIgnoreCase);
            var second = text.IndexOf("line", first + 1, StringComparison.OrdinalIgnoreCase);
            second.Test().BeGreaterThan(first);
            view.Find("line", backwards: false).Test().BeTrue();
            view.Result.SelectionStart.Test().Be(first);
            view.Find("line", backwards: false).Test().BeTrue();
            view.Result.SelectionStart.Test().Be(second);
            view.Result.SelectedText.Test().Be("line");
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task FindStartsAfterANonEmptySelection()
    {
        using var repo = Playground();
        var window = CreateWindow("dark", 1400, 800);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            var text = view.Result.Text;
            var first = text.IndexOf("line", StringComparison.OrdinalIgnoreCase);
            var second = text.IndexOf("line", first + 1, StringComparison.OrdinalIgnoreCase);
            view.Result.Select(first, 4);
            view.HasUserSelection.Test().BeTrue();
            view.Find("line", backwards: false).Test().BeTrue();
            view.Result.SelectionStart.Test().Be(second);
            view.HasUserSelection.Test().BeFalse();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task FindWithAnEmptyTermDoesNothing()
    {
        using var repo = Playground();
        var window = CreateWindow("dark", 1400, 800);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            view.Result.Select(3, 5);
            var session = view.Session;
            view.Find("", backwards: false).Test().BeFalse();
            view.Find("", backwards: true).Test().BeFalse();
            view.Result.SelectionStart.Test().Be(3);
            view.Result.SelectionLength.Test().Be(5);
            view.CurrentSide.SelectionLength.Test().Be(0);
            view.IncomingSide.SelectionLength.Test().Be(0);
            view.Session.Test().BeSameAs(session);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task ANewConflictStartsFindInTheResult()
    {
        using var repo = Playground();
        var window = CreateWindow("dark", 1400, 800);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            view.Find("Total(", backwards: false).Test().BeTrue();
            view.Find("Total(", backwards: false).Test().BeTrue();
            Selected(view.IncomingSide).Test().Be("Total(");
            view.Show(view.Model! with { Path = "src/Other.cs" }, view.Session);
            view.Result.TextArea.ClearSelection();
            view.IncomingSide.TextArea.ClearSelection();
            view.Find("Total(", backwards: false).Test().BeTrue();
            Selected(view.Result).Test().Be("Total(");
            view.IncomingSide.SelectionLength.Test().Be(0);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task TheSameConflictShownAgainKeepsFindsPlace()
    {
        using var repo = Playground();
        var window = CreateWindow("dark", 1400, 800);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            view.Find("Total(", backwards: false).Test().BeTrue();
            view.Find("Total(", backwards: false).Test().BeTrue();
            Selected(view.IncomingSide).Test().Be("Total(");
            // A live refresh shows the same file again: Find goes on from the Incoming side, not from the Result.
            view.Show(view.Model!, view.Session);
            view.Result.TextArea.ClearSelection();
            view.Find("Total(", backwards: false).Test().BeTrue();
            view.Result.SelectionLength.Test().Be(0);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task OnlyTheSelectionFindMadeIsNotTheUsers()
    {
        using var repo = Playground();
        var window = CreateWindow("dark", 1400, 800);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            view.HasUserSelection.Test().BeFalse();
            view.Find("Total(", backwards: false).Test().BeTrue();
            view.HasUserSelection.Test().BeFalse();
            // A selection made any other way, even a programmatic one, is the person's.
            var start = view.Result.SelectionStart;
            view.Result.Select(start, 3);
            view.HasUserSelection.Test().BeTrue();
            view.Find("Total(", backwards: false).Test().BeTrue();
            view.Result.Select(start + 1, 6);
            view.HasUserSelection.Test().BeTrue();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task AnEditForgetsTheSelectionFindMade()
    {
        using var repo = Playground();
        var window = CreateWindow("dark", 1400, 800);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            view.Find("Total(", backwards: false).Test().BeTrue();
            var (start, length) = (view.Result.SelectionStart, view.Result.SelectionLength);
            view.HasUserSelection.Test().BeFalse();

            // After the text changes, the same stretch selected again is the person's, not what Find left.
            view.Result.Document.Insert(view.Result.Document.TextLength, "// tail\n");
            view.Result.Select(start, length);
            view.HasUserSelection.Test().BeTrue();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task FindLeavesTheResultUnchanged()
    {
        using var repo = Playground();
        var window = CreateWindow("dark", 1400, 800);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            view.Navigate(1);
            var session = view.Session;
            var text = view.Result.Text;
            var undo = view.History.CanUndo;
            var redo = view.History.CanRedo;
            for (var step = 0; step < 4; step++) view.Find("Total(", backwards: step % 2 == 1).Test().BeTrue();
            view.Find("no such text anywhere", backwards: false).Test().BeFalse();
            view.Session.Test().BeSameAs(session);
            (view.Result.Text == text).Test().BeTrue();
            view.History.CanUndo.Test().Be(undo);
            view.History.CanRedo.Test().Be(redo);
            view.History.Current.Test().BeSameAs(session);
        }
        finally { window.Close(); }
    }

    private static string Selected(TextEditor editor) => editor.SelectedText;

    [AvaloniaTest]
    public async Task CompactWidthStartsWithSidesFolded()
    {
        using var repo = Playground();
        var store = new MergeStore();
        var window = CreateWindow("light", 900, 560, store);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            view.Bounds.Width.Test().BeLessThan(760);
            view.CurrentFolded.Test().BeTrue();
            view.IncomingFolded.Test().BeTrue();
            Part<Control>(view, "CurrentFoldStrip").Bounds.Width.Test().Be(22);
            Part<Control>(view, "IncomingFoldStrip").Bounds.Width.Test().Be(22);
            view.Result.Bounds.Width.Test().BeGreaterThan(view.Bounds.Width - 60);
            // Folding for a narrow window is not a choice to remember.
            store.Saved.Count.Test().Be(0);
            SaveFrame(window, "merge-editor-compact-light.png");
        }
        finally { window.Close(); }
    }

    [Test]
    public void LayoutCountsEveryPaneOwnRows()
    {
        var model = new MergeModel([
            new MergeRegion(MergeRegionKind.Unchanged, "a\r\nb\r\n", "a\r\nb\r\n", "a\r\nb\r\n"),
            new MergeRegion(MergeRegionKind.Conflict, "c\n", "c1\nc2\n", ""),
            new MergeRegion(MergeRegionKind.Incoming, "d\n", "d\n", "d1\nd2\nd3\n"),
            new MergeRegion(MergeRegionKind.Unchanged, "e", "e", "e")], MergeSourceMode.Exact);
        var layout = MergeLayout.Create(MergeSession.Start(model));
        layout.Current.Select(rows => (rows.Start, rows.Count)).ToArray().Test().BeSequenceEqualTo([(1, 2), (3, 2), (5, 1), (6, 1)]);
        layout.Incoming.Select(rows => (rows.Start, rows.Count)).ToArray().Test().BeSequenceEqualTo([(1, 2), (3, 0), (3, 3), (6, 1)]);
        // The result shows the base in the pending conflict and the applied incoming change.
        layout.Result.Select(rows => (rows.Start, rows.Count)).ToArray().Test().BeSequenceEqualTo([(1, 2), (3, 1), (4, 3), (7, 1)]);
        // Each block runs from the side's rows to the result's rows, for every region that is not unchanged.
        layout.Blocks(MergeSide.Incoming).Select(block => (block.BeforeRow, block.BeforeCount, block.AfterRow, block.AfterCount)).ToArray()
            .Test().BeSequenceEqualTo([(3, 0, 3, 1), (3, 3, 4, 3)]);
    }

    [Test]
    public void MergeLayoutPreferenceKeepsReadingJsonCompatible()
    {
        var directory = Path.Combine(Path.GetTempPath(), "treesi-reading-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "reading.json");
        Directory.CreateDirectory(directory);
        var store = new JsonReadingPreferenceStore(path);
        try
        {
            // A file written before the merge editor existed: wrap kept, layout defaults.
            File.WriteAllText(path, """{"WordWrap":true}""");
            store.LoadWordWrap().Test().BeTrue();
            store.LoadMergeLayout().Test().Be(MergeLayoutPreference.Default);
            store.SaveMergeLayout(new MergeLayoutPreference(0.3, true, false)).Test().BeTrue();
            store.LoadWordWrap().Test().BeTrue();
            store.LoadMergeLayout().Test().Be(new MergeLayoutPreference(0.3, true, false));
            store.SaveWordWrap(false).Test().BeTrue();
            store.LoadMergeLayout().Test().Be(new MergeLayoutPreference(0.3, true, false));
            // A width above the cap loads at the cap; a value that is not a fraction falls back to the default.
            File.WriteAllText(path, """{"WordWrap":false,"MergeSideWidth":0.4}""");
            store.LoadMergeLayout().MergeSideWidth.Test().Be(MergeLayoutPreference.MaximumSideWidth);
            File.WriteAllText(path, """{"WordWrap":false,"MergeSideWidth":7,"MergeIncomingFolded":true}""");
            store.LoadMergeLayout().Test().Be(new MergeLayoutPreference(MergeLayoutPreference.Default.MergeSideWidth, false, true));
            File.WriteAllText(path, "invalid");
            store.LoadMergeLayout().Test().Be(MergeLayoutPreference.Default);
            Directory.GetFiles(directory, "*.tmp").Length.Test().Be(0);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    // Two branches edit a C# file into three conflicts, with a change from each side that merges cleanly.
    internal static GitFixture Playground()
    {
        var repo = new GitFixture();
        Directory.CreateDirectory(Path.Combine(repo.Root, "src"));
        repo.Write(OrdersPath, OrdersBase);
        repo.Git("add", "--", OrdersPath);
        repo.Git([.. Quiet, "commit", "-m", "chore: add the order service"]);
        repo.Git("switch", "-c", "topic");
        repo.Write(OrdersPath, OrdersIncoming);
        repo.Git([.. Quiet, "commit", "-am", "feat: apply discounts to order totals"]);
        repo.Git("switch", "main");
        repo.Write(OrdersPath, OrdersCurrent);
        repo.Git([.. Quiet, "commit", "-am", "fix: use the regional tax rate"]);
        repo.GitAllowingFailure([.. Quiet, "merge", "topic"]);
        return repo;
    }

    internal static async Task OpenConflict(MainWindow window, GitFixture repo)
    {
        await OpenRecent(window, repo);
        await SelectFile(window, OrdersPath);
        Frame(window);
    }

    internal static async Task OpenRecent(MainWindow window, GitFixture repo)
    {
        window.Show();
        Get<CheckBox>(window, "ReduceMotionToggle").IsChecked = true;
        await window.OpenRepositoryAsync(repo.Root);
        Click(window, Get<Button>(window, "RecentChangesButton"));
        await window.PendingInspection;
        await window.PendingRecentChanges;
    }

    internal static async Task SelectFile(MainWindow window, string path)
    {
        var files = Get<FileTreeView>(window, "ChangedFiles");
        files.SelectedIndex = files.FileItems.Select((item, index) => (item, index)).Single(pair => pair.item.Path == path).index;
        await window.PendingInspection;
        files.SelectedFile!.Path.Test().Be(path);
    }

    private static int ReadingRow(TextEditor editor)
    {
        var scroller = editor.FindDescendantOfType<ScrollViewer>()!;
        var view = editor.TextArea.TextView;
        // Half a row down, so a row whose top sits exactly on the reading line counts as the one read.
        var reading = scroller.Offset.Y + scroller.Viewport.Height * DiffScrollLink.ReadingLine + view.DefaultLineHeight / 2;
        return view.GetDocumentLineByVisualTop(reading)!.LineNumber;
    }

    // The colour a row is painted with, a little inside the text area's left edge where no glyph or guide is drawn.
    internal static Color RowPixel(Window window, TextEditor editor, int row, double x = 10)
    {
        var view = editor.TextArea.TextView;
        var y = view.GetVisualTopByDocumentLine(row) - view.VerticalOffset + view.DefaultLineHeight / 2;
        var point = view.TranslatePoint(new Point(x, y), window)!.Value;
        using var frame = window.CaptureRenderedFrame(); using var pixels = frame!.Lock();
        var address = pixels.Address + (int)(point.Y * frame.PixelSize.Height / window.ClientSize.Height) * pixels.RowBytes + (int)(point.X * frame.PixelSize.Width / window.ClientSize.Width) * 4;
        var first = System.Runtime.InteropServices.Marshal.ReadByte(address); var green = System.Runtime.InteropServices.Marshal.ReadByte(address + 1);
        var third = System.Runtime.InteropServices.Marshal.ReadByte(address + 2);
        return pixels.Format == PixelFormat.Rgba8888 ? Color.FromRgb(first, green, third) : Color.FromRgb(third, green, first);
    }

    internal static void Press(Window window, Key key)
    {
        window.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null);
        window.KeyRelease(key, RawInputModifiers.None, PhysicalKey.None, null);
        Dispatcher.UIThread.RunJobs();
    }

    // The hue of a colour in degrees, 0 to 360.
    private static double Hue(Color color)
    {
        double r = color.R / 255d, g = color.G / 255d, b = color.B / 255d;
        double max = Math.Max(r, Math.Max(g, b)), delta = max - Math.Min(r, Math.Min(g, b));
        if (delta == 0) return 0;
        var hue = max == r ? (g - b) / delta % 6 : max == g ? (b - r) / delta + 2 : (r - g) / delta + 4;
        return (hue * 60 + 360) % 360;
    }

    internal static Color Resource(Window window, string key) => ((ISolidColorBrush)window.FindResource(window.ActualThemeVariant, key)!).Color;

    internal static void SaveFrame(Window window, string name)
    {
        var directory = Path.Combine(TestContext.CurrentContext.WorkDirectory, "merge-editor");
        Directory.CreateDirectory(directory);
        using var frame = window.CaptureRenderedFrame();
        frame!.Save(Path.Combine(directory, name), new PngBitmapEncoderOptions());
    }

    internal static MainWindow CreateWindow(string theme, double width, double height, IReadingPreferenceStore? reading = null, IRepositoryMerge? merge = null)
    {
        var git = new GitInspector();
        return new MainWindow(new InspectionService(git), null, new ThemeController(Avalonia.Application.Current!, new Preferences(theme)),
            revisions: new RevisionService(git), history: new HistoryService(git), graphs: new GraphService(git), worktrees: new WorktreeService(git),
            comparisonHistory: new ComparisonHistoryService(git), recentChanges: git, activitySource: null,
            repositoryFiles: git, writer: new RepositoryWriteService(git, git), sync: new RepositorySyncService(git, git), merge: new RepositoryMergeService(merge ?? git),
            readingPreferences: reading ?? new MergeStore(), worktreeWriter: new WorktreeWriteService(git))
        { Width = width, Height = height };
    }

    internal static void Frame(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        using (window.CaptureRenderedFrame()) { }
        Dispatcher.UIThread.RunJobs();
    }

    internal static void Click(TopLevel root, Control control)
    {
        Dispatcher.UIThread.RunJobs();
        using (root.CaptureRenderedFrame()) { }
        control.IsEffectivelyVisible.Test().BeTrue();
        control.IsEffectivelyEnabled.Test().BeTrue();
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), root)!.Value;
        root.MouseMove(point);
        root.MouseDown(point, MouseButton.Left);
        root.MouseUp(point, MouseButton.Left);
    }

    internal static T Get<T>(Window window, string name) where T : Control => window.FindControl<T>(name)!;

    internal static T Part<T>(UserControl view, string name) where T : Control => view.FindControl<T>(name)!;

    // Keeps the merge layout in memory, so a second window reads what the first one saved.
    internal sealed class MergeStore : IReadingPreferenceStore
    {
        public List<MergeLayoutPreference> Saved { get; } = [];
        public bool LoadWordWrap() => false;
        public bool SaveWordWrap(bool wrap) => true;
        public MergeLayoutPreference LoadMergeLayout() => Saved.Count == 0 ? MergeLayoutPreference.Default : Saved[^1];
        public bool SaveMergeLayout(MergeLayoutPreference layout) { Saved.Add(layout); return true; }
    }

    internal sealed class Preferences(string theme) : IThemePreferenceStore
    {
        public string? Load() => theme;
        public bool Save(string themeId) => true;
    }
}
