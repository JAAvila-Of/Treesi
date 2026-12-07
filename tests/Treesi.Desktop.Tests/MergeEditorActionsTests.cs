using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Application;
using Treesi.Desktop.Merging;
using Treesi.Domain;
using Treesi.Tests;
using static Treesi.Desktop.Tests.MergeEditorViewTests;

namespace Treesi.Desktop.Tests;

[TestFixture]
public sealed class MergeEditorActionsTests
{
    [AvaloniaTest]
    public async Task ChannelTakeAndDiscardResolveTheConflict()
    {
        using var repo = Playground();
        var window = CreateWindow("dark", 1400, 800);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            Counter(view).Test().Be("2 changes · 3 conflicts");
            var first = Conflicts(view)[0];
            var incoming = view.Session.Regions[first].Region.Incoming;
            Click(window, Action(view, MergeSide.Incoming, first, "Take incoming"));
            Frame(window);
            // The region shows the incoming text exactly, line breaks included.
            (RegionText(view, first) == incoming).Test().BeTrue();
            (view.Result.Text == view.Session.Result).Test().BeTrue();
            // The current side is still undecided, so the conflict still counts and stays red in the result.
            view.Session.Regions[first].Status.Test().Be(MergeRegionStatus.Pending);
            Counter(view).Test().Be("2 changes · 3 conflicts");
            var layout = view.Layout;
            RowPixel(window, view.Result, layout.Result[first].Start).Test().Be(Resource(window, "Merge.ConflictBackground"));
            RowPixel(window, view.IncomingSide, layout.Incoming[first].Start).Test().Be(Resource(window, "Merge.ChangeAppliedBackground"));
            var check = Action(view, MergeSide.Incoming, first, "Revert change");
            MergeGutter.GlyphOf(check).Test().Be("✓");
            check.Bounds.Width.Test().BeGreaterThanOrEqualTo(16);
            check.Bounds.Height.Test().BeGreaterThanOrEqualTo(16);
            // The current side is still on offer: take it after the incoming one, or discard it.
            MergeGutter.GlyphOf(Action(view, MergeSide.Current, first, "Take current")).Test().Be("»");
            MergeGutter.GlyphOf(Action(view, MergeSide.Current, first, "Discard current")).Test().Be("×");
            SaveFrame(window, "merge-actions-take-incoming.png");
            // Each glyph is centred on the first row of the region it acts on, in its side's pane.
            foreach (var (side, editor, name) in new[] { (MergeSide.Current, (AvaloniaEdit.TextEditor)view.CurrentSide, "Take current"), (MergeSide.Current, view.CurrentSide, "Discard current"), (MergeSide.Incoming, view.IncomingSide, "Revert change") })
            {
                var row = (side == MergeSide.Current ? layout.Current : layout.Incoming)[first].Start;
                var text = editor.TextArea.TextView;
                var rowMiddle = text.TranslatePoint(new Point(0, text.GetVisualTopByDocumentLine(row) - text.VerticalOffset + text.DefaultLineHeight / 2), window)!.Value.Y;
                var glyph = Action(view, side, first, name).GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().Single();
                Math.Abs(InkMiddle(window, glyph) - rowMiddle).Test().BeLessThanOrEqualTo(1);
            }
            // Discarding the current side settles the conflict, and the discarded side turns grey.
            Click(window, Action(view, MergeSide.Current, first, "Discard current"));
            Frame(window);
            view.Session.Regions[first].Status.Test().Be(MergeRegionStatus.Resolved);
            (RegionText(view, first) == incoming).Test().BeTrue();
            Counter(view).Test().Be("2 changes · 2 conflicts");
            RowPixel(window, view.CurrentSide, view.Layout.Current[first].Start).Test().Be(Resource(window, "Diff.DeletedBackground"));
            (RowPixel(window, view.Result, view.Layout.Result[first].Start) == Resource(window, "Merge.ConflictBackground")).Test().BeFalse();
            // Only taking it back is offered on the discarded side.
            MergeGutter.GlyphOf(Action(view, MergeSide.Current, first, "Take current")).Test().Be("»");
            Part<MergeGutter>(view, "CurrentGutter").Action(first, "Discard current").Test().BeNull();
            SaveFrame(window, "merge-actions-discard-current.png");
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task ReapplyButtonsEnableOnlyAfterARevert()
    {
        using var repo = Playground();
        var window = CreateWindow("dark", 1400, 800);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            var start = view.Result.Text;
            // Nothing to re-apply while every change is applied: the buttons are not shown at all.
            Reapply(view).Select(button => button.IsVisible).Test().BeSequenceEqualTo([false, false, false]);
            var change = Index(view, state => state.Region.Kind == MergeRegionKind.Incoming);
            Click(window, Action(view, MergeSide.Incoming, change, "Revert change"));
            Frame(window);
            (RegionText(view, change) == view.Session.Regions[change].Region.Base).Test().BeTrue();
            // Current, both, incoming: shown together, and only the side that has something reverted, and both, can re-apply.
            Reapply(view).Select(button => button.IsVisible).Test().BeSequenceEqualTo([true, true, true]);
            Reapply(view).Select(button => button.IsEnabled).Test().BeSequenceEqualTo([false, true, true]);
            Click(window, Part<Button>(view, "ReapplyIncomingButton"));
            Frame(window);
            (view.Result.Text == start).Test().BeTrue();
            Reapply(view).Select(button => button.IsVisible).Test().BeSequenceEqualTo([false, false, false]);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task WandResolvesOnlyTheSimpleConflict()
    {
        using var repo = Playground();
        var window = CreateWindow("light", 1400, 800);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            var wand = Part<Button>(view, "ResolveSimpleButton");
            (wand.Content is Avalonia.Controls.Shapes.Path { Data: var data } && ReferenceEquals(data, Treesi.Desktop.Appearance.ReviewGlyphs.Wand)).Test().BeTrue();
            await view.PendingSimpleCheck;
            ToolTip.GetTip(wand).Test().Be("Resolve simple conflicts");
            view.Session.SimpleConflictCount.Test().Be(2);
            Click(window, wand);
            await view.PendingResolveSimple;
            Frame(window);
            await view.PendingSimpleCheck;
            // The tax-rate line and the description merge word by word; both sides rewrote the same return statement,
            // so that conflict stays for the person to decide.
            view.Session.Regions.Count(state => state.Status == MergeRegionStatus.AutoResolved).Test().Be(2);
            view.Session.UnresolvedConflicts.Test().Be(1);
            var pending = Index(view, state => state.Status == MergeRegionStatus.Pending);
            view.Session.Regions[pending].Region.Current.Contains("decimal.Round", StringComparison.Ordinal).Test().BeTrue();
            var first = Conflicts(view)[0];
            (RegionText(view, first) == "        private readonly decimal _taxRate = 0.19m;\n        private readonly decimal _discount = 0.10m;\n").Test().BeTrue();
            Counter(view).Test().Be("2 changes · 1 conflict");
            wand.IsEnabled.Test().BeFalse();
            ToolTip.GetTip(wand).Test().Be("No simple conflicts left");
            ToolTip.GetShowOnDisabled(wand).Test().BeTrue();
            // The word merge carries the wand's mark instead of ✓, and reverts from the channel like any other.
            var mark = Action(view, MergeSide.Current, first, "Revert change");
            MergeGutter.GlyphOf(mark).Test().Be("✦");
            Click(window, mark);
            Frame(window);
            await view.PendingSimpleCheck;
            view.Session.UnresolvedConflicts.Test().Be(2);
            wand.IsEnabled.Test().BeTrue();
            ToolTip.GetTip(wand).Test().Be("Resolve simple conflicts");
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task UndoCoversActionsAndTyping()
    {
        using var repo = Playground();
        var window = CreateWindow("dark", 1400, 800);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            var start = view.Result.Text;
            var first = Conflicts(view)[0];
            Click(window, Action(view, MergeSide.Incoming, first, "Take incoming"));
            Frame(window);
            var taken = view.Result.Text;
            Type(window, view, view.Session.Spans[first].Start + 4, "x");
            view.Result.Text.Test().NotBe(taken);
            (view.Result.Text == view.Session.Result).Test().BeTrue();
            // The editor's own undo is off: every step goes through the merge history.
            view.Result.Document.UndoStack.SizeLimit.Test().Be(0);
            Chord(window, Key.Z, RawInputModifiers.Control);
            (view.Result.Text == taken).Test().BeTrue();
            view.Result.CaretOffset.Test().Be(view.Session.Spans[first].Start + 4);
            Chord(window, Key.Z, RawInputModifiers.Control);
            (view.Result.Text == start).Test().BeTrue();
            view.Session.UnresolvedConflicts.Test().Be(3);
            view.Result.CaretOffset.Test().Be(view.Session.Spans[first].Start);
            // Redo walks forward again, and an undone step the person replaces with another is gone.
            Chord(window, Key.Y, RawInputModifiers.Control);
            (view.Result.Text == taken).Test().BeTrue();
            Chord(window, Key.Z, RawInputModifiers.Control);
            await view.PendingSimpleCheck;
            Click(window, Part<Button>(view, "ResolveSimpleButton"));
            await view.PendingResolveSimple;
            Frame(window);
            Chord(window, Key.Y, RawInputModifiers.Control);
            view.Session.Regions.Count(state => state.Status == MergeRegionStatus.AutoResolved).Test().Be(2);
            view.Session.Regions[first].Status.Test().NotBe(MergeRegionStatus.Resolved);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task SimpleCheckRunsInTheBackground()
    {
        using var repo = Playground();
        var window = CreateWindow("light", 1400, 800);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            var wand = Part<Button>(view, "ResolveSimpleButton");
            var gate = new TaskCompletionSource();
            MergeEditorView.SimpleWorkGate = () => gate.Task;
            MergeEditorView.CheckingDelay = TimeSpan.FromMilliseconds(50);
            try
            {
                view.Show(view.Model!, MergeSession.Start(view.Model!.Model));
                // The check holds, but the wand only gives up its state once the check turns out to be slow.
                view.PendingSimpleCheck.IsCompleted.Test().BeFalse();
                await WaitUntil(() => ToolTip.GetTip(wand) is Checking);
                wand.IsEnabled.Test().BeFalse();
            }
            finally { MergeEditorView.SimpleWorkGate = null; MergeEditorView.CheckingDelay = TimeSpan.FromMilliseconds(300); gate.SetResult(); }
            await view.PendingSimpleCheck;
            wand.IsEnabled.Test().BeTrue();
            ToolTip.GetTip(wand).Test().Be("Resolve simple conflicts");
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task LateWandResultIsDropped()
    {
        using var repo = Playground();
        var window = CreateWindow("light", 1400, 800);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            await view.PendingSimpleCheck;
            var gate = new TaskCompletionSource();
            MergeEditorView.SimpleWorkGate = () => gate.Task;
            try
            {
                Click(window, Part<Button>(view, "ResolveSimpleButton"));
                Type(window, view, view.Session.Spans[Conflicts(view)[0]].Start + 4, "x");
            }
            finally { MergeEditorView.SimpleWorkGate = null; gate.SetResult(); }
            await view.PendingResolveSimple;
            Frame(window);
            (view.Result.Text == view.Session.Result).Test().BeTrue();
            view.Session.Regions.Count(state => state.Status == MergeRegionStatus.AutoResolved).Test().Be(0);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task UpdateToolbarNeverComputesWordMerges()
    {
        string Words(int changed, string word) => string.Join(' ', Enumerable.Range(0, 1900).Select(i => i == changed ? word : "w" + i));
        var big = Words(-1, "");
        var model = new MergeModel([new MergeRegion(MergeRegionKind.Conflict, big + "\n", Words(100, "ours") + "\n", Words(1500, "theirs") + "\n")], MergeSourceMode.Exact);
        var gate = new TaskCompletionSource();
        MergeEditorView.SimpleWorkGate = () => gate.Task;
        MergeEditorView.CheckingDelay = TimeSpan.FromMilliseconds(50);
        Window? window = null;
        try
        {
            MergeEditorView view;
            (window, view) = Standalone(model);
            view.PendingSimpleCheck.IsCompleted.Test().BeFalse();
            Part<TextBlock>(view, "MergeCounter").Text.Test().Be("0 changes · 1 conflict");
            // Counting on the interface thread would settle the wand before the held background work.
            var wand = Part<Button>(view, "ResolveSimpleButton");
            await WaitUntil(() => ToolTip.GetTip(wand) is Checking);
            wand.IsEnabled.Test().BeFalse();
            MergeEditorView.SimpleWorkGate = null; gate.SetResult();
            await view.PendingSimpleCheck;
            // Both sides changed different words, so the conflict is simple once the check lands.
            wand.IsEnabled.Test().BeTrue();
        }
        finally { MergeEditorView.SimpleWorkGate = null; MergeEditorView.CheckingDelay = TimeSpan.FromMilliseconds(300); gate.TrySetResult(); window?.Close(); }
    }

    private const string Checking = "Checking for simple conflicts…";

    // The one wait of this suite: lets the dispatcher run its timers until the condition holds.
    private static async Task WaitUntil(Func<bool> condition, int timeoutMilliseconds = 5000)
    {
        for (var waited = 0; !condition() && waited < timeoutMilliseconds; waited += 10)
        {
            await Task.Delay(10);
            Dispatcher.UIThread.RunJobs();
        }
        condition().Test().BeTrue();
    }

    // Hands out one gate per background run, in the order the runs start.
    private sealed class Gates
    {
        private readonly List<TaskCompletionSource> _gates = [];
        public Gates() => MergeEditorView.SimpleWorkGate = () =>
        {
            var gate = new TaskCompletionSource();
            lock (_gates) _gates.Add(gate);
            return gate.Task;
        };

        // A run cancelled before it starts never asks for a gate, so tests wait for the one they mean to hold.
        public Task<bool> Started(int count) =>
            Task.Run(() => SpinWait.SpinUntil(() => { lock (_gates) return _gates.Count >= count; }, 5000));

        public async Task Release(int index)
        {
            (await Started(index + 1)).Test().BeTrue();
            lock (_gates) _gates[index].SetResult();
        }

        public void ReleaseAll()
        {
            MergeEditorView.SimpleWorkGate = null;
            lock (_gates) foreach (var gate in _gates) gate.TrySetResult();
        }
    }

    [AvaloniaTest]
    public async Task WandFailureReachesTheUiThread()
    {
        using var repo = Playground();
        var window = CreateWindow("light", 1400, 800);
        Exception? seen = null;
        void Catch(object? sender, DispatcherUnhandledExceptionEventArgs e) { seen = e.Exception; e.Handled = true; }
        Dispatcher.UIThread.UnhandledException += Catch;
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            await view.PendingSimpleCheck;
            // Applying the result raises SessionChanged on the interface thread, after the background part is over.
            view.SessionChanged += (_, _) => throw new InvalidOperationException("boom");
            Click(window, Part<Button>(view, "ResolveSimpleButton"));
            try { await view.PendingResolveSimple; } catch (InvalidOperationException) { }
            Dispatcher.UIThread.RunJobs();
            (seen is InvalidOperationException { Message: "boom" }).Test().BeTrue();
        }
        finally { Dispatcher.UIThread.UnhandledException -= Catch; window.Close(); }
    }

    [AvaloniaTest]
    public async Task StaleCheckAfterTypingDoesNotSettleTheWand()
    {
        using var repo = Playground();
        var window = CreateWindow("light", 1400, 800);
        Gates? gates = null;
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            await view.PendingSimpleCheck;
            gates = new Gates();
            var wand = Part<Button>(view, "ResolveSimpleButton");
            view.Show(view.Model!, MergeSession.Start(view.Model!.Model));
            var stale = view.PendingSimpleCheck;
            (await gates.Started(1)).Test().BeTrue();
            Type(window, view, view.Session.Spans[Conflicts(view)[0]].Start + 4, "x");
            var current = view.PendingSimpleCheck;
            // The shown session's result lands first; the late result of the earlier one must not take its place.
            await gates.Release(1);
            await current;
            wand.IsEnabled.Test().BeTrue();
            ToolTip.GetTip(wand).Test().Be("Resolve simple conflicts");
            await gates.Release(0);
            await stale;
            wand.IsEnabled.Test().BeTrue();
            ToolTip.GetTip(wand).Test().Be("Resolve simple conflicts");
        }
        finally { gates?.ReleaseAll(); window.Close(); }
    }

    [AvaloniaTest]
    public async Task StaleCheckAfterShowingAnotherConflictDoesNotSettleTheWand()
    {
        using var repo = Playground();
        var window = CreateWindow("light", 1400, 800);
        Gates? gates = null;
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            await view.PendingSimpleCheck;
            gates = new Gates();
            var wand = Part<Button>(view, "ResolveSimpleButton");
            var model = view.Model!;
            view.Show(model, MergeSession.Start(model.Model));
            var stale = view.PendingSimpleCheck;
            (await gates.Started(1)).Test().BeTrue();
            view.Clear();
            view.Show(model, MergeSession.Start(model.Model));
            var current = view.PendingSimpleCheck;
            await gates.Release(1);
            await current;
            wand.IsEnabled.Test().BeTrue();
            ToolTip.GetTip(wand).Test().Be("Resolve simple conflicts");
            await gates.Release(0);
            await stale;
            wand.IsEnabled.Test().BeTrue();
            ToolTip.GetTip(wand).Test().Be("Resolve simple conflicts");
        }
        finally { gates?.ReleaseAll(); window.Close(); }
    }

    [AvaloniaTest]
    public async Task AQuickCheckKeepsTheWandState()
    {
        using var repo = Playground();
        var window = CreateWindow("light", 1400, 800);
        // The delay never passes during the test, so only the wand's own handling of a landed check is seen.
        MergeEditorView.CheckingDelay = TimeSpan.FromHours(1);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            await view.PendingSimpleCheck;
            var wand = Part<Button>(view, "ResolveSimpleButton");
            var tips = TipsOf(wand);
            MergeEditorView.SimpleWorkGate = () => Task.CompletedTask;
            view.Show(view.Model!, MergeSession.Start(view.Model!.Model));
            view.CheckingDelayRunning.Test().BeTrue();
            wand.IsEnabled.Test().BeTrue();
            await view.PendingSimpleCheck;
            Dispatcher.UIThread.RunJobs();
            // A check that is over before the delay never shows; its wait stops, so it cannot show later either.
            view.CheckingDelayRunning.Test().BeFalse();
            tips.Contains(Checking).Test().BeFalse();
            wand.IsEnabled.Test().BeTrue();
            ToolTip.GetTip(wand).Test().Be("Resolve simple conflicts");
        }
        finally { MergeEditorView.SimpleWorkGate = null; MergeEditorView.CheckingDelay = TimeSpan.FromMilliseconds(300); window.Close(); }
    }

    [AvaloniaTest]
    public async Task ASlowCheckShowsChecking()
    {
        using var repo = Playground();
        var window = CreateWindow("light", 1400, 800);
        MergeEditorView.CheckingDelay = TimeSpan.FromMilliseconds(50);
        Gates? gates = null;
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            await view.PendingSimpleCheck;
            var wand = Part<Button>(view, "ResolveSimpleButton");
            gates = new Gates();
            view.Show(view.Model!, MergeSession.Start(view.Model!.Model));
            (await gates.Started(1)).Test().BeTrue();
            await WaitUntil(() => ToolTip.GetTip(wand) is Checking);
            wand.IsEnabled.Test().BeFalse();
            await gates.Release(0);
            await view.PendingSimpleCheck;
            wand.IsEnabled.Test().BeTrue();
            ToolTip.GetTip(wand).Test().Be("Resolve simple conflicts");
        }
        finally { gates?.ReleaseAll(); MergeEditorView.CheckingDelay = TimeSpan.FromMilliseconds(300); window.Close(); }
    }

    [AvaloniaTest]
    public async Task TypingDoesNotFlickerTheWand()
    {
        using var repo = Playground();
        var window = CreateWindow("light", 1400, 800);
        // The delay never passes during the test, so only the wand's own handling of each landed check is seen.
        MergeEditorView.CheckingDelay = TimeSpan.FromHours(1);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            await view.PendingSimpleCheck;
            var wand = Part<Button>(view, "ResolveSimpleButton");
            var tips = TipsOf(wand);
            var enabled = new List<bool>();
            wand.PropertyChanged += (_, e) => { if (e.Property == InputElement.IsEnabledProperty) enabled.Add((bool)e.NewValue!); };
            MergeEditorView.SimpleWorkGate = () => Task.CompletedTask;
            var at = view.Session.Spans[Conflicts(view)[0]].Start + 4;
            for (var edit = 0; edit < 5; edit++)
            {
                Type(window, view, at + edit, "x");
                await view.PendingSimpleCheck;
                Dispatcher.UIThread.RunJobs();
                view.CheckingDelayRunning.Test().BeFalse();
            }
            tips.Contains(Checking).Test().BeFalse();
            enabled.Contains(false).Test().BeFalse();
        }
        finally { MergeEditorView.SimpleWorkGate = null; MergeEditorView.CheckingDelay = TimeSpan.FromMilliseconds(300); window.Close(); }
    }

    [AvaloniaTest]
    public async Task AReplacedSlowCheckDoesNotLeaveCheckingBehind()
    {
        using var repo = Playground();
        var window = CreateWindow("light", 1400, 800);
        MergeEditorView.CheckingDelay = TimeSpan.FromMilliseconds(50);
        Gates? gates = null;
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            await view.PendingSimpleCheck;
            var wand = Part<Button>(view, "ResolveSimpleButton");
            gates = new Gates();
            view.Show(view.Model!, MergeSession.Start(view.Model!.Model));
            var slow = view.PendingSimpleCheck;
            (await gates.Started(1)).Test().BeTrue();
            await WaitUntil(() => ToolTip.GetTip(wand) is Checking);
            // A quick check replaces the slow one: its result, not the slow one's wait, is what stays.
            Type(window, view, view.Session.Spans[Conflicts(view)[0]].Start + 4, "x");
            await gates.Release(1);
            await view.PendingSimpleCheck;
            wand.IsEnabled.Test().BeTrue();
            ToolTip.GetTip(wand).Test().Be("Resolve simple conflicts");
            await gates.Release(0);
            await slow;
            await Task.Delay(150);
            Dispatcher.UIThread.RunJobs();
            wand.IsEnabled.Test().BeTrue();
            ToolTip.GetTip(wand).Test().Be("Resolve simple conflicts");
        }
        finally { gates?.ReleaseAll(); MergeEditorView.CheckingDelay = TimeSpan.FromMilliseconds(300); window.Close(); }
    }

    [AvaloniaTest]
    public async Task AFaultAfterTheBackgroundAwaitReachesTheUiThread()
    {
        var gates = new Gates();
        Exception? seen = null;
        void Catch(object? sender, DispatcherUnhandledExceptionEventArgs e) { seen = e.Exception; e.Handled = true; }
        Dispatcher.UIThread.UnhandledException += Catch;
        try
        {
            var task = MergeEditorView.Surface(Task.Run(async () =>
            {
                await MergeEditorView.SimpleWorkGate!();
                throw new InvalidOperationException("after the await");
            }));
            (await gates.Started(1)).Test().BeTrue();
            await gates.Release(0);
            try { await task; } catch (InvalidOperationException) { }
            await WaitUntil(() => { Dispatcher.UIThread.RunJobs(); return seen is not null; });
            (seen is InvalidOperationException { Message: "after the await" }).Test().BeTrue();
        }
        finally { gates.ReleaseAll(); Dispatcher.UIThread.UnhandledException -= Catch; }
    }

    private static List<object?> TipsOf(Button wand)
    {
        var tips = new List<object?>();
        wand.PropertyChanged += (_, e) => { if (e.Property == ToolTip.TipProperty) tips.Add(e.NewValue); };
        return tips;
    }

    [AvaloniaTest]
    public async Task HandEditResolvesTheRegion()
    {
        using var repo = Playground();
        var window = CreateWindow("dark", 1400, 800);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            var start = view.Result.Text;
            var second = Conflicts(view)[1];
            var at = view.Session.Spans[second].Start + 12;
            Type(window, view, at, "y");
            window.KeyTextInput("z");
            Frame(window);
            view.Session.UnresolvedConflicts.Test().Be(2);
            Counter(view).Test().Be("2 changes · 2 conflicts");
            view.Session.Regions[second].Status.Test().Be(MergeRegionStatus.Edited);
            (view.Result.Text == start.Insert(at, "yz")).Test().BeTrue();
            (view.Result.Text == view.Session.Result).Test().BeTrue();
            // Keys typed within a second in one region are one step.
            Chord(window, Key.Z, RawInputModifiers.Control);
            (view.Result.Text == start).Test().BeTrue();
            view.Session.UnresolvedConflicts.Test().Be(3);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task AWarningPointsAtTheBlockThatLeavesANameOut()
    {
        foreach (var theme in new[] { "dark", "light" })
        {
            using var repo = Playground();
            var window = CreateWindow(theme, 1400, 800);
            try
            {
                await OpenConflict(window, repo);
                var view = Get<MergeEditorView>(window, "MergeEditor");
                await view.PendingChecks;
                Frame(window);
                // The loop already uses _discount, but the conflict that declares it is still undecided: nothing to say yet.
                view.Warnings.Test().BeEmpty();
                var button = Part<Button>(view, "MergeWarningsButton");
                button.IsVisible.Test().BeFalse();

                // Keeping the current tax rate drops the incoming declaration while the incoming loop still uses it.
                var declaration = Conflicts(view)[0];
                var use = Index(view, state => state.Region.Kind == MergeRegionKind.Incoming);
                Click(window, Action(view, MergeSide.Current, declaration, "Take current"));
                Click(window, Action(view, MergeSide.Incoming, declaration, "Discard incoming"));
                await view.PendingChecks;
                Frame(window);
                var warning = view.Warnings.Single();
                warning.Kind.Test().Be(MergeWarningKind.MissingCounterpart);
                warning.Region.Test().Be(use);
                warning.RelatedRegion.Test().Be(declaration);
                button.IsVisible.Test().BeTrue();
                Part<TextBlock>(view, "MergeWarningsCount").Text.Test().Be("1");
                // An amber bar at the result's right edge and an amber mark on its overview.
                var text = view.Result.TextArea.TextView;
                RowPixel(window, view.Result, view.Layout.Result[use].Start, text.Bounds.Width - 2).Test().Be(Resource(window, "Status.Warning"));
                Part<DiffOverviewRuler>(view, "ResultRuler").Marks.Count(mark => mark.Tone == DiffTone.Warning).Test().Be(1);
                // The block just decided is still the target, and the notice already tells it there, without moving.
                view.Target.Test().Be(declaration);
                Part<Control>(view, "MergeWarningNotice").IsVisible.Test().BeTrue();
                Part<TextBlock>(view, "MergeWarningText").Text.Test().Be(
                    "The result leaves “_discount” out here, but block 3 still has it from incoming.");
                Part<Button>(view, "MergeWarningGoButton").Content.Test().Be("Go to block 3");
                SaveFrame(window, $"merge-warning-decided-{theme}.png");

                // The button goes to it; the notice says what is wrong and leads to the block that leaves the name out.
                Click(window, button);
                Frame(window);
                view.Target.Test().Be(use);
                Part<Control>(view, "MergeWarningNotice").IsVisible.Test().BeTrue();
                Part<TextBlock>(view, "MergeWarningText").Text.Test().Be(
                    "“_discount” comes from incoming, which also has it in block 1, but the result leaves it out there.");
                var go = Part<Button>(view, "MergeWarningGoButton");
                go.Content.Test().Be("Go to block 1");
                SaveFrame(window, $"merge-warning-{theme}.png");
                Click(window, go);
                Frame(window);
                view.Target.Test().Be(declaration);
                go.Content.Test().Be("Go to block 3");

                // Taking the incoming declaration as well settles it.
                Click(window, Action(view, MergeSide.Incoming, declaration, "Take incoming"));
                await view.PendingChecks;
                Frame(window);
                view.Warnings.Test().BeEmpty();
                button.IsVisible.Test().BeFalse();
            }
            finally { window.Close(); }
        }
    }

    [AvaloniaTest]
    public async Task ApplyConfirmationMentionsPossibleProblems()
    {
        using var repo = Playground();
        var window = CreateWindow("dark", 1400, 800);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            foreach (var conflict in Conflicts(view))
            {
                Click(window, Action(view, MergeSide.Current, conflict, "Take current"));
                Click(window, Action(view, MergeSide.Incoming, conflict, "Discard incoming"));
            }
            await view.PendingChecks;
            // Applying also needs the window's own background work to be done, which a slow runner finishes late.
            Dispatcher.UIThread.RunJobs();
            await window.PendingConflictConfirmation;
            await (window.PendingConflictTally ?? Task.CompletedTask);
            await window.PendingCancelledTallies;
            Frame(window);
            view.Warnings.Count.Test().Be(1);
            // A possible problem never blocks writing; the confirmation only says it is there.
            var apply = Part<Button>(view, "ApplyMergeButton");
            await WaitUntil(() => apply.IsEnabled, 20000);
            apply.IsEnabled.Test().BeTrue();
            Click(window, apply);
            Get<TextBlock>(window, "MergeWriteError").Text.Test().Be("1 possible problem was found in the result. Use the amber mark in the toolbar to review it.");
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task NavigationFramesTheTargetInEveryPane()
    {
        foreach (var theme in new[] { "dark", "light" })
        {
            using var repo = Playground();
            var window = CreateWindow(theme, 1400, 800);
            try
            {
                await OpenConflict(window, repo);
                var view = Get<MergeEditorView>(window, "MergeEditor");
                var position = Part<TextBlock>(view, "MergePosition");
                var stops = Enumerable.Range(0, view.Session.Regions.Count).Where(index => view.Session.Regions[index].Region.Kind != MergeRegionKind.Unchanged).ToArray();
                // Nothing is framed or numbered until a stop is chosen.
                view.Target.Test().BeNull();
                position.IsVisible.Test().BeFalse();
                var accent = Resource(window, "Accent.Primary");
                int? previous = null;
                for (var step = 0; step < 2; step++)
                {
                    Click(window, Part<Button>(view, "MergeNextButton"));
                    Frame(window);
                    var target = stops[step];
                    view.Target.Test().Be(target);
                    position.IsVisible.Test().BeTrue();
                    position.Text.Test().Be($"{step + 1} of {stops.Length}");
                    // The frame's bar sits at the left edge of the target's rows in each pane that has rows for it.
                    foreach (var (editor, run) in Panes(view, target))
                        if (run.Count > 0) RowPixel(window, editor, run.Start, 1).Test().Be(accent);
                    // The stop left behind loses its frame.
                    if (previous is { } left)
                        foreach (var (editor, run) in Panes(view, left))
                            if (run.Count > 0) (RowPixel(window, editor, run.Start, 1) == accent).Test().BeFalse();
                    previous = target;
                }
                SaveFrame(window, $"merge-target-{theme}.png");
                // Past the last stop the arrows wrap to the first, and the number follows.
                for (var step = 2; step <= stops.Length; step++) view.Navigate(1);
                Frame(window);
                position.Text.Test().Be($"1 of {stops.Length}");
            }
            finally { window.Close(); }
        }

        static IEnumerable<(AvaloniaEdit.TextEditor, MergeRows)> Panes(MergeEditorView view, int region) =>
            [(view.CurrentSide, view.Layout.Current[region]), (view.Result, view.Layout.Result[region]), (view.IncomingSide, view.Layout.Incoming[region])];
    }

    [AvaloniaTest]
    public async Task AltArrowsNavigateAndTake()
    {
        using var repo = Playground();
        var window = CreateWindow("dark", 1400, 800);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            var stops = Enumerable.Range(0, view.Session.Regions.Count).Where(index => view.Session.Regions[index].Region.Kind != MergeRegionKind.Unchanged).ToArray();
            var second = Conflicts(view)[1];
            view.Result.TextArea.Focus();
            // Changes and conflicts are stops in file order, starting after the caret.
            Chord(window, Key.Down, RawInputModifiers.Alt);
            view.Result.CaretOffset.Test().Be(view.Session.Spans[stops[0]].Start);
            for (var step = 1; step <= Array.IndexOf(stops, second); step++) Chord(window, Key.Down, RawInputModifiers.Alt);
            view.Result.CaretOffset.Test().Be(view.Session.Spans[second].Start);
            Chord(window, Key.Right, RawInputModifiers.Alt);
            view.Session.Regions[second].Taken.Test().BeSequenceEqualTo([MergeSide.Incoming]);
            (RegionText(view, second) == view.Session.Regions[second].Region.Incoming).Test().BeTrue();
            // Alt+Left adds the current side after it, in the order taken.
            Chord(window, Key.Left, RawInputModifiers.Alt);
            view.Session.Regions[second].Taken.Test().BeSequenceEqualTo([MergeSide.Incoming, MergeSide.Current]);
            Chord(window, Key.Up, RawInputModifiers.Alt);
            view.Result.CaretOffset.Test().Be(view.Session.Spans[stops[Array.IndexOf(stops, second) - 1]].Start);
            // The comparison's block navigation is not used while the merge editor is shown.
            Get<TextBlock>(window, "BlockPosition").IsVisible.Test().BeFalse();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task RestoreGitsResultIsUndoable()
    {
        using var repo = Playground();
        var window = CreateWindow("dark", 1400, 800);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            var start = view.Result.Text;
            Click(window, Action(view, MergeSide.Incoming, Conflicts(view)[0], "Take incoming"));
            Click(window, Action(view, MergeSide.Current, Conflicts(view)[0], "Discard current"));
            Type(window, view, view.Session.Spans[Conflicts(view)[1]].Start, "edit");
            var worked = view.Result.Text;
            Part<MenuItem>(view, "RestoreGitResultItem").Header.Test().Be("Restore Git's result");
            Part<MenuItem>(view, "RestoreGitResultItem").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Frame(window);
            (view.Result.Text == start).Test().BeTrue();
            view.Session.UnresolvedConflicts.Test().Be(3);
            Chord(window, Key.Z, RawInputModifiers.Control);
            (view.Result.Text == worked).Test().BeTrue();
            view.Session.UnresolvedConflicts.Test().Be(1);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task ApplyIsDisabledUntilNoConflicts()
    {
        using var repo = Playground();
        var window = CreateWindow("dark", 1400, 800);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            var apply = Part<Button>(view, "ApplyMergeButton");
            var requests = 0;
            view.ApplyRequested += (_, _) => requests++;
            apply.IsEnabled.Test().BeFalse();
            foreach (var conflict in Conflicts(view))
            {
                apply.IsEnabled.Test().BeFalse();
                Click(window, Action(view, MergeSide.Current, conflict, "Take current"));
                Frame(window);
                // One side taken is not a decision on the other.
                apply.IsEnabled.Test().BeFalse();
                Click(window, Action(view, MergeSide.Incoming, conflict, "Discard incoming"));
                Frame(window);
            }
            Counter(view).Test().Be("2 changes · no conflicts");
            view.Session.IsComplete.Test().BeTrue();
            apply.IsEnabled.Test().BeTrue();
            Click(window, apply);
            requests.Test().Be(1);
            // Apply asks for confirmation first; cancelling it returns to the editor, where undo works again.
            var confirmation = Get<WorkingTreeConfirmation>(window, "MergeWriteConfirmation");
            confirmation.IsPending.Test().BeTrue();
            Click(window, confirmation.FindControl<Button>("CancelButton")!);
            Frame(window);
            Get<Control>(window, "MergeWritePanel").IsVisible.Test().BeFalse();
            Chord(window, Key.Z, RawInputModifiers.Control);
            apply.IsEnabled.Test().BeFalse();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task ToolbarTakesTheComparisonHeader()
    {
        foreach (var (theme, width, height) in new[] { ("dark", 1400d, 800d), ("light", 900d, 560d) })
        {
            using var repo = Playground();
            var window = CreateWindow(theme, width, height);
            try
            {
                await OpenConflict(window, repo);
                var view = Get<MergeEditorView>(window, "MergeEditor");
                var toolbar = Part<Control>(view, "MergeToolbar");
                // Nothing is reverted yet, so the re-apply buttons give their room back and the whole-file actions fit.
                Frame(window);
                Reapply(view).Select(button => button.IsVisible).Test().BeSequenceEqualTo([false, false, false]);
                Part<Button>(view, "AcceptIncomingButton").IsVisible.Test().BeTrue();
                // Reverting a change brings them back; the rest of the row has to make room for them.
                // A narrow window starts with the sides folded, so the change is reverted from the keyboard's target instead of its glyph.
                var change = Index(view, state => state.Region.Kind == MergeRegionKind.Incoming);
                while (view.Target != change) view.Navigate(1);
                view.DiscardCurrentRegion(MergeSide.Incoming).Test().BeTrue();
                view.Session.Regions[change].Status.Test().Be(MergeRegionStatus.Reverted);
                Frame(window);
                Frame(window);
                Reapply(view).Select(button => button.IsVisible).Test().BeSequenceEqualTo([true, true, true]);
                var names = Part<Panel>(view, "MergeToolbarItems").Children.Select(child => child.Name).ToArray();
                names.Test().BeSequenceEqualTo(["MergePreviousButton", "MergeNextButton", "MergePosition", "ReapplyCurrentButton", "ReapplyBothButton",
                    "ReapplyIncomingButton", "ResolveSimpleButton", "AcceptCurrentButton", "AcceptIncomingButton", "MergeOptionsButton", "MergeWarningsButton", "MergeCounter", "ApplyMergeButton"]);
                // No caption before the re-apply buttons: the arrows and the names say what they do.
                view.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text?.Contains("Without conflicts", StringComparison.Ordinal) == true).Test().BeFalse();
                // Every drawn icon in the row is centred on the row's middle line, and the labels share one baseline.
                Frame(window);
                var middle = Middle(window, toolbar);
                foreach (var glyph in Part<Panel>(view, "MergeToolbarItems").GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().Where(path => path.IsEffectivelyVisible))
                    Math.Abs(InkMiddle(window, glyph) - middle).Test().BeLessThanOrEqualTo(0.75);
                var baselines = Part<Panel>(view, "MergeToolbarItems").GetVisualDescendants().OfType<TextBlock>()
                    .Where(text => text.IsEffectivelyVisible && !string.IsNullOrEmpty(text.Text))
                    .Select(text => text.TranslatePoint(new Point(0, text.TextLayout.TextLines[0].Baseline), window)!.Value.Y).ToArray();
                // Outside Windows the system fonts differ (no bundled UI font), so whole-pixel baseline rounding may differ by up to 2 px.
                (baselines.Max() - baselines.Min()).Test().BeLessThanOrEqualTo(OperatingSystem.IsWindows() ? 0.5 : 2.5);
                // One row: the merge actions replace the diff layout, block navigation and Resolve in the comparison header.
                toolbar.IsEffectivelyVisible.Test().BeTrue();
                toolbar.FindAncestorOfType<Border>()!.Name.Test().Be("ComparisonToolbar");
                foreach (var name in new[] { "DiffModeSelector", "BlockPosition", "PreviousBlockButton", "NextBlockButton", "ResolveConflictButton" })
                    Get<Control>(window, name).IsEffectivelyVisible.Test().BeFalse();
                Get<Button>(window, "DiffOptionsButton").IsEnabled.Test().BeFalse();
                var wrap = Get<Control>(window, "WrapLinesToggle");
                wrap.IsEffectivelyVisible.Test().BeTrue();
                var apply = Part<Button>(view, "ApplyMergeButton");
                apply.IsEffectivelyVisible.Test().BeTrue();
                // Nothing in the bar runs into the wrap switch, and the code starts right under the header.
                var applyRight = apply.TranslatePoint(new Point(apply.Bounds.Width, 0), wrap)!.Value.X;
                applyRight.Test().BeLessThanOrEqualTo(0);
                Math.Abs(apply.TranslatePoint(default, wrap)!.Value.Y + apply.Bounds.Height / 2 - wrap.Bounds.Height / 2).Test().BeLessThanOrEqualTo(2);
                view.Result.TranslatePoint(default, view)!.Value.Y.Test().BeLessThanOrEqualTo(26);
                // A narrow header drops the re-apply names before it would trim the counter.
                Click(window, Part<Button>(view, "MergeNextButton"));
                Frame(window);
                Frame(window);
                var counter = Part<TextBlock>(view, "MergeCounter");
                counter.TextLayout.TextLines.Any(line => line.HasCollapsed).Test().BeFalse();
                Part<TextBlock>(view, "MergePosition").IsEffectivelyVisible.Test().BeTrue();
                SaveFrame(window, $"merge-toolbar-{theme}-{width:0}.png");

                // A narrow header moves the whole-file actions into the options menu instead of trimming the counter.
                var acceptButton = Part<Button>(view, "AcceptIncomingButton");
                var acceptItem = Part<MenuItem>(view, "AcceptIncomingItem");
                acceptButton.IsVisible.Test().Be(width >= 1400);
                acceptItem.IsVisible.Test().Be(width < 1400);
                // Accept opens the inline whole-file confirmation, for the side chosen.
                if (acceptButton.IsVisible) Click(window, acceptButton);
                else acceptItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Frame(window);
                Get<WorkingTreeConfirmation>(window, "MergeWriteConfirmation").IsPending.Test().BeTrue();
                Get<Control>(window, "MergeWritePanel").IsVisible.Test().BeTrue();
                Get<TextBlock>(window, "MergeWriteTitle").Text.Test().Be("Accept incoming");
                Get<Control>(window, "ResolveConflictPanel").IsVisible.Test().BeFalse();
            }
            finally { window.Close(); }
        }
    }

    [AvaloniaTest]
    public async Task OverviewShowsConflictMarks()
    {
        using var repo = Playground();
        var window = CreateWindow("dark", 1400, 800);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            var ruler = Part<DiffOverviewRuler>(view, "ResultRuler");
            ruler.IsEffectivelyVisible.Test().BeTrue();
            ruler.Marks.Count(mark => mark.Tone == DiffTone.Conflict).Test().Be(3);
            ruler.Marks.Count(mark => mark.Tone == DiffTone.Change).Test().Be(2);
            DiffColors.Marker(DiffTone.Conflict).Test().Be("Merge.ConflictMarker");
            DiffColors.Marker(DiffTone.Change).Test().Be("Merge.ChangeMarker");
            // A click on the last conflict's mark jumps there.
            var last = Conflicts(view)[^1];
            var mark = ruler.Marks.Where(mark => mark.Tone == DiffTone.Conflict).Last();
            mark.FirstRow.Test().Be(view.Layout.Result[last].Start);
            var span = ruler.MarkSpan(mark)!.Value;
            var point = ruler.TranslatePoint(new Point(ruler.Bounds.Width / 2, span.Top + span.Height / 2), window)!.Value;
            window.MouseMove(point); window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left);
            await DiffMotion.Pending;
            Frame(window);
            view.Result.TextArea.Caret.Line.Test().Be(view.Layout.Result[last].Start);
            // Taking a side keeps the conflict's mark until the other side is decided too; then it becomes a change.
            Click(window, Action(view, MergeSide.Incoming, last, "Take incoming"));
            ruler.Marks.Count(mark => mark.Tone == DiffTone.Conflict).Test().Be(3);
            Click(window, Action(view, MergeSide.Current, last, "Discard current"));
            ruler.Marks.Count(mark => mark.Tone == DiffTone.Conflict).Test().Be(2);
            ruler.Marks.Count(mark => mark.Tone == DiffTone.Change).Test().Be(3);
        }
        finally { window.Close(); }
    }

    [Test]
    public void TypingWithinASecondInOneRegionIsOneStep()
    {
        var clock = new ManualClock();
        var history = new MergeHistory(clock);
        var model = new MergeModel([
            new MergeRegion(MergeRegionKind.Unchanged, "a\n", "a\n", "a\n"),
            new MergeRegion(MergeRegionKind.Conflict, "b\n", "c\n", "d\n"),
            new MergeRegion(MergeRegionKind.Unchanged, "e\n", "e\n", "e\n")], MergeSourceMode.Exact);
        var start = MergeSession.Start(model);
        history.Reset(start);
        history.CanUndo.Test().BeFalse();
        var one = start.Edit(1, 1, "b1\n");
        history.Type(one, 1);
        clock.Advance(TimeSpan.FromMilliseconds(900));
        var two = one.Edit(1, 1, "b12\n");
        history.Type(two, 1);
        // A pause longer than the burst, or another region, starts a new step.
        clock.Advance(TimeSpan.FromMilliseconds(1100));
        var three = two.Edit(1, 1, "b123\n");
        history.Type(three, 1);
        var four = three.Edit(0, 0, "a!\n");
        history.Type(four, 0);
        history.Undo().Test().BeSameAs(three);
        history.Undo().Test().BeSameAs(two);
        history.Undo().Test().BeSameAs(start);
        history.Undo().Test().BeNull();
        history.Redo().Test().BeSameAs(two);
        // An action after an undo drops what could be redone.
        var taken = two.Toggle(1);
        history.Push(taken);
        history.Redo().Test().BeNull();
        history.Undo().Test().BeSameAs(two);
    }

    [Test]
    public void ResultChangeGroupTracksChangesInTheSnapshotsOffsets()
    {
        const string before = "a\nx\ntail\n";
        var snapshot = MergeSession.Start(new MergeModel([new MergeRegion(MergeRegionKind.Unchanged, before, before, before)], MergeSourceMode.Exact));
        IReadOnlyList<MergeTextChange> Changes(string after, params (int Offset, int Removed, int Inserted)[] recorded)
        {
            var group = new ResultChangeGroup(snapshot);
            foreach (var (offset, removed, inserted) in recorded) group.Record(offset, removed, inserted);
            return group.Changes(new AvaloniaEdit.Document.StringTextSource(after));
        }

        // The editor reports the second change against the text the first one left; both come back in the snapshot's offsets.
        Changes("aZ\nx\nTtail\n", (4, 0, 1), (1, 0, 1)).Test().BeSequenceEqualTo([new MergeTextChange(1, 0, "Z"), new MergeTextChange(4, 0, "T")]);
        Changes("aZ\nx\nTtail\n", (1, 0, 1), (5, 0, 1)).Test().BeSequenceEqualTo([new MergeTextChange(1, 0, "Z"), new MergeTextChange(4, 0, "T")]);
        // Changes that touch are one: a break and the indent after it, or a key and a deletion right before it.
        Changes("a\n  \nx\ntail\n", (1, 0, 1), (2, 0, 2)).Test().BeSequenceEqualTo([new MergeTextChange(1, 0, "\n  ")]);
        Changes("Z\nx\ntail\n", (1, 0, 1), (0, 1, 0)).Test().BeSequenceEqualTo([new MergeTextChange(0, 1, "Z")]);
        // A replacement with the same text changes nothing, and a break typed after a line stays at the end of that line.
        Changes(before, (0, 1, 1)).Test().BeEmpty();
        Changes("a\n\nx\ntail\n", (1, 1, 2)).Test().BeSequenceEqualTo([new MergeTextChange(1, 0, "\n")]);
    }

    [AvaloniaTest]
    public void RemovingARegionsLastLineBreakKeepsRegionsWhole()
    {
        foreach (var lineBreak in new[] { "\n", "\r\n" })
            foreach (var key in new[] { Key.Back, Key.Delete })
            {
                string Lines(params string[] lines) => string.Concat(lines.Select(line => line + lineBreak));
                var model = new MergeModel([
                    new MergeRegion(MergeRegionKind.Unchanged, Lines("one", "two"), Lines("one", "two"), Lines("one", "two")),
                    new MergeRegion(MergeRegionKind.Conflict, Lines("base"), Lines("current"), Lines("incoming")),
                    new MergeRegion(MergeRegionKind.Unchanged, Lines("end"), Lines("end"), Lines("end"))], MergeSourceMode.Exact);
                var (window, view) = Standalone(model);
                try
                {
                    // Backspace at the conflict's first column, or Delete at the end of the line before it, joins two lines.
                    var conflictStart = view.Session.Spans[1].Start;
                    Focus(window, view, key == Key.Back ? conflictStart : conflictStart - lineBreak.Length);
                    Chord(window, key, RawInputModifiers.None);
                    (view.Result.Text == Lines("one", "twobase", "end")).Test().BeTrue();
                    (view.Session.Result == view.Result.Text).Test().BeTrue();
                    // Every region still starts at a line start, and the rows the layout counts are the editor's lines.
                    foreach (var (start, _) in view.Session.Spans)
                        (start == 0 || view.Result.Text[start - 1] == '\n').Test().BeTrue();
                    var last = view.Layout.Result[^1];
                    (last.Start + last.Count).Test().Be(view.Result.Document.LineCount);
                    view.Session.Regions.Count.Test().Be(2);
                    view.Session.Regions[0].Status.Test().Be(MergeRegionStatus.Edited);
                    (view.Session.Regions[1].Text == Lines("end")).Test().BeTrue();
                }
                finally { window.Close(); }
            }
    }

    [AvaloniaTest]
    public void BackspaceJoiningLinesAroundAnEmptyConflictLeavesItPending()
    {
        var model = new MergeModel([
            new MergeRegion(MergeRegionKind.Unchanged, "a\n", "a\n", "a\n"),
            new MergeRegion(MergeRegionKind.Conflict, "", "c\n", "i\n"),
            new MergeRegion(MergeRegionKind.Unchanged, "b\n", "b\n", "b\n")], MergeSourceMode.Exact);
        var (window, view) = Standalone(model);
        try
        {
            // The empty conflict sits between the lines; Backspace at the start of the line after it joins them.
            Focus(window, view, view.Session.Spans[2].Start);
            Chord(window, Key.Back, RawInputModifiers.None);
            (view.Result.Text == "ab\n").Test().BeTrue();
            (view.Session.Result == view.Result.Text).Test().BeTrue();
            view.Session.UnresolvedConflicts.Test().Be(1);
            Counter(view).Test().Contain("1");
            view.Session.Regions[^1].Status.Test().Be(MergeRegionStatus.Pending);
            Part<DiffOverviewRuler>(view, "ResultRuler").Marks.Count(mark => mark.Tone == DiffTone.Conflict).Test().Be(1);
            RegionsAreWholeLines(view);
            // Undo brings the lines back apart.
            Chord(window, Key.Z, RawInputModifiers.Control);
            (view.Result.Text == "a\nb\n").Test().BeTrue();
            view.Session.Regions.Count.Test().Be(3);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public void TypingAtAConflictWithoutRowsResolvesIt()
    {
        // Both sides added a line at the same place, once inside the file and once at its end: neither conflict has rows.
        var model = new MergeModel([
            new MergeRegion(MergeRegionKind.Unchanged, "first\n", "first\n", "first\n"),
            new MergeRegion(MergeRegionKind.Conflict, "", "current\n", "incoming\n"),
            new MergeRegion(MergeRegionKind.Unchanged, "last\n", "last\n", "last\n"),
            new MergeRegion(MergeRegionKind.Conflict, "", "current tail\n", "incoming tail\n")], MergeSourceMode.Exact);
        var (window, view) = Standalone(model);
        try
        {
            view.Result.TextArea.Focus();
            foreach (var (conflict, typed) in new[] { (1, "chosen\n"), (3, "tail\n") })
            {
                // The next-change key puts the caret at the conflict's place, where typing resolves it.
                view.Navigate(1);
                view.Result.CaretOffset.Test().Be(view.Session.Spans[conflict].Start);
                window.KeyTextInput(typed);
                Frame(window);
                view.Session.Regions[conflict].Status.Test().Be(MergeRegionStatus.Edited);
                (view.Session.Regions[conflict].Text == typed).Test().BeTrue();
            }
            (view.Session.Regions[2].Text == "last\n").Test().BeTrue();
            view.Session.Regions[2].Status.Test().Be(MergeRegionStatus.Unchanged);
            (view.Result.Text == "first\nchosen\nlast\ntail\n").Test().BeTrue();
            view.Session.IsComplete.Test().BeTrue();
            Part<Button>(view, "ApplyMergeButton").IsEnabled.Test().BeTrue();
        }
        finally { window.Close(); }

        // A last line without a break, then a conflict without rows: typing on that line leaves the conflict alone.
        var unterminated = new MergeModel([
            new MergeRegion(MergeRegionKind.Unchanged, "last", "last", "last"),
            new MergeRegion(MergeRegionKind.Conflict, "", "current\n", "incoming\n")], MergeSourceMode.Exact);
        (window, view) = Standalone(unterminated);
        try
        {
            Focus(window, view, 2);
            window.KeyTextInput("x");
            Frame(window);
            (view.Result.Text == "laxst").Test().BeTrue();
            view.Session.Regions.Count.Test().Be(2);
            view.Session.Regions[1].Status.Test().Be(MergeRegionStatus.Pending);
            // Typing at the end of that line is not typing at the conflict's place, which only a line start is.
            Focus(window, view, view.Result.Document.TextLength);
            window.KeyTextInput("y");
            Frame(window);
            (view.Result.Text == "laxsty").Test().BeTrue();
            view.Session.Regions[1].Status.Test().Be(MergeRegionStatus.Pending);
            (view.Session.Regions[0].Text == "laxsty").Test().BeTrue();
            RegionsAreWholeLines(view);
        }
        finally { window.Close(); }

        // Deleting the last line break before a conflict without rows, then typing there, keeps the conflict too.
        var trailing = new MergeModel([
            new MergeRegion(MergeRegionKind.Unchanged, "first\n", "first\n", "first\n"),
            new MergeRegion(MergeRegionKind.Conflict, "", "current\n", "incoming\n")], MergeSourceMode.Exact);
        (window, view) = Standalone(trailing);
        try
        {
            Focus(window, view, view.Result.Document.TextLength);
            Chord(window, Key.Back, RawInputModifiers.None);
            window.KeyTextInput("x");
            Frame(window);
            (view.Result.Text == "firstx").Test().BeTrue();
            view.Session.Regions[1].Status.Test().Be(MergeRegionStatus.Pending);
            view.Session.UnresolvedConflicts.Test().Be(1);
            RegionsAreWholeLines(view);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public void TypingIntoAnEmptyConflictKeyByKeyResolvesItInPlace()
    {
        var model = new MergeModel([
            new MergeRegion(MergeRegionKind.Unchanged, "first\n", "first\n", "first\n"),
            new MergeRegion(MergeRegionKind.Conflict, "", "current\n", "incoming\n"),
            new MergeRegion(MergeRegionKind.Unchanged, "last\n", "last\n", "last\n"),
            new MergeRegion(MergeRegionKind.Conflict, "old\n", "mine\n", "theirs\n")], MergeSourceMode.Exact);
        var (window, view) = Standalone(model);
        try
        {
            view.Result.TextArea.Focus();
            view.Navigate(1);
            view.Target.Test().Be(1);
            // The first key, with no line break yet, joins the line after the conflict; it still goes into the conflict.
            window.KeyTextInput("c");
            Frame(window);
            (view.Result.Text == "first\nclast\nold\n").Test().BeTrue();
            view.Session.Regions[1].Status.Test().Be(MergeRegionStatus.Edited);
            view.Session.Regions[1].Region.Kind.Test().Be(MergeRegionKind.Conflict);
            view.Session.UnresolvedConflicts.Test().Be(1);
            view.Session.Regions.Any(state => state.Status == MergeRegionStatus.Pending && state.Text.Length == 0).Test().BeFalse();
            view.Target.Test().Be(1);
            Counter(view).Test().EndWith("1 conflict");
            window.KeyTextInput("hosen");
            Chord(window, Key.Enter, RawInputModifiers.None);
            (view.Result.Text == "first\nchosen\nlast\nold\n").Test().BeTrue();
            (view.Session.Result == view.Result.Text).Test().BeTrue();
            view.Session.UnresolvedConflicts.Test().Be(1);
            view.Target.Test().Be(1);
            RegionsAreWholeLines(view);

            // The typed block has no side left to take, and the next conflict takes its side in its own place.
            view.TakeCurrentRegion(MergeSide.Current).Test().BeTrue();
            (view.Result.Text == "first\nchosen\nlast\nold\n").Test().BeTrue();
            view.Navigate(1);
            var next = Index(view, state => state.Status == MergeRegionStatus.Pending);
            view.Target.Test().Be(next);
            view.TakeCurrentRegion(MergeSide.Incoming).Test().BeTrue();
            view.DiscardCurrentRegion(MergeSide.Current).Test().BeTrue();
            (view.Result.Text == "first\nchosen\nlast\ntheirs\n").Test().BeTrue();
            view.Session.IsComplete.Test().BeTrue();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public void DeleteJoiningLinesAroundAnEmptyConflictLeavesItPending()
    {
        var model = new MergeModel([
            new MergeRegion(MergeRegionKind.Unchanged, "a\n", "a\n", "a\n"),
            new MergeRegion(MergeRegionKind.Conflict, "", "c\n", "i\n"),
            new MergeRegion(MergeRegionKind.Unchanged, "b\n", "b\n", "b\n")], MergeSourceMode.Exact);
        var (window, view) = Standalone(model);
        try
        {
            // Delete at the end of the line before the empty conflict joins the lines around it.
            Focus(window, view, 1);
            Chord(window, Key.Delete, RawInputModifiers.None);
            (view.Result.Text == "ab\n").Test().BeTrue();
            (view.Session.Result == view.Result.Text).Test().BeTrue();
            view.Session.UnresolvedConflicts.Test().Be(1);
            view.Session.Regions[^1].Status.Test().Be(MergeRegionStatus.Pending);
            RegionsAreWholeLines(view);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public void ReplacingASelectionAcrossAnEmptyConflictLeavesItPending()
    {
        var model = new MergeModel([
            new MergeRegion(MergeRegionKind.Unchanged, "a\n", "a\n", "a\n"),
            new MergeRegion(MergeRegionKind.Conflict, "", "c\n", "i\n"),
            new MergeRegion(MergeRegionKind.Unchanged, "b\n", "b\n", "b\n"),
            new MergeRegion(MergeRegionKind.Unchanged, "end\n", "end\n", "end\n")], MergeSourceMode.Exact);
        var (window, view) = Standalone(model);
        try
        {
            // The selection runs from the end of "a" over the conflict's place to the end of "b"; typing replaces it.
            Focus(window, view, 1);
            view.Result.Select(1, 2);
            window.KeyTextInput("X");
            Frame(window);
            (view.Result.Text == "aX\nend\n").Test().BeTrue();
            (view.Session.Result == view.Result.Text).Test().BeTrue();
            view.Session.UnresolvedConflicts.Test().Be(1);
            Index(view, state => state.Status == MergeRegionStatus.Pending).Test().Be(1);
            view.Session.Regions[0].Status.Test().Be(MergeRegionStatus.Edited);
            RegionsAreWholeLines(view);
        }
        finally { window.Close(); }
    }

    [Test]
    public void RegionsThatMoveCountAsChangedEvenWhenTheirNumberStays()
    {
        static MergeModel Model(MergeRegionKind middle) => new([
            new MergeRegion(MergeRegionKind.Unchanged, "a\n", "a\n", "a\n"),
            new MergeRegion(middle, "b\n", "c\n", "i\n"),
            new MergeRegion(MergeRegionKind.Unchanged, "d\n", "d\n", "d\n")], MergeSourceMode.Exact);
        var start = MergeSession.Start(Model(MergeRegionKind.Conflict));

        // Decisions and typing inside one region keep every region where it was.
        MergeEditorView.SameRegions(start, start.Take(1, MergeSide.Current)).Test().BeTrue();
        MergeEditorView.SameRegions(start, start.Edit(1, 1, "typed\n")).Test().BeTrue();
        // The same number of regions, but not the same regions, moves them.
        MergeEditorView.SameRegions(start, MergeSession.Start(Model(MergeRegionKind.Both))).Test().BeFalse();
        MergeEditorView.SameRegions(start, start.Edit(0, 1, "joined\n")).Test().BeFalse();
    }

    [AvaloniaTest]
    public void EachConflictedFileInfersItsOwnIndentation()
    {
        static MergeModel Indented(string indent) => new([
            new MergeRegion(MergeRegionKind.Unchanged, $"class A\n{{\n{indent}void M()\n{indent}{{\n{indent}{indent}x();\n{indent}}}\n",
                $"class A\n{{\n{indent}void M()\n{indent}{{\n{indent}{indent}x();\n{indent}}}\n", $"class A\n{{\n{indent}void M()\n{indent}{{\n{indent}{indent}x();\n{indent}}}\n"),
            new MergeRegion(MergeRegionKind.Conflict, "}\n", "} // current\n", "} // incoming\n")], MergeSourceMode.Exact);
        var (window, view) = Standalone(Indented("  "));
        try
        {
            var result = (CodeEditor)view.Result;
            result.IndentGuides.Layout.Unit.Size.Test().Be(2);
            // A second small file, shown in the same editor, is read again rather than taking the first one's unit.
            view.Show(view.Model! with { Model = Indented("    ") }, MergeSession.Start(Indented("    ")));
            Frame(window);
            result.IndentGuides.Layout.Unit.Size.Test().Be(4);
            // Typing keeps the unit of the text being edited.
            Focus(window, view, 0);
            window.KeyTextInput("  ");
            Frame(window);
            result.IndentGuides.Layout.Unit.Size.Test().Be(4);
        }
        finally { window.Close(); }
    }

    // Every region with text starts a line, a break the session added belonging to the line it ends, and the rows the
    // layout counts are the lines of the result.
    private static void RegionsAreWholeLines(MergeEditorView view)
    {
        foreach (var (start, length) in view.Session.LineSpans)
            if (length > 0) (start == 0 || view.Result.Text[start - 1] == '\n').Test().BeTrue();
        view.Layout.Result.Sum(run => run.Count).Test().Be(MergeLayout.Lines(view.Result.Text));
    }

    [AvaloniaTest]
    public async Task AFocusedGlyphNeverActsOnAnotherRegion()
    {
        using var repo = Playground();
        var window = CreateWindow("dark", 1400, 800);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            var first = Conflicts(view)[0];
            var discard = Action(view, MergeSide.Current, first, "Discard current");
            discard.Focus(NavigationMethod.Tab).Test().BeTrue();
            var before = view.Session.Regions.ToArray();
            Chord(window, Key.Enter, RawInputModifiers.None);
            view.Session.Regions[first].Discarded.Test().BeSequenceEqualTo([MergeSide.Current]);
            // The discarded side's × is gone; the keyboard stays on this conflict, on its take arrow.
            var focused = TopLevel.GetTopLevel(view)!.FocusManager!.GetFocusedElement() as Button;
            focused.Test().NotBeNull();
            Avalonia.Automation.AutomationProperties.GetName(focused!).Test().Be("Take current");
            focused.Test().BeSameAs(Action(view, MergeSide.Current, first, "Take current"));
            Chord(window, Key.Enter, RawInputModifiers.None);
            for (var index = 0; index < before.Length; index++)
                if (index != first) view.Session.Regions[index].Test().BeSameAs(before[index]);
            view.Session.Regions[first].Taken.Test().BeSequenceEqualTo([MergeSide.Current]);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task AnUndoThatRenumbersRegionsReleasesAFocusedGlyph()
    {
        using var repo = Playground();
        // Tall enough that every glyph stays on screen, so the focused button is kept for whatever region its index names.
        var window = CreateWindow("dark", 1400, 2800);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            var conflicts = Conflicts(view);
            // A deletion from the first conflict into the change after it collapses three regions into one.
            var from = view.Session.Spans[conflicts[0]].Start + 2;
            view.Result.Document.Remove(from, view.Session.Spans[conflicts[0] + 2].Start + 2 - from);
            Frame(window);
            var count = view.Session.Regions.Count;
            count.Test().Be(view.Model!.Model.Regions.Count - 2);
            var last = Conflicts(view)[^1];
            var glyph = Action(view, MergeSide.Current, last, "Take current");
            glyph.Focus(NavigationMethod.Tab).Test().BeTrue();

            // The undo brings the regions back, so the glyph's index now names an earlier conflict.
            view.Step(redo: false);
            Frame(window);
            view.Session.Regions.Count.Test().Be(count + 2);
            var focused = TopLevel.GetTopLevel(view)!.FocusManager!.GetFocusedElement();
            (focused is Button { Classes: var classes } && classes.Contains("merge-action")).Test().BeFalse();
            view.Result.TextArea.IsFocused.Test().BeTrue();
        }
        finally { window.Close(); }
    }

    [Test]
    public void HistoryKeepsABoundedNumberOfCharacters()
    {
        var model = new MergeModel([new MergeRegion(MergeRegionKind.Conflict, "base\n", "current\n", "incoming\n")], MergeSourceMode.Exact);
        var start = MergeSession.Start(model);
        var history = new MergeHistory(characterLimit: 20);
        history.Reset(start);
        // Each step keeps its result text, so only the newest steps that fit in the limit stay.
        var sessions = Enumerable.Range(1, 6).Select(count => start.Edit(0, 0, new string('x', 7) + "\n")).ToArray();
        foreach (var session in sessions) history.Push(session);
        history.Characters.Test().BeLessThanOrEqualTo(20);
        history.Undo().Test().BeSameAs(sessions[^2]);
        history.Undo().Test().BeSameAs(sessions[^3]);
        history.Undo().Test().BeNull();
        history.Redo().Test().BeSameAs(sessions[^2]);
        history.Characters.Test().BeLessThanOrEqualTo(20);
    }

    [AvaloniaTest]
    public void TypingInALargeConflictedFileStaysResponsive()
    {
        // About 2 MB: a thousand stretches of forty unchanged lines, each followed by a conflict.
        var regions = new List<MergeRegion>();
        for (var block = 0; block < 1000; block++)
        {
            var unchanged = string.Concat(Enumerable.Range(0, 40).Select(line => $"        public int Value{block}_{line}() => {line}; // padding padding\n"));
            regions.Add(new MergeRegion(MergeRegionKind.Unchanged, unchanged, unchanged, unchanged));
            regions.Add(new MergeRegion(MergeRegionKind.Conflict, $"    var rate{block} = 0.21m;\n", $"    var rate{block} = 0.19m;\n", $"    var rate{block} = 0.25m;\n"));
        }
        var (window, view) = Standalone(new MergeModel(regions, MergeSourceMode.Exact));
        try
        {
            view.Result.Text.Length.Test().BeGreaterThan(2_000_000);
            var conflict = 1001;
            Focus(window, view, view.Session.Spans[conflict].Start + 4);
            window.KeyTextInput("w");
            // The merge's share of a key: the change reaches the document, which maps it to regions, rebuilds the
            // session and its layout, and repaints the decorations, channels, overview and toolbar.
            var handling = new List<double>();
            for (var key = 0; key < 9; key++)
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                view.Result.Document.Insert(view.Result.CaretOffset, "x");
                handling.Add(watch.Elapsed.TotalMilliseconds);
            }
            // The whole key, including the editor's own input handling and a layout pass, for the record.
            var keys = new List<double>();
            for (var key = 0; key < 9; key++)
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                window.KeyTextInput("y");
                keys.Add(watch.Elapsed.TotalMilliseconds);
            }
            TestContext.Out.WriteLine($"Merge handling per key (ms): {Join(handling)}; whole key (ms): {Join(keys)}");
            Median(handling).Test().BeLessThan(KeystrokeBudgetMilliseconds);
            view.Session.Regions[conflict].Status.Test().Be(MergeRegionStatus.Edited);
            (view.Session.Result == view.Result.Text).Test().BeTrue();
        }
        finally { window.Close(); }
    }

    // What the merge may add to one key, measured headless on a 2 MB file with a thousand conflicts.
    private const double KeystrokeBudgetMilliseconds = 50;

    private static double Median(List<double> values) => values.Order().ElementAt(values.Count / 2);

    private static string Join(List<double> values) =>
        string.Join(", ", values.Select(value => value.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)));

    // A line without a final break right before a conflict taken from the current side, and what follows it.
    private static (Window Window, MergeEditorView View) BeforeADecidedConflict(string line, string after = "")
    {
        var regions = new List<MergeRegion>
        {
            new(MergeRegionKind.Unchanged, line, line, line),
            new(MergeRegionKind.Conflict, "", "x\n", "i\n")
        };
        if (after.Length > 0) regions.Add(new MergeRegion(MergeRegionKind.Unchanged, after, after, after));
        var (window, view) = Standalone(new MergeModel(regions, MergeSourceMode.Exact));
        view.Navigate(1);
        view.TakeCurrentRegion(MergeSide.Current).Test().BeTrue();
        string.Equals(view.Result.Text, line + "\nx\n" + after, StringComparison.Ordinal).Test().BeTrue();
        // The conflict starts with the break that ends the line before it, which adds no row of its own.
        view.Layout.Result.Sum(run => run.Count).Test().Be(MergeLayout.Lines(view.Result.Text));
        return (window, view);
    }

    private static void StillPendingAfter(MergeEditorView view, string text)
    {
        string.Equals(view.Result.Text, text, StringComparison.Ordinal).Test().BeTrue();
        string.Equals(view.Session.Result, view.Result.Text, StringComparison.Ordinal).Test().BeTrue();
        view.Session.Regions[1].Status.Test().Be(MergeRegionStatus.Pending);
        view.Session.Regions[1].Taken.SequenceEqual([MergeSide.Current]).Test().BeTrue();
        string.Equals(view.Session.Regions[1].Text, "x\n", StringComparison.Ordinal).Test().BeTrue();
        view.Session.UnresolvedConflicts.Test().Be(1);
        RegionsAreWholeLines(view);
    }

    [AvaloniaTest]
    public void EnterAtTheEndOfAnUnterminatedLineBeforeADecidedConflictAddsALine()
    {
        var (window, view) = BeforeADecidedConflict("a");
        try
        {
            Focus(window, view, 1);
            Chord(window, Key.Enter, RawInputModifiers.None);
            StillPendingAfter(view, "a\n\nx\n");
            view.Result.CaretOffset.Test().Be(2);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public void EnterAtTheEndOfAnIndentedUnterminatedLineBeforeADecidedConflictCarriesTheIndent()
    {
        var (window, view) = BeforeADecidedConflict("    a");
        try
        {
            Focus(window, view, 5);
            Chord(window, Key.Enter, RawInputModifiers.None);
            StillPendingAfter(view, "    a\n    \nx\n");
            view.Result.CaretOffset.Test().Be(10);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public void UndoingAndRedoingEnterBeforeADecidedConflictKeepsTheCaretNearTheLine()
    {
        var (window, view) = BeforeADecidedConflict("a");
        try
        {
            Focus(window, view, 1);
            Chord(window, Key.Enter, RawInputModifiers.None);

            Chord(window, Key.Z, RawInputModifiers.Control);
            string.Equals(view.Result.Text, "a\nx\n", StringComparison.Ordinal).Test().BeTrue();
            string.Equals(view.Session.Result, view.Result.Text, StringComparison.Ordinal).Test().BeTrue();
            view.Session.Regions[0].Status.Test().Be(MergeRegionStatus.Unchanged);
            view.Session.Regions[1].Taken.SequenceEqual([MergeSide.Current]).Test().BeTrue();
            (view.Result.CaretOffset <= 2).Test().BeTrue();

            Chord(window, Key.Z, RawInputModifiers.Control | RawInputModifiers.Shift);
            StillPendingAfter(view, "a\n\nx\n");
            (view.Result.CaretOffset <= 2).Test().BeTrue();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public void PastingALineAtTheEndOfAnUnterminatedLineBeforeADecidedConflict()
    {
        var (window, view) = BeforeADecidedConflict("a");
        try
        {
            Focus(window, view, 1);
            view.Result.TextArea.PerformTextInput("b\n");
            Frame(window);
            StillPendingAfter(view, "ab\n\nx\n");
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public void SeveralChangesInOneOperationAroundADecidedConflictAreAllKept()
    {
        foreach (var ascending in new[] { true, false })
        {
            var (window, view) = BeforeADecidedConflict("a", "tail\n");
            try
            {
                Focus(window, view, 1);
                using (view.Result.Document.RunUpdate())
                {
                    if (ascending) { view.Result.Document.Insert(1, "Z"); view.Result.Document.Insert(5, "T"); }
                    else { view.Result.Document.Insert(4, "T"); view.Result.Document.Insert(1, "Z"); }
                }
                Frame(window);
                string.Equals(view.Result.Text, "aZ\nx\nTtail\n", StringComparison.Ordinal).Test().BeTrue();
                string.Equals(view.Session.Result, view.Result.Text, StringComparison.Ordinal).Test().BeTrue();
                view.Session.Regions[1].Status.Test().Be(MergeRegionStatus.Pending);
                view.Session.UnresolvedConflicts.Test().Be(1);
                RegionsAreWholeLines(view);
            }
            finally { window.Close(); }
        }
    }

    private static void AgreesWithTheDocument(MergeEditorView view, string text)
    {
        string.Equals(view.Result.Text, text, StringComparison.Ordinal).Test().BeTrue();
        string.Equals(view.Session.Result, view.Result.Text, StringComparison.Ordinal).Test().BeTrue();
        RegionsAreWholeLines(view);
    }

    [AvaloniaTest]
    public void EnterBeforeADecidedConflictWithAnEmptyConflictBetweenKeepsTheResultInStep()
    {
        var model = new MergeModel([
            new MergeRegion(MergeRegionKind.Unchanged, "a", "a", "a"),
            new MergeRegion(MergeRegionKind.Conflict, "", "z\n", "w\n"),
            new MergeRegion(MergeRegionKind.Conflict, "", "x\n", "i\n")], MergeSourceMode.Exact);
        var (window, view) = Standalone(model);
        try
        {
            view.Navigate(1);
            view.Navigate(1);
            view.TakeCurrentRegion(MergeSide.Current).Test().BeTrue();
            string.Equals(view.Result.Text, "a\nx\n", StringComparison.Ordinal).Test().BeTrue();
            view.Session.Regions[1].Text.Test().Be("");
            Focus(window, view, 1);
            Chord(window, Key.Enter, RawInputModifiers.None);
            AgreesWithTheDocument(view, "a\n\nx\n");
            view.Session.Regions[2].Status.Test().Be(MergeRegionStatus.Pending);
            view.Session.UnresolvedConflicts.Test().Be(2);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public void DeletingTheBreakAfterTheLineBeforeADecidedConflictJoinsThem()
    {
        var (window, view) = BeforeADecidedConflict("a");
        try
        {
            Focus(window, view, 1);
            Chord(window, Key.Delete, RawInputModifiers.None);
            AgreesWithTheDocument(view, "ax\n");
            view.Session.Regions.Count.Test().Be(1);
            view.Session.Regions[0].Status.Test().Be(MergeRegionStatus.Edited);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public void BackspaceAtTheStartOfTheLineOfADecidedConflictJoinsItWithTheLineBefore()
    {
        var (window, view) = BeforeADecidedConflict("a");
        try
        {
            Focus(window, view, 2);
            Chord(window, Key.Back, RawInputModifiers.None);
            AgreesWithTheDocument(view, "ax\n");
            view.Session.Regions.Count.Test().Be(1);
            view.Session.Regions[0].Status.Test().Be(MergeRegionStatus.Edited);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public void TypingInsideADecidedConflictAndThenAtTheEndOfTheLineBeforeItKeepsWholeLines()
    {
        var (window, view) = BeforeADecidedConflict("a");
        try
        {
            Focus(window, view, 3);
            window.KeyTextInput("y");
            Frame(window);
            AgreesWithTheDocument(view, "a\nxy\n");
            view.Layout.Result.Sum(run => run.Count).Test().Be(MergeLayout.Lines(view.Result.Text));
            Focus(window, view, 1);
            window.KeyTextInput("b");
            Frame(window);
            AgreesWithTheDocument(view, "ab\nxy\n");
            view.Layout.Result.Sum(run => run.Count).Test().Be(MergeLayout.Lines(view.Result.Text));
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public void TheConflictsRowsFollowTheLineBreakAddedBeforeIt()
    {
        var (window, view) = BeforeADecidedConflict("a", "tail\n");
        try
        {
            // The conflict starts with the break that ends "a": one row, right after it.
            view.Layout.Result[0].Test().Be(new MergeRows(1, 1));
            view.Layout.Result[1].Test().Be(new MergeRows(2, 1));
            view.Layout.Result[2].Test().Be(new MergeRows(3, 1));
            Focus(window, view, 1);
            Chord(window, Key.Enter, RawInputModifiers.None);
            AgreesWithTheDocument(view, "a\n\nx\ntail\n");
            view.Layout.Result[0].Test().Be(new MergeRows(1, 2));
            view.Layout.Result[1].Test().Be(new MergeRows(3, 1));
            view.Layout.Result[2].Test().Be(new MergeRows(4, 1));
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public void TypingAtTheEndOfAnUnterminatedLineBeforeADecidedConflictKeepsTheConflictApart()
    {
        var (window, view) = BeforeADecidedConflict("a");
        try
        {
            Focus(window, view, 1);
            view.Target.Test().Be(1);
            window.KeyTextInput("b");
            Frame(window);
            StillPendingAfter(view, "ab\nx\n");
            view.Target.Test().Be(1);
        }
        finally { window.Close(); }
    }

    // A conflict without rows, a pending conflict with a line, and the lines around them.
    private static MergeModel EmptyConflictBeforeAnother() => new([
        new MergeRegion(MergeRegionKind.Unchanged, "first\n", "first\n", "first\n"),
        new MergeRegion(MergeRegionKind.Conflict, "", "current\n", "incoming\n"),
        new MergeRegion(MergeRegionKind.Conflict, "old\n", "mine\n", "theirs\n"),
        new MergeRegion(MergeRegionKind.Unchanged, "end\n", "end\n", "end\n")], MergeSourceMode.Exact);

    [AvaloniaTest]
    public void TypingIntoAnEmptyConflictBeforeAPendingConflictKeepsItPending()
    {
        var clock = new ManualClock();
        var (window, view) = Standalone(EmptyConflictBeforeAnother(), clock);
        try
        {
            view.Result.TextArea.Focus();
            view.Navigate(1);
            view.Result.CaretOffset.Test().Be(6);
            window.KeyTextInput("c");
            Frame(window);
            // The typed line ends with a break the session adds, so the next conflict keeps its own line and stays
            // pending; the caret stays on the typed line.
            AgreesWithTheDocument(view, "first\nc\nold\nend\n");
            view.Result.CaretOffset.Test().Be(7);
            view.Session.UnresolvedConflicts.Test().Be(1);
            view.Session.Regions[2].Status.Test().Be(MergeRegionStatus.Pending);
            view.Session.Regions[2].Taken.Count.Test().Be(0);
            window.KeyTextInput("hosen");
            Frame(window);
            AgreesWithTheDocument(view, "first\nchosen\nold\nend\n");
            view.Session.Regions[2].Status.Test().Be(MergeRegionStatus.Pending);

            // After a pause, Enter is a step of its own.
            clock.Advance(TimeSpan.FromSeconds(2));
            Chord(window, Key.Enter, RawInputModifiers.None);
            AgreesWithTheDocument(view, "first\nchosen\n\nold\nend\n");
            view.Session.Regions[2].Status.Test().Be(MergeRegionStatus.Pending);
            view.Session.UnresolvedConflicts.Test().Be(1);

            Chord(window, Key.Z, RawInputModifiers.Control);
            AgreesWithTheDocument(view, "first\nchosen\nold\nend\n");
            Chord(window, Key.Z, RawInputModifiers.Control);
            AgreesWithTheDocument(view, "first\nold\nend\n");
            view.Session.UnresolvedConflicts.Test().Be(2);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public void TakingAnEmptySideOfTheConflictAfterATypedLineKeepsThatLineWhole()
    {
        // The incoming side deleted the second conflict's line.
        var model = new MergeModel([
            new MergeRegion(MergeRegionKind.Unchanged, "first\n", "first\n", "first\n"),
            new MergeRegion(MergeRegionKind.Conflict, "", "current\n", "incoming\n"),
            new MergeRegion(MergeRegionKind.Conflict, "old\n", "mine\n", ""),
            new MergeRegion(MergeRegionKind.Unchanged, "end\n", "end\n", "end\n")], MergeSourceMode.Exact);
        var (window, view) = Standalone(model);
        try
        {
            Type(window, view, 6, "c");
            AgreesWithTheDocument(view, "first\nc\nold\nend\n");

            Click(window, Action(view, MergeSide.Incoming, 2, "Take incoming"));
            Frame(window);

            AgreesWithTheDocument(view, "first\nc\nend\n");
            view.Result.Document.GetText(view.Result.Document.GetLineByNumber(2)).Test().Be("c");
            view.Session.Regions[2].Taken.Test().BeSequenceEqualTo([MergeSide.Incoming]);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public void AnOperationThatChangesNothingStillFollowsTheCaret()
    {
        var model = new MergeModel([
            new MergeRegion(MergeRegionKind.Conflict, "one\n", "1\n", "uno\n"),
            new MergeRegion(MergeRegionKind.Conflict, "two\n", "2\n", "dos\n")], MergeSourceMode.Exact);
        var (window, view) = Standalone(model);
        try
        {
            Focus(window, view, 2);
            view.Target.Test().Be(0);
            // The selection runs back from "tw" in the second conflict to "e" in the first, with the caret at its start;
            // typing the same text over it moves the caret into the second conflict and changes nothing.
            view.Result.TextArea.Selection = AvaloniaEdit.Editing.Selection.Create(view.Result.TextArea, 6, 2);
            window.KeyTextInput("e\ntw");
            Frame(window);

            (view.Result.Text == "one\ntwo\n").Test().BeTrue();
            view.History.CanUndo.Test().BeFalse();
            view.Result.CaretOffset.Test().Be(6);
            view.Target.Test().Be(1);
        }
        finally { window.Close(); }
    }

    private static MergeModel PlainText(string text) => new(
        [new MergeRegion(MergeRegionKind.Unchanged, text, text, text)], MergeSourceMode.Exact);

    [AvaloniaTest]
    public void EnterAtTheStartOfAnIndentedLineKeepsItsIndent()
    {
        var (window, view) = Standalone(PlainText("    foo\n"));
        try
        {
            Focus(window, view, 0);
            Chord(window, Key.Enter, RawInputModifiers.None);
            AgreesWithTheDocument(view, "\n    foo\n");
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public void EnterInsideAnIndentedLineIndentsTheNewLine()
    {
        var (window, view) = Standalone(PlainText("    foobar\n"));
        try
        {
            Focus(window, view, 7);
            Chord(window, Key.Enter, RawInputModifiers.None);
            AgreesWithTheDocument(view, "    foo\n    bar\n");
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public void EnterInAnEmptyConflictBeforeAnIndentedPendingConflictKeepsItPending()
    {
        var model = new MergeModel([
            new MergeRegion(MergeRegionKind.Unchanged, "first\n", "first\n", "first\n"),
            new MergeRegion(MergeRegionKind.Conflict, "", "current\n", "incoming\n"),
            new MergeRegion(MergeRegionKind.Conflict, "    old\n", "    mine\n", "    theirs\n"),
            new MergeRegion(MergeRegionKind.Unchanged, "end\n", "end\n", "end\n")], MergeSourceMode.Exact);
        var (window, view) = Standalone(model);
        try
        {
            view.Result.TextArea.Focus();
            view.Navigate(1);
            Chord(window, Key.Enter, RawInputModifiers.None);
            AgreesWithTheDocument(view, "first\n\n    old\nend\n");
            view.Session.Regions[2].Status.Test().Be(MergeRegionStatus.Pending);
            string.Equals(view.Session.Regions[2].Text, "    old\n", StringComparison.Ordinal).Test().BeTrue();
            view.Session.UnresolvedConflicts.Test().Be(1);
            view.Result.CaretOffset.Test().Be(7);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public void TabOverLinesAroundAnEmptyConflictLeavesItPending()
    {
        var model = new MergeModel([
            new MergeRegion(MergeRegionKind.Unchanged, "a\n", "a\n", "a\n"),
            new MergeRegion(MergeRegionKind.Conflict, "", "c\n", "i\n"),
            new MergeRegion(MergeRegionKind.Unchanged, "b\n", "b\n", "b\n")], MergeSourceMode.Exact);
        var (window, view) = Standalone(model);
        try
        {
            // Both lines are selected; the empty conflict sits at the start of the second one, where Tab also indents.
            Focus(window, view, 0);
            view.Result.Select(0, 4);
            Chord(window, Key.Tab, RawInputModifiers.None);
            var indent = view.Result.Options.IndentationString;
            AgreesWithTheDocument(view, indent + "a\n" + indent + "b\n");
            view.Session.Regions[1].Status.Test().Be(MergeRegionStatus.Pending);
            view.Session.Regions[1].Text.Test().Be("");
            view.Session.UnresolvedConflicts.Test().Be(1);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public void TabOverSeveralRegionsIsOneUndoStep()
    {
        var model = new MergeModel([
            new MergeRegion(MergeRegionKind.Unchanged, "a\n", "a\n", "a\n"),
            new MergeRegion(MergeRegionKind.Conflict, "x\n", "c\n", "i\n"),
            new MergeRegion(MergeRegionKind.Unchanged, "b\n", "b\n", "b\n")], MergeSourceMode.Exact);
        var (window, view) = Standalone(model);
        try
        {
            Focus(window, view, 0);
            view.Result.Select(0, 6);
            Chord(window, Key.Tab, RawInputModifiers.None);
            var indent = view.Result.Options.IndentationString;
            AgreesWithTheDocument(view, indent + "a\n" + indent + "x\n" + indent + "b\n");
            // One key, one step: a single undo brings every line back.
            Chord(window, Key.Z, RawInputModifiers.Control);
            AgreesWithTheDocument(view, "a\nx\nb\n");
            view.Session.Regions.Count.Test().Be(3);
            view.Session.UnresolvedConflicts.Test().Be(1);
            view.History.CanUndo.Test().BeFalse();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public void SeveralChangesInOneUpdateAroundAnEmptyConflictKeepTheResultInStep()
    {
        // The next key in the conflict typed into and a key in the last line, in one operation.
        var (window, view) = Standalone(EmptyConflictBeforeAnother());
        try
        {
            view.Result.TextArea.Focus();
            view.Navigate(1);
            window.KeyTextInput("c");
            Frame(window);
            AgreesWithTheDocument(view, "first\nc\nold\nend\n");
            using (view.Result.Document.RunUpdate())
            {
                view.Result.Document.Insert(7, "h");
                view.Result.Document.Insert(14, "X");
            }
            Frame(window);
            AgreesWithTheDocument(view, "first\nch\nold\neXnd\n");
            view.Session.Regions[2].Status.Test().Be(MergeRegionStatus.Pending);
            view.Session.Regions[2].Taken.Count.Test().Be(0);
            view.Session.UnresolvedConflicts.Test().Be(1);
        }
        finally { window.Close(); }

        // From the file as Git left it, a key at the conflict's place and one in the last line: the changes map against
        // the text they started from, and the session follows the document.
        (window, view) = Standalone(EmptyConflictBeforeAnother());
        try
        {
            using (view.Result.Document.RunUpdate())
            {
                view.Result.Document.Insert(6, "c");
                view.Result.Document.Insert(12, "X");
            }
            Frame(window);
            string.Equals(view.Result.Text, "first\ncold\neXnd\n", StringComparison.Ordinal).Test().BeTrue();
            string.Equals(view.Session.Result, view.Result.Text, StringComparison.Ordinal).Test().BeTrue();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public void DeletingALineBeforeAPendingConflictAfterAnOpenLineShowsTheBreakTheSessionAdds()
    {
        // "az\nold\n": a line without a break, a change that ends it, then a pending conflict.
        var model = new MergeModel([
            new MergeRegion(MergeRegionKind.Unchanged, "a", "a", "a"),
            new MergeRegion(MergeRegionKind.Current, "", "z\n", ""),
            new MergeRegion(MergeRegionKind.Conflict, "old\n", "mine\n", "theirs\n")], MergeSourceMode.Exact);
        var (window, view) = Standalone(model);
        try
        {
            Focus(window, view, 1);
            view.Result.Select(1, 2);
            Chord(window, Key.Delete, RawInputModifiers.None);
            // The change is left without text, so the conflict follows an open line and the session ends that line.
            AgreesWithTheDocument(view, "a\nold\n");
            view.Result.CaretOffset.Test().Be(1);
            view.Session.Regions[2].Status.Test().Be(MergeRegionStatus.Pending);
            view.Session.Regions[2].Lead.Test().Be(1);
            // Showing that break is part of the deletion, not a step of its own: one undo gives the text as it was.
            Chord(window, Key.Z, RawInputModifiers.Control);
            string.Equals(view.Result.Text, "az\nold\n", StringComparison.Ordinal).Test().BeTrue();
            string.Equals(view.Session.Result, view.Result.Text, StringComparison.Ordinal).Test().BeTrue();
            view.History.CanUndo.Test().BeFalse();
        }
        finally { window.Close(); }
    }

    // A merge editor in a window of its own, showing a model built in memory; typing bursts follow the clock given.
    private static (Window Window, MergeEditorView View) Standalone(MergeModel model, TimeProvider? clock = null)
    {
        var view = new MergeEditorView();
        var window = new Window { Width = 1400, Height = 800, Content = view };
        window.Show();
        var side = new MergeSideInfo("main", "refs/heads/main", "1111111aaaaaaa", "Subject", "Author", "2026-01-01");
        var history = new MergeHistory(clock);
        history.Reset(MergeSession.Start(model));
        view.Show(new ConflictModel("src/File.cs", RepositoryOperationKind.Merge, model, side, side with { Label = "topic", CommitId = "2222222bbbbbbb" },
            new ConflictFingerprint("head", "index", "working")), history);
        Frame(window);
        return (window, view);
    }

    private static void Focus(Window window, MergeEditorView view, int offset)
    {
        Frame(window);
        view.Result.TextArea.Focus().Test().BeTrue();
        view.Result.CaretOffset = offset;
    }

    private static string Counter(MergeEditorView view) => Part<TextBlock>(view, "MergeCounter").Text!;

    private static Button[] Reapply(MergeEditorView view) =>
        [Part<Button>(view, "ReapplyCurrentButton"), Part<Button>(view, "ReapplyBothButton"), Part<Button>(view, "ReapplyIncomingButton")];

    private static int[] Conflicts(MergeEditorView view) =>
        Enumerable.Range(0, view.Session.Regions.Count).Where(index => view.Session.Regions[index].Region.Kind == MergeRegionKind.Conflict).ToArray();

    private static int Index(MergeEditorView view, Func<MergeRegionState, bool> match) =>
        Enumerable.Range(0, view.Session.Regions.Count).Single(index => match(view.Session.Regions[index]));

    private static string RegionText(MergeEditorView view, int region)
    {
        var (start, length) = view.Session.Spans[region];
        return view.Result.Document.GetText(start, length);
    }

    // The channel action for a region, shown on screen and labelled for assistive technology. Only regions on screen
    // have actions, so the result scrolls to the region first when it is out of view.
    private static double Middle(Window window, Control control) =>
        control.TranslatePoint(new Point(0, control.Bounds.Height / 2), window)!.Value.Y;

    // The vertical middle of what a control paints, in window units: the rows holding pixels that differ from the
    // control's most common colour, which is its background.
    internal static double InkMiddle(Window window, Control control)
    {
        var origin = control.TranslatePoint(default, window)!.Value;
        using var frame = window.CaptureRenderedFrame(); using var pixels = frame!.Lock();
        var scaleX = frame.PixelSize.Width / window.ClientSize.Width; var scaleY = frame.PixelSize.Height / window.ClientSize.Height;
        int left = (int)Math.Ceiling(origin.X * scaleX), right = (int)Math.Floor((origin.X + control.Bounds.Width) * scaleX);
        int top = (int)Math.Ceiling(origin.Y * scaleY), bottom = (int)Math.Floor((origin.Y + control.Bounds.Height) * scaleY);
        uint Read(int x, int y) => (uint)System.Runtime.InteropServices.Marshal.ReadInt32(pixels.Address + y * pixels.RowBytes + x * 4);
        var background = Enumerable.Range(top, bottom - top).SelectMany(y => Enumerable.Range(left, right - left).Select(x => Read(x, y)))
            .GroupBy(value => value).OrderByDescending(group => group.Count()).First().Key;
        static int Distance(uint a, uint b) => Math.Abs((int)(a & 0xFF) - (int)(b & 0xFF)) + Math.Abs((int)(a >> 8 & 0xFF) - (int)(b >> 8 & 0xFF)) + Math.Abs((int)(a >> 16 & 0xFF) - (int)(b >> 16 & 0xFF));
        var rows = Enumerable.Range(top, bottom - top).Where(y => Enumerable.Range(left, right - left).Any(x => Distance(Read(x, y), background) > 90)).ToArray();
        rows.Length.Test().BeGreaterThan(0);
        return (rows[0] + rows[^1] + 1) / 2.0 / scaleY;
    }

    private static Button Action(MergeEditorView view, MergeSide side, int region, string name)
    {
        var gutter = Part<MergeGutter>(view, side == MergeSide.Current ? "CurrentGutter" : "IncomingGutter");
        if (gutter.Action(region, name) is null)
        {
            view.Result.ScrollToLine(view.Layout.Result[region].Start);
            Frame((Window)TopLevel.GetTopLevel(view)!);
        }
        var button = gutter.Action(region, name);
        button.Test().NotBeNull();
        Avalonia.Automation.AutomationProperties.GetName(button!).Test().Be(name);
        return button!;
    }

    private static void Type(Window window, MergeEditorView view, int offset, string text)
    {
        Frame(window);
        view.Result.TextArea.Focus().Test().BeTrue();
        view.Result.CaretOffset = offset;
        window.KeyTextInput(text);
        Frame(window);
    }

    private static void Chord(Window window, Key key, RawInputModifiers modifiers)
    {
        window.KeyPress(key, modifiers, PhysicalKey.None, null);
        window.KeyRelease(key, modifiers, PhysicalKey.None, null);
        Frame(window);
    }

    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public void Advance(TimeSpan by) => _now += by;
        public override DateTimeOffset GetUtcNow() => _now;
    }
}
