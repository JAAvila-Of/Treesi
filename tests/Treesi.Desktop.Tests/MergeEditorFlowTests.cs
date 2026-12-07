using System.Text;
using System.Text.RegularExpressions;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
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

/// <summary>Applying a merge result, drafts kept across files and refreshes, outside changes and the operation hints.</summary>
[TestFixture]
public sealed class MergeEditorFlowTests
{
    private static readonly string[] Quiet = ["-c", "commit.gpgSign=false", "-c", "core.hooksPath=", "-c", "core.editor=true"];
    private const string ReadmePath = "README.md";

    [AvaloniaTest]
    public async Task ApplyResolvesAndMovesToTheNextConflict()
    {
        using var repo = TwoFilePlayground();
        var window = CreateWindow("dark", 1400, 800);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            TakeAll(view, MergeSide.Incoming);
            view.Session.IsComplete.Test().BeTrue();
            var result = view.Result.Text;
            var apply = Part<Button>(view, "ApplyMergeButton");
            Avalonia.Controls.ToolTip.GetTip(apply).Test().Be("Write the result to src/Orders.cs and mark it resolved");
            Click(window, apply);
            Frame(window);
            // The inline confirmation names the file, opens beside Apply and starts on Cancel.
            var confirmation = Get<WorkingTreeConfirmation>(window, "MergeWriteConfirmation");
            confirmation.IsPending.Test().BeTrue();
            Get<Control>(window, "MergeWritePanel").IsVisible.Test().BeTrue();
            SaveFrame(window, "merge-apply-confirmation-dark.png");
            confirmation.FindControl<TextBlock>("EffectText")!.Text.Test().Be("Write the result to src/Orders.cs and mark it resolved.");
            window.FocusManager!.GetFocusedElement().Test().Be(confirmation.FindControl<Button>("CancelButton"));
            repo.Git("ls-files", "-u").Contains(OrdersPath, StringComparison.Ordinal).Test().BeTrue();

            Click(window, confirmation.FindControl<Button>("ConfirmButton")!);
            await window.PendingWrite;
            await window.PendingInspection;
            Frame(window);
            repo.Git("ls-files", "-u").Contains(OrdersPath, StringComparison.Ordinal).Test().BeFalse();
            (File.ReadAllText(Path.Combine(repo.Root, OrdersPath)) == result).Test().BeTrue();
            (repo.Git("show", ":" + OrdersPath) == result).Test().BeTrue();
            Get<FileTreeView>(window, "ChangedFiles").SelectedFile!.Path.Test().Be(ReadmePath);
            view.Model!.Path.Test().Be(ReadmePath);
            Drafts(window).HasUnapplied().Test().BeFalse();
            Get<TextBlock>(window, "ConflictBannerText").Text.Test().Be("Merge in progress · 1 conflicted file");
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task DraftSurvivesSwitchingFiles()
    {
        using var repo = TwoFilePlayground();
        var window = CreateWindow("dark", 1400, 800);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            view.Navigate(1);
            view.TakeCurrentRegion(MergeSide.Incoming).Test().BeTrue();
            var first = Conflicts(view)[0];
            var taken = view.Result.Text;
            var caret = view.Result.CaretOffset;
            view.Session.Regions[first].Taken.Test().BeSequenceEqualTo([MergeSide.Incoming]);

            // Another file and back, by selection and by F7 / Shift+F7: the decision is still there and can be undone.
            await SelectFile(window, ReadmePath);
            view.Model!.Path.Test().Be(ReadmePath);
            await SelectFile(window, OrdersPath);
            Frame(window);
            (view.Result.Text == taken).Test().BeTrue();
            view.Session.Regions[first].Taken.Test().BeSequenceEqualTo([MergeSide.Incoming]);
            view.History.CanUndo.Test().BeTrue();
            view.Result.CaretOffset.Test().Be(caret);

            await Press(window, Key.F7);
            view.Model!.Path.Test().Be(ReadmePath);
            await Press(window, Key.F7, RawInputModifiers.Shift);
            view.Model!.Path.Test().Be(OrdersPath);
            (view.Result.Text == taken).Test().BeTrue();
            // The incoming side is taken but the current side is still undecided, so all three conflicts remain.
            view.Session.UnresolvedConflicts.Test().Be(3);
            // A file left without decisions keeps no draft.
            Drafts(window).UnappliedPaths().Test().BeSequenceEqualTo([OrdersPath]);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task OutsideChangeKeepsTheDraftAndBlocksApply()
    {
        using var repo = Playground();
        var window = CreateWindow("dark", 1400, 800);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            var outside = Part<Control>(view, "MergeOutsideNotice");
            var apply = Part<Button>(view, "ApplyMergeButton");

            // Without decisions, a change outside reloads the file silently, once no text is selected in the result.
            var working = File.ReadAllText(Path.Combine(repo.Root, OrdersPath));
            var handResolved = ResolveFirstBlock(working, "        private readonly decimal _taxRate = 0.20m;\n");
            view.Result.Select(0, 9);
            repo.Write(OrdersPath, handResolved);
            await Refresh(window);
            view.Model!.Model.Mode.Test().Be(MergeSourceMode.Exact);
            view.Result.Select(0, 0);
            Dispatcher.UIThread.RunJobs();
            await window.PendingRecentChanges;
            await window.PendingInspection;
            Frame(window);
            view.Model!.Model.Mode.Test().Be(MergeSourceMode.MarkersOnly);
            outside.IsVisible.Test().BeFalse();
            view.Result.Text.Contains("_taxRate = 0.20m;", StringComparison.Ordinal).Test().BeTrue();

            // With decisions, a change outside keeps them on screen, says so and holds Apply until Reload.
            TakeAll(view, MergeSide.Current);
            var draft = view.Result.Text;
            apply.IsEnabled.Test().BeTrue();
            repo.Write(OrdersPath, OrdersCurrent);
            await Refresh(window);
            (view.Result.Text == draft).Test().BeTrue();
            outside.IsVisible.Test().BeTrue();
            view.OutsideChange.Test().BeTrue();
            apply.IsEnabled.Test().BeFalse();
            Avalonia.Controls.ToolTip.GetTip(apply).Test().Be("This file changed outside Treesi. Reload it before applying");
            Drafts(window).HasUnapplied().Test().BeTrue();
            outside.Bounds.Height.Test().BeLessThanOrEqualTo(25);
            SaveFrame(window, "merge-outside-change-dark.png");

            Click(window, Part<Button>(view, "MergeReloadButton"));
            await window.PendingInspection;
            Frame(window);
            (view.Result.Text == OrdersCurrent).Test().BeTrue();
            outside.IsVisible.Test().BeFalse();
            view.History.CanUndo.Test().BeFalse();
            Drafts(window).HasUnapplied().Test().BeFalse();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task DraftOutlivesAResolutionOrAbortOutsideTreesi()
    {
        // Resolved outside: the file is no longer conflicted, but the decisions stay on screen with the notice.
        using (var repo = Playground())
        {
            var window = CreateWindow("dark", 1400, 800);
            try
            {
                await OpenConflict(window, repo);
                var view = Get<MergeEditorView>(window, "MergeEditor");
                view.Navigate(1);
                view.TakeCurrentRegion(MergeSide.Incoming);
                var draft = view.Result.Text;
                repo.Write(OrdersPath, OrdersIncoming);
                repo.Git("add", "--", OrdersPath);
                await Refresh(window);
                repo.Git("ls-files", "-u").Test().Be("");
                view.IsEffectivelyVisible.Test().BeTrue();
                view.Model!.Path.Test().Be(OrdersPath);
                (view.Result.Text == draft).Test().BeTrue();
                Part<Control>(view, "MergeOutsideNotice").IsVisible.Test().BeTrue();
                Part<Button>(view, "ApplyMergeButton").IsEnabled.Test().BeFalse();
                Drafts(window).UnappliedPaths().Test().BeSequenceEqualTo([OrdersPath]);
                // Reload drops the decisions and shows the file as it is now.
                Click(window, Part<Button>(view, "MergeReloadButton"));
                await window.PendingInspection;
                Frame(window);
                view.IsVisible.Test().BeFalse();
                Drafts(window).HasUnapplied().Test().BeFalse();
            }
            finally { window.Close(); }
        }

        // Aborted outside: the file leaves the list, yet its decisions are kept and closing still asks about them.
        using (var repo = Playground())
        {
            var window = CreateWindow("dark", 1400, 800);
            try
            {
                await OpenConflict(window, repo);
                var view = Get<MergeEditorView>(window, "MergeEditor");
                view.Navigate(1);
                view.TakeCurrentRegion(MergeSide.Incoming);
                repo.Git([.. Quiet, "merge", "--abort"]);
                await Refresh(window);
                Get<TextBlock>(window, "ConflictBannerText").IsEffectivelyVisible.Test().BeFalse();
                Drafts(window).UnappliedPaths().Test().BeSequenceEqualTo([OrdersPath]);
                UserCloses(window).Test().BeTrue();
                Get<Control>(window, "DiscardDraftsPanel").IsVisible.Test().BeTrue();
            }
            finally { window.Close(); }
        }
    }

    [AvaloniaTest]
    public async Task CtrlFFindsInsideTheMergeEditor()
    {
        using var repo = Playground();
        var window = CreateWindow("dark", 1400, 800);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            var search = Get<TextBox>(window, "DiffSearch");
            var status = Get<TextBlock>(window, "OperationStatus");
            search.IsEnabled.Test().BeTrue();
            Get<Button>(window, "FindNextButton").IsEnabled.Test().BeTrue();
            search.PlaceholderText.Test().Be("Find in merge…");
            AutomationProperties.GetName(search).Test().Be("Find text in the merge editor");

            await Press(window, Key.F, RawInputModifiers.Control);
            search.IsKeyboardFocusWithin.Test().BeTrue();
            search.Text = "Total(";
            await Press(window, Key.Enter);
            view.Result.SelectedText.Test().Be("Total(");
            status.Text.Test().Be("Match selected in merge");

            search.Focus();
            search.Text = "no such text anywhere";
            await Press(window, Key.Enter);
            status.Text.Test().Be("Text not found in the merge");

            // Leaving the editor gives the field back to the diff.
            // A live refresh waits while text is selected in the result, so the match is released first.
            view.Result.TextArea.ClearSelection();
            repo.Write(OrdersPath, OrdersIncoming);
            repo.Git("add", "--", OrdersPath);
            await Refresh(window);
            await Settled(window);
            view.IsVisible.Test().BeFalse();
            search.PlaceholderText.Test().Be("Find in diff…");
            AutomationProperties.GetName(search).Test().Be("Find text in diff");
        }
        finally { await Settled(window); window.Close(); }
    }

    [AvaloniaTest]
    public async Task FindSelectionDoesNotHoldBackLiveRefresh()
    {
        using var repo = Playground();
        var window = CreateWindow("dark", 1400, 800);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            view.Find("Total(", backwards: false).Test().BeTrue();
            view.Result.SelectionLength.Test().BeGreaterThan(0);
            view.HasUserSelection.Test().BeFalse();

            var working = File.ReadAllText(Path.Combine(repo.Root, OrdersPath));
            repo.Write(OrdersPath, ResolveFirstBlock(working, "        private readonly decimal _taxRate = 0.20m;\n"));
            await Refresh(window);
            await Settled(window);
            view.Model!.Model.Mode.Test().Be(MergeSourceMode.MarkersOnly);
            view.Result.Text.Contains("_taxRate = 0.20m;", StringComparison.Ordinal).Test().BeTrue();
        }
        finally { await Settled(window); window.Close(); }
    }

    [AvaloniaTest]
    public async Task UserSelectionAfterFindHoldsBackLiveRefresh()
    {
        using var repo = Playground();
        var window = CreateWindow("dark", 1400, 800);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            view.Find("Total(", backwards: false).Test().BeTrue();
            view.Result.TextArea.Focus();
            Frame(window);
            await Press(window, Key.Right, RawInputModifiers.Shift);
            view.HasUserSelection.Test().BeTrue();
            var before = view.Result.Text;

            var working = File.ReadAllText(Path.Combine(repo.Root, OrdersPath));
            repo.Write(OrdersPath, ResolveFirstBlock(working, "        private readonly decimal _taxRate = 0.20m;\n"));
            await Refresh(window);
            view.Model!.Model.Mode.Test().Be(MergeSourceMode.Exact);
            (view.Result.Text == before).Test().BeTrue();

            // Once the selection is released the refresh goes on.
            view.Result.TextArea.ClearSelection();
            await Refresh(window);
            await Settled(window);
            view.Model!.Model.Mode.Test().Be(MergeSourceMode.MarkersOnly);
        }
        finally { await Settled(window); window.Close(); }
    }

    [AvaloniaTest]
    public async Task FindResumesARefreshAUserSelectionHeldBack()
    {
        using var repo = Playground();
        var window = CreateWindow("dark", 1400, 800);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            var search = Get<TextBox>(window, "DiffSearch");
            search.Text = "Total(";
            view.Result.TextArea.Focus();
            Frame(window);
            await Press(window, Key.Right, RawInputModifiers.Shift);
            view.HasUserSelection.Test().BeTrue();

            var working = File.ReadAllText(Path.Combine(repo.Root, OrdersPath));
            repo.Write(OrdersPath, ResolveFirstBlock(working, "        private readonly decimal _taxRate = 0.20m;\n"));
            await Refresh(window);
            view.Model!.Model.Mode.Test().Be(MergeSourceMode.Exact);

            // F3 replaces the person's selection with a match, which holds nothing back, so the deferred refresh runs.
            search.Focus();
            await Press(window, Key.F3);
            view.Result.SelectedText.Test().Be("Total(");
            view.HasUserSelection.Test().BeFalse();
            await Settled(window);
            view.Model!.Model.Mode.Test().Be(MergeSourceMode.MarkersOnly);
            view.Result.Text.Contains("_taxRate = 0.20m;", StringComparison.Ordinal).Test().BeTrue();
        }
        finally { await Settled(window); window.Close(); }
    }

    [AvaloniaTest]
    public async Task F3AndShiftF3FindInsideTheMergeEditor()
    {
        using var repo = Playground();
        var window = CreateWindow("dark", 1400, 800);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            var search = Get<TextBox>(window, "DiffSearch");
            var status = Get<TextBlock>(window, "OperationStatus");
            search.Text = "Total(";

            await Press(window, Key.F3);
            view.Result.SelectedText.Test().Be("Total(");
            status.Text.Test().Be("Match selected in merge");
            await Press(window, Key.F3);
            view.IncomingSide.SelectedText.Test().Be("Total(");
            await Press(window, Key.F3, RawInputModifiers.Shift);
            view.Result.SelectedText.Test().Be("Total(");
            await Press(window, Key.F3, RawInputModifiers.Shift);
            view.CurrentSide.SelectedText.Test().Be("Total(");
            view.Result.TextArea.ClearSelection();
        }
        finally { await Settled(window); window.Close(); }
    }

    [AvaloniaTest]
    public async Task F3InTheResultEditorRunsTheWindowsFind()
    {
        using var repo = Playground();
        var window = CreateWindow("dark", 1400, 800);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            var status = Get<TextBlock>(window, "OperationStatus");
            Get<TextBox>(window, "DiffSearch").Text = "Total(";
            view.Result.TextArea.Focus();
            Frame(window);

            await Press(window, Key.F3);
            status.Text.Test().Be("Match selected in merge");
            view.Result.SelectedText.Test().Be("Total(");
            await Press(window, Key.F3);
            view.IncomingSide.SelectedText.Test().Be("Total(");
            await Press(window, Key.F3, RawInputModifiers.Shift);
            view.Result.SelectedText.Test().Be("Total(");
            view.Result.TextArea.IsKeyboardFocusWithin.Test().BeTrue();
            view.HasUserSelection.Test().BeFalse();
            view.Result.TextArea.ClearSelection();
        }
        finally { await Settled(window); window.Close(); }
    }

    [AvaloniaTest]
    public async Task CtrlFInTheResultEditorFocusesTheWindowsSearch()
    {
        using var repo = Playground();
        var window = CreateWindow("dark", 1400, 800);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            view.Result.TextArea.Focus();
            Frame(window);

            await Press(window, Key.F, RawInputModifiers.Control);
            Get<TextBox>(window, "DiffSearch").IsKeyboardFocusWithin.Test().BeTrue();
            (view.Result.SearchPanel is null || !view.Result.SearchPanel.IsOpened).Test().BeTrue();
        }
        finally { await Settled(window); window.Close(); }
    }

    [AvaloniaTest]
    public async Task CtrlShiftFInTheResultEditorStillTogglesFocusMode()
    {
        using var repo = Playground();
        var window = CreateWindow("dark", 1400, 800);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            view.Result.TextArea.Focus();
            Frame(window);
            var before = view.Result.Text;

            await Press(window, Key.F, RawInputModifiers.Control | RawInputModifiers.Shift);
            Get<TextBox>(window, "DiffSearch").IsKeyboardFocusWithin.Test().BeFalse();
            (view.Result.SearchPanel is null || !view.Result.SearchPanel.IsOpened).Test().BeTrue();
            (view.Result.Text == before).Test().BeTrue();
        }
        finally { await Settled(window); window.Close(); }
    }

    [AvaloniaTest]
    public async Task F3InASidePaneKeepsTheFocusThere()
    {
        using var repo = Playground();
        var window = CreateWindow("dark", 1400, 800);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            Get<TextBox>(window, "DiffSearch").Text = "Total(";
            view.CurrentSide.TextArea.Focus();
            Frame(window);

            await Press(window, Key.F3);
            Get<TextBlock>(window, "OperationStatus").Text.Test().Be("Match selected in merge");
            (view.CurrentSide.TextArea.IsKeyboardFocusWithin || view.Result.TextArea.IsKeyboardFocusWithin || view.IncomingSide.TextArea.IsKeyboardFocusWithin).Test().BeTrue();
            Get<TextBox>(window, "DiffSearch").IsKeyboardFocusWithin.Test().BeFalse();
            view.Result.TextArea.ClearSelection();
        }
        finally { await Settled(window); window.Close(); }
    }

    [AvaloniaTest]
    public async Task DraftSurvivesSwitchingRepositoryTabs()
    {
        using var repo = Playground();
        using var other = new GitFixture();
        var window = CreateWindow("dark", 1400, 800);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            view.Navigate(1);
            Decide(view, MergeSide.Incoming);
            var draft = view.Result.Text;
            var first = Conflicts(view)[0];

            await window.OpenRepositoryAsync(other.Root);
            await Settled(window);
            var tabs = Get<TabStrip>(window, "RepositoryTabs");
            tabs.Items.Count.Test().Be(2);
            // Drafts belong to their own tab.
            Drafts(window).HasUnapplied().Test().BeFalse();

            tabs.SelectedIndex = 0;
            await Settled(window);
            // The tab comes back in its saved view; Recent changes reads the working tree again.
            Click(window, Get<Button>(window, "RecentChangesButton"));
            await Settled(window);
            await SelectFile(window, OrdersPath);
            Frame(window);
            view.Model!.Path.Test().Be(OrdersPath);
            (view.Result.Text == draft).Test().BeTrue();
            view.Session.Regions[first].Taken.Test().BeSequenceEqualTo([MergeSide.Incoming]);
            view.History.CanUndo.Test().BeTrue();
            Drafts(window).UnappliedPaths().Test().BeSequenceEqualTo([OrdersPath]);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task ApplyAfterAnOutsideEditShowsTheNoticeAndWritesNothing()
    {
        using var repo = Playground();
        var window = CreateWindow("dark", 1400, 800);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            TakeAll(view, MergeSide.Incoming);
            var draft = view.Result.Text;
            Click(window, Part<Button>(view, "ApplyMergeButton"));
            Frame(window);
            var confirmation = Get<WorkingTreeConfirmation>(window, "MergeWriteConfirmation");
            confirmation.IsPending.Test().BeTrue();
            // Edited by another tool after the conflict was read, while the confirmation waits.
            var edited = File.ReadAllText(Path.Combine(repo.Root, OrdersPath)) + "// edited elsewhere\n";
            repo.Write(OrdersPath, edited);
            Click(window, confirmation.FindControl<Button>("ConfirmButton")!);
            await window.PendingWrite;
            Frame(window);
            (File.ReadAllText(Path.Combine(repo.Root, OrdersPath)) == edited).Test().BeTrue();
            repo.Git("ls-files", "-u").Contains(OrdersPath, StringComparison.Ordinal).Test().BeTrue();
            Get<Control>(window, "MergeWritePanel").IsVisible.Test().BeFalse();
            Part<Control>(view, "MergeOutsideNotice").IsVisible.Test().BeTrue();
            Part<Button>(view, "ApplyMergeButton").IsEnabled.Test().BeFalse();
            Get<TextBlock>(window, "OperationStatus").Text.Test().Be("This file changed outside Treesi. Reload it to review the latest version.");
            (view.Result.Text == draft).Test().BeTrue();
            Drafts(window).HasUnapplied().Test().BeTrue();

            Click(window, Part<Button>(view, "MergeReloadButton"));
            await window.PendingInspection;
            Frame(window);
            Part<Control>(view, "MergeOutsideNotice").IsVisible.Test().BeFalse();
            view.Result.Text.Contains("// edited elsewhere", StringComparison.Ordinal).Test().BeTrue();
            Drafts(window).HasUnapplied().Test().BeFalse();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task ClosingTheWindowWithDraftsCanDiscardThem()
    {
        using var repo = Playground();
        var window = CreateWindow("dark", 1400, 800);
        var closed = false;
        window.Closed += (_, _) => closed = true;
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            view.Navigate(1);
            view.TakeCurrentRegion(MergeSide.Incoming);
            var working = File.ReadAllText(Path.Combine(repo.Root, OrdersPath));
            UserCloses(window).Test().BeTrue();
            Frame(window);
            closed.Test().BeFalse();
            Click(window, Get<Button>(window, "DiscardDraftsButton"));
            Dispatcher.UIThread.RunJobs();
            closed.Test().BeTrue();
            window.ActiveMergeDrafts.HasUnapplied().Test().BeFalse();
            // Discarding drops the decisions only; the file is left as Git wrote it.
            (File.ReadAllText(Path.Combine(repo.Root, OrdersPath)) == working).Test().BeTrue();
        }
        finally { if (!closed) window.Close(); }
    }

    [AvaloniaTest]
    public async Task MarkersOnlyModeKeepsTheUsersEdits()
    {
        using var repo = Playground();
        var handResolved = ResolveFirstBlock(File.ReadAllText(Path.Combine(repo.Root, OrdersPath)), "        private readonly decimal _taxRate = 0.20m; // agreed\n");
        repo.Write(OrdersPath, handResolved);
        var window = CreateWindow("light", 1400, 800);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            view.Model!.Model.Mode.Test().Be(MergeSourceMode.MarkersOnly);
            var notice = Part<Control>(view, "MergeModeNotice");
            notice.IsEffectivelyVisible.Test().BeTrue();
            notice.FindDescendantOfType<TextBlock>()!.Text.Test().Be("Edited outside Treesi: only remaining conflict markers are tracked.");
            // One thin line, inside the editor, above the panes.
            notice.Bounds.Height.Test().BeLessThanOrEqualTo(25);
            // The result is the working file as the person left it; each remaining block shows its base until decided.
            (view.Result.Text == WithBases(handResolved)).Test().BeTrue();
            view.Session.UnresolvedConflicts.Test().Be(2);
            SaveFrame(window, "merge-markers-only-light.png");

            TakeAll(view, MergeSide.Incoming);
            var result = view.Result.Text;
            result.Contains("_taxRate = 0.20m; // agreed", StringComparison.Ordinal).Test().BeTrue();
            await ConfirmApply(window, view);
            (File.ReadAllText(Path.Combine(repo.Root, OrdersPath)) == result).Test().BeTrue();
            repo.Git("ls-files", "-u").Test().Be("");
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task ClosingTheTabWithDraftsAsks()
    {
        using var repo = Playground();
        var window = CreateWindow("dark", 1400, 800);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            view.Navigate(1);
            view.TakeCurrentRegion(MergeSide.Incoming);
            var draft = view.Result.Text;
            var tabs = Get<TabStrip>(window, "RepositoryTabs");
            var panel = Get<Control>(window, "DiscardDraftsPanel");

            Click(window, CloseButton(tabs));
            Frame(window);
            panel.IsVisible.Test().BeTrue();
            SaveFrame(window, "merge-discard-drafts-dark.png");
            Get<TextBlock>(window, "DiscardDraftsSummary").Text!.Contains(OrdersPath, StringComparison.Ordinal).Test().BeTrue();
            window.FocusManager!.GetFocusedElement().Test().Be(Get<Button>(window, "KeepDraftsButton"));
            tabs.Items.Count.Test().Be(1);
            // Keep editing leaves the tab and its decisions as they were.
            Click(window, Get<Button>(window, "KeepDraftsButton"));
            Frame(window);
            panel.IsVisible.Test().BeFalse();
            tabs.Items.Count.Test().Be(1);
            (view.Result.Text == draft).Test().BeTrue();

            // Closing the window from its title bar asks the same question instead of closing.
            UserCloses(window).Test().BeTrue();
            Frame(window);
            panel.IsVisible.Test().BeTrue();
            window.IsVisible.Test().BeTrue();
            Click(window, Get<Button>(window, "KeepDraftsButton"));
            Frame(window);

            // Ctrl+W asks too; Discard closes the tab and drops the decisions.
            await Press(window, Key.W, RawInputModifiers.Control);
            panel.IsVisible.Test().BeTrue();
            Click(window, Get<Button>(window, "DiscardDraftsButton"));
            Frame(window);
            panel.IsVisible.Test().BeFalse();
            tabs.Items.Count.Test().Be(0);
            // Nothing is left to lose, so the window closes without asking.
            UserCloses(window).Test().BeFalse();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task RebaseShowsContinueHintWhenDone()
    {
        using var repo = RebasePlayground();
        var window = CreateWindow("dark", 1400, 800);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            view.Model!.Operation.Test().Be(RepositoryOperationKind.Rebase);
            // Whole-file resolution works during a rebase too.
            Part<Button>(view, "AcceptCurrentButton").IsEnabled.Test().BeTrue();
            Part<Button>(view, "AcceptIncomingButton").IsEnabled.Test().BeTrue();
            var copy = Get<Button>(window, "CopyContinueButton");
            copy.IsVisible.Test().BeFalse();
            TakeAll(view, MergeSide.Incoming);
            var result = view.Result.Text;
            await ConfirmApply(window, view);
            (File.ReadAllText(Path.Combine(repo.Root, OrdersPath)) == result).Test().BeTrue();
            repo.Git("ls-files", "-u").Test().Be("");

            Get<TextBlock>(window, "ConflictBannerText").Text.Test().Be("All conflicts resolved · run git rebase --continue");
            Get<Button>(window, "ReviewConflictsButton").IsVisible.Test().BeFalse();
            copy.IsEffectivelyVisible.Test().BeTrue();
            SaveFrame(window, "merge-continue-hint-dark.png");
            Click(window, copy);
            await window.PendingCopy;
            (await window.Clipboard!.TryGetTextAsync()).Test().Be("git rebase --continue");
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task BannerRemembersConflictsAcrossSessions()
    {
        using var repo = RebasePlayground();
        // Resolved in a terminal, then opened in a window that never saw the conflict: the operation's own state tells.
        repo.Git("add", "--", OrdersPath);
        var window = CreateWindow("dark", 1400, 800);
        try
        {
            await OpenRecent(window, repo);
            Get<TextBlock>(window, "ConflictBannerText").Text.Test().Be("All conflicts resolved · run git rebase --continue");
            Get<Button>(window, "CopyContinueButton").IsEffectivelyVisible.Test().BeTrue();
        }
        finally { await Settled(window); window.Close(); }
    }

    [AvaloniaTest]
    public async Task RebaseResolvedBeforeOpeningDoesNotClaimResolvedConflicts()
    {
        using var repo = RebasePlayground();
        // Resolved in a terminal before Treesi saw the conflict, with no record of it left in the operation's state:
        // Treesi only knows none is left.
        repo.Write(OrdersPath, OrdersCurrent);
        repo.Git("add", "--", OrdersPath);
        var message = Path.Combine(repo.Root, repo.Git("rev-parse", "--git-path", "MERGE_MSG").Trim());
        File.WriteAllLines(message, File.ReadAllLines(message).Where(line => !line.StartsWith('#')));
        var window = CreateWindow("dark", 1400, 800);
        try
        {
            await OpenRecent(window, repo);
            Get<TextBlock>(window, "ConflictBannerText").Text.Test().Be("No conflicts left · run git rebase --continue");
            Get<Button>(window, "CopyContinueButton").IsEffectivelyVisible.Test().BeTrue();
        }
        finally { await Settled(window); window.Close(); }
    }

    [Test]
    public void DraftsAreKeptPerWorktreeFileAndConflict()
    {
        var store = new MergeDraftStore();
        var model = Model("src/a.cs", "fingerprint-1");
        var history = new MergeHistory();
        history.Reset(MergeSession.Start(model.Model));
        store.Save(@"C:\repo", model, history);
        store.TryGet(@"C:\repo", "src/a.cs", model.Fingerprint, out var found).Test().BeTrue();
        ReferenceEquals(found, history).Test().BeTrue();
        // Another reading of the conflict is another conflict; another file or working tree has no draft.
        store.TryGet(@"C:\repo", "src/a.cs", Model("src/a.cs", "fingerprint-2").Fingerprint, out _).Test().BeFalse();
        store.TryGet(@"C:\repo", "src/b.cs", model.Fingerprint, out _).Test().BeFalse();
        store.TryGet(@"C:\other", "src/a.cs", model.Fingerprint, out _).Test().BeFalse();
        store.TryGet(@"C:\repo", "SRC/a.cs", model.Fingerprint, out _).Test().BeFalse();
        store.TryGet(@"c:\REPO", "src/a.cs", model.Fingerprint, out _).Test().Be(OperatingSystem.IsWindows());

        // Unapplied means something to undo.
        store.HasUnapplied(@"C:\repo").Test().BeFalse();
        history.Push(history.Current!.Take(0, MergeSide.Incoming));
        store.HasUnapplied(@"C:\repo").Test().BeTrue();
        store.HasUnapplied(@"C:\other").Test().BeFalse();
        store.HasUnapplied().Test().BeTrue();
        store.UnappliedPaths().Test().BeSequenceEqualTo(["src/a.cs"]);
        store.Remove(@"C:\repo", "src/a.cs");
        store.HasUnapplied(@"C:\repo").Test().BeFalse();
    }

    // Resolves every conflict by stepping through the changes and conflicts and taking one side in each.
    private static void TakeAll(MergeEditorView view, MergeSide side)
    {
        var stops = view.Session.Regions.Count(state => state.Region.Kind != MergeRegionKind.Unchanged);
        for (var step = 0; step < stops; step++)
        {
            view.Navigate(1);
            Decide(view, side);
        }
        view.Session.IsComplete.Test().BeTrue();
    }

    // Takes a side of the current region; a conflict also needs the other side discarded before it counts as resolved.
    private static void Decide(MergeEditorView view, MergeSide side)
    {
        view.TakeCurrentRegion(side).Test().BeTrue();
        if (view.Target is { } region && view.Session.Regions[region].Region.Kind == MergeRegionKind.Conflict)
            view.DiscardCurrentRegion(side == MergeSide.Current ? MergeSide.Incoming : MergeSide.Current).Test().BeTrue();
    }

    private static async Task ConfirmApply(MainWindow window, MergeEditorView view)
    {
        Click(window, Part<Button>(view, "ApplyMergeButton"));
        Frame(window);
        var confirmation = Get<WorkingTreeConfirmation>(window, "MergeWriteConfirmation");
        confirmation.IsPending.Test().BeTrue();
        Click(window, confirmation.FindControl<Button>("ConfirmButton")!);
        await window.PendingWrite;
        await window.PendingInspection;
        Frame(window);
    }

    // A live refresh, as returning to the window starts it.
    private static async Task Refresh(MainWindow window)
    {
        window.Activate();
        Dispatcher.UIThread.RunJobs();
        await window.PendingRecentChanges;
        await window.PendingInspection;
        Frame(window);
    }

    // Lets the loads an open or a tab switch started finish, so nothing runs Git in the fixture during cleanup.
    private static async Task Settled(MainWindow window)
    {
        Dispatcher.UIThread.RunJobs();
        await window.PendingInspection;
        await window.PendingOperationCheck;
        await window.PendingRecentChanges;
        await window.PendingGraphReferences;
        await window.PendingGraphColumn;
        await window.PendingConflictConfirmation;
        await (window.PendingConflictTally ?? Task.CompletedTask);
        await window.PendingCancelledTallies;
        await window.PendingInspection;
        Frame(window);
    }

    private static async Task Press(MainWindow window, Key key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        Dispatcher.UIThread.RunJobs();
        window.KeyPress(key, modifiers, PhysicalKey.None, null);
        window.KeyRelease(key, modifiers, PhysicalKey.None, null);
        Dispatcher.UIThread.RunJobs();
        await window.PendingInspection;
        Frame(window);
    }

    // What the title bar's close button does: the platform asks the window through its closing handler, which may
    // cancel. True when it cancelled. The handler is not public, so it is reached the way the platform reaches it.
    private static bool UserCloses(Window window) =>
        (bool)typeof(Window).GetMethod("HandleClosing", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(window, [WindowCloseReason.WindowClosing])!;

    private static Button CloseButton(TabStrip tabs) =>
        tabs.ContainerFromIndex(0)!.GetVisualDescendants().OfType<Button>().Single(button => button.Content as string == "×");

    private static MergeDraftStore Drafts(MainWindow window) =>
        window.ActiveMergeDrafts;

    private static int[] Conflicts(MergeEditorView view) =>
        Enumerable.Range(0, view.Session.Regions.Count).Where(index => view.Session.Regions[index].Region.Kind == MergeRegionKind.Conflict).ToArray();

    // Replaces the first conflict block Git wrote with the given text, as a person editing the file would.
    private static string ResolveFirstBlock(string text, string resolution)
    {
        var start = text.IndexOf("<<<<<<<", StringComparison.Ordinal);
        var close = text.IndexOf(">>>>>>>", start, StringComparison.Ordinal);
        var end = text.IndexOf('\n', close) + 1;
        return text[..start] + resolution + text[end..];
    }

    [AvaloniaTest]
    public async Task LiveRefreshOfAnUnchangedConflictReadsOnlyItsFingerprint()
    {
        using var repo = Playground();
        var merge = new CountingMerge(new Treesi.Git.GitInspector());
        var window = CreateWindow("dark", 1400, 800, merge: merge);
        try
        {
            await OpenConflict(window, repo);
            var shown = window.ShownConflictModel;
            shown.Test().NotBeNull();
            var models = merge.Models;

            await Refresh(window);
            merge.Fingerprints.Test().BePositive();
            merge.Models.Test().Be(models);
            window.ShownConflictModel.Test().BeSameAs(shown);

            // A file changed outside moves the fingerprint, so the model is read again.
            var working = File.ReadAllText(Path.Combine(repo.Root, OrdersPath));
            repo.Write(OrdersPath, ResolveFirstBlock(working, "        private readonly decimal _taxRate = 0.20m;\n"));
            await Refresh(window);
            merge.Models.Test().BeGreaterThan(models);
            window.ShownConflictModel!.Fingerprint.Test().NotBe(shown!.Fingerprint);
        }
        finally { await Settled(window); window.Close(); }
    }

    [Platform(Include = "Win")]
    [AvaloniaTest]
    public async Task LiveRefreshKeepsTheEditorWhileTheFileIsLocked()
    {
        using var repo = Playground();
        var merge = new CountingMerge(new Treesi.Git.GitInspector());
        var window = CreateWindow("dark", 1400, 800, merge: merge);
        try
        {
            await OpenConflict(window, repo);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            var status = Get<TextBlock>(window, "OperationStatus");
            view.Navigate(1);
            view.TakeCurrentRegion(MergeSide.Incoming).Test().BeTrue();
            var draft = view.Result.Text;
            var shown = window.ShownConflictModel;
            var models = merge.Models;

            using (new FileStream(Path.Combine(repo.Root, OrdersPath), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                // Each change while the file is held open checks it once more and keeps the editor, its draft and no error.
                for (var change = 0; change < 2; change++)
                {
                    await Refresh(window);
                    await Settled(window);
                    window.ShownConflictModel.Test().BeSameAs(shown);
                    (view.Result.Text == draft).Test().BeTrue();
                    view.OutsideChange.Test().BeFalse();
                    Drafts(window).HasUnapplied().Test().BeTrue();
                    status.Text.Test().Be("Live · the file is in use by another program");
                    merge.Models.Test().Be(models);
                }
            }

            // Free again and changed, the file is followed as usual: the draft stays and the change outside is announced.
            var working = File.ReadAllText(Path.Combine(repo.Root, OrdersPath));
            repo.Write(OrdersPath, ResolveFirstBlock(working, "        private readonly decimal _taxRate = 0.20m;\n"));
            await Refresh(window);
            await Settled(window);
            (view.Result.Text == draft).Test().BeTrue();
            view.OutsideChange.Test().BeTrue();
            status.Text.Test().Be("This file changed outside Treesi. Reload it to review the latest version.");
        }
        finally { await Settled(window); window.Close(); }
    }

    [AvaloniaTest]
    public async Task NextConflictIsReadAheadAndOpensWithoutAnotherRead()
    {
        using var repo = TwoFilePlayground();
        var merge = new CountingMerge(new Treesi.Git.GitInspector());
        var window = CreateWindow("dark", 1400, 800, merge: merge);
        try
        {
            await OpenConflict(window, repo);
            window.ShownConflictModel!.Path.Test().Be(OrdersPath);
            // While the first conflict is shown, the next one in the list is read in the background.
            var prefetch = window.PendingConflictPrefetch;
            prefetch.Test().NotBeNull();
            prefetch!.Value.Path.Test().Be(ReadmePath);
            var ahead = await prefetch.Value.Read;
            ahead.Test().NotBeNull();
            var readmeModels = merge.ModelPaths.Count(path => path == ReadmePath);
            var readmeFingerprints = merge.FingerprintPaths.Count(path => path == ReadmePath);

            await Press(window, Key.F7);
            await Settled(window);
            // It opens from that read: only its fingerprint is read again, to confirm it did not move meanwhile.
            window.ShownConflictModel.Test().BeSameAs(ahead);
            merge.ModelPaths.Count(path => path == ReadmePath).Test().Be(readmeModels);
            merge.FingerprintPaths.Count(path => path == ReadmePath).Test().BeGreaterThan(readmeFingerprints);
        }
        finally { await Settled(window); window.Close(); }
    }

    [AvaloniaTest]
    public async Task AReadAheadIsNotUsedForAFileResolvedOutsideTreesi()
    {
        using var repo = TwoFilePlayground();
        var window = CreateWindow("dark", 1400, 800);
        try
        {
            await OpenConflict(window, repo);
            (await window.PendingConflictPrefetch!.Value.Read).Test().NotBeNull();
            // The next file is resolved in a terminal after it was read ahead.
            repo.Git("checkout", "--theirs", "--", ReadmePath);
            repo.Git("add", "--", ReadmePath);
            await Refresh(window);
            await SelectFile(window, ReadmePath);
            await Settled(window);
            // It is no longer a conflict, so it opens as a comparison, not in the merge editor with the old conflict.
            window.ShownConflictModel.Test().BeNull();
            Get<MergeEditorView>(window, "MergeEditor").IsVisible.Test().BeFalse();
        }
        finally { await Settled(window); window.Close(); }
    }

    [AvaloniaTest]
    public async Task AConflictChangedAfterItWasReadAheadIsReadAgain()
    {
        using var repo = TwoFilePlayground();
        var merge = new CountingMerge(new Treesi.Git.GitInspector());
        var window = CreateWindow("dark", 1400, 800, merge: merge);
        try
        {
            await OpenConflict(window, repo);
            var ahead = await window.PendingConflictPrefetch!.Value.Read;
            ahead.Test().NotBeNull();
            // The next file changes outside Treesi after it was read ahead, but before the person opens it.
            File.AppendAllText(Path.Combine(repo.Root, ReadmePath), "Edited outside.\n");
            var models = merge.Models;

            await Press(window, Key.F7);
            await Settled(window);
            window.ShownConflictModel!.Path.Test().Be(ReadmePath);
            merge.Models.Test().BeGreaterThan(models);
            window.ShownConflictModel!.Fingerprint.Test().NotBe(ahead!.Fingerprint);
        }
        finally { await Settled(window); window.Close(); }
    }

    [Platform(Include = "Win")]
    [AvaloniaTest]
    public async Task AFileTheTallyCannotReadKeepsItsCount()
    {
        using var repo = TwoFilePlayground();
        var window = CreateWindow("dark", 1400, 800);
        FileStream? locked = null;
        try
        {
            await OpenConflict(window, repo);
            await (window.PendingConflictTally ?? Task.CompletedTask);
            Badge(window, OrdersPath).Test().Be("3");
            Badge(window, ReadmePath).Test().Be("1");
            var readme = Path.Combine(repo.Root, ReadmePath);
            var resolved = ResolveFirstBlock(File.ReadAllText(readme), "The readme, settled.\n");

            // Git cannot read README.md this time: it keeps the count it had, while another file's count still updates.
            locked = new FileStream(readme, FileMode.Open, FileAccess.Read, FileShare.None);
            repo.Write(OrdersPath, ResolveFirstBlock(File.ReadAllText(Path.Combine(repo.Root, OrdersPath)), "        private readonly decimal _taxRate = 0.20m;\n"));
            await Refresh(window);
            await (window.PendingConflictTally ?? Task.CompletedTask);
            Badge(window, OrdersPath).Test().Be("2");
            Hint(window, ReadmePath).Test().Be("1 unresolved conflict");

            // Once it can be read, the count is read again.
            locked.Dispose(); locked = null;
            File.WriteAllText(readme, resolved);
            await Refresh(window);
            await (window.PendingConflictTally ?? Task.CompletedTask);
            Hint(window, ReadmePath).Test().Be("No conflicts left · apply it to mark the file resolved");
        }
        finally { locked?.Dispose(); await Settled(window); window.Close(); }
    }

    [Platform(Include = "Win")]
    [AvaloniaTest]
    public async Task AShownFileTheTallyCannotReadKeepsTheDraftCount()
    {
        using var repo = TwoFilePlayground();
        var window = CreateWindow("dark", 1400, 800);
        FileStream? locked = null;
        try
        {
            await OpenConflict(window, repo);
            await (window.PendingConflictTally ?? Task.CompletedTask);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            var first = Conflicts(view)[0];
            for (var step = 0; step < view.Session.Regions.Count && view.Target != first; step++) view.Navigate(1);
            view.TakeCurrentRegion(MergeSide.Current).Test().BeTrue();
            view.TakeCurrentRegion(MergeSide.Incoming).Test().BeTrue();
            Badge(window, OrdersPath).Test().Be("2");

            locked = new FileStream(Path.Combine(repo.Root, OrdersPath), FileMode.Open, FileAccess.Read, FileShare.None);
            await Refresh(window);
            await (window.PendingConflictTally ?? Task.CompletedTask);
            Badge(window, OrdersPath).Test().Be("2");
        }
        finally { locked?.Dispose(); await Settled(window); window.Close(); }
    }

    [Platform(Include = "Win")]
    [AvaloniaTest]
    public async Task AnUnknownCountStillShowsBang()
    {
        using var repo = TwoFilePlayground();
        var window = CreateWindow("dark", 1400, 800);
        using var locked = new FileStream(Path.Combine(repo.Root, ReadmePath), FileMode.Open, FileAccess.Read, FileShare.None);
        try
        {
            await OpenConflict(window, repo);
            await (window.PendingConflictTally ?? Task.CompletedTask);
            Badge(window, OrdersPath).Test().Be("3");
            Badge(window, ReadmePath).Test().Be("!");
            Hint(window, ReadmePath).Test().Be("Unmerged conflict");
        }
        finally { locked.Dispose(); await Settled(window); window.Close(); }
    }

    [Test]
    public void ZeroHintDoesNotMentionADraft()
    {
        var row = new ChangedFileItem(new("src/Orders.cs", null, "U", "U"), IsRecent: true) { ConflictCount = 0 };
        row.FirstBadge!.Hint.Test().Be("No conflicts left · apply it to mark the file resolved");
    }

    [AvaloniaTest]
    public async Task AReplacedTallyCannotOverwriteANewerOne()
    {
        using var repo = TwoFilePlayground();
        var merge = new CountingMerge(new Treesi.Git.GitInspector()) { FirstTallyHold = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        var window = CreateWindow("dark", 1400, 800, merge: merge);
        try
        {
            // The first count has read Git, then waits and ignores being cancelled.
            await OpenConflict(window, repo);
            await merge.FirstTallyHeld.Task.WaitAsync(TimeSpan.FromSeconds(30));
            Badge(window, ReadmePath).Test().Be("!");

            // A second count replaces it and lands with what the file holds now.
            repo.Write(OrdersPath, ResolveFirstBlock(File.ReadAllText(Path.Combine(repo.Root, OrdersPath)), "        private readonly decimal _taxRate = 0.20m;\n"));
            await Refresh(window);
            await (window.PendingConflictTally ?? Task.CompletedTask);
            Badge(window, OrdersPath).Test().Be("2");

            // The first one answers late with the old counts, which must not replace the newer ones.
            merge.FirstTallyHold!.SetResult();
            await merge.FirstTallyAnswered.Task.WaitAsync(TimeSpan.FromSeconds(30));
            await Settled(window);
            Badge(window, OrdersPath).Test().Be("2");
            Badge(window, ReadmePath).Test().Be("1");
        }
        finally { merge.FirstTallyHold!.TrySetResult(); await Settled(window); window.Close(); }
    }

    [AvaloniaTest]
    public async Task CountingStartsOffTheUiThread()
    {
        using var repo = TwoFilePlayground();
        var merge = new CountingMerge(new Treesi.Git.GitInspector());
        var window = CreateWindow("dark", 1400, 800, merge: merge);
        try
        {
            await OpenConflict(window, repo);
            await (window.PendingConflictTally ?? Task.CompletedTask);
            merge.FirstTallyOnInterfaceThread.Test().Be(false);
        }
        finally { await Settled(window); window.Close(); }
    }

    [AvaloniaTest]
    public async Task ConflictBadgeFollowsTheDraft()
    {
        using var repo = TwoFilePlayground();
        var window = CreateWindow("dark", 1400, 800);
        try
        {
            await OpenConflict(window, repo);
            await (window.PendingConflictTally ?? Task.CompletedTask);
            Badge(window, OrdersPath).Test().Be("3");
            var view = Get<MergeEditorView>(window, "MergeEditor");
            var first = Conflicts(view)[0];
            for (var step = 0; step < view.Session.Regions.Count && view.Target != first; step++) view.Navigate(1);
            view.Target.Test().Be(first);

            // Taking both sides settles the conflict in the draft, and the list follows at once, without Git.
            view.TakeCurrentRegion(MergeSide.Current).Test().BeTrue();
            view.TakeCurrentRegion(MergeSide.Incoming).Test().BeTrue();
            view.Session.UnresolvedConflicts.Test().Be(2);
            Badge(window, OrdersPath).Test().Be("2");
            Hint(window, OrdersPath).Test().Be("2 unresolved conflicts");

            // The draft stays when another file is shown, and so does its count.
            await SelectFile(window, ReadmePath);
            await Settled(window);
            Badge(window, OrdersPath).Test().Be("2");

            // A refresh counts the file again, and the draft taken on the same conflict still decides.
            await Refresh(window);
            await (window.PendingConflictTally ?? Task.CompletedTask);
            Badge(window, OrdersPath).Test().Be("2");
            Badge(window, ReadmePath).Test().Be("1");
        }
        finally { await Settled(window); window.Close(); }
    }

    [AvaloniaTest]
    public async Task ConflictBadgeKeepsTheFilesCountWhileTheDraftIsStale()
    {
        using var repo = TwoFilePlayground();
        var window = CreateWindow("dark", 1400, 800);
        try
        {
            await OpenConflict(window, repo);
            await (window.PendingConflictTally ?? Task.CompletedTask);
            var view = Get<MergeEditorView>(window, "MergeEditor");
            var conflicts = Conflicts(view);
            void Settle(int region)
            {
                for (var step = 0; step < view.Session.Regions.Count && view.Target != region; step++) view.Navigate(1);
                view.TakeCurrentRegion(MergeSide.Current).Test().BeTrue();
                view.TakeCurrentRegion(MergeSide.Incoming).Test().BeTrue();
            }
            Settle(conflicts[0]);
            Item(window, OrdersPath).ConflictCount.Test().Be(2);

            // The file is resolved outside Treesi: the draft stays with the notice, and the list counts the file as it is.
            repo.Write(OrdersPath, OrdersCurrent);
            await Refresh(window);
            await (window.PendingConflictTally ?? Task.CompletedTask);
            view.OutsideChange.Test().BeTrue();
            Item(window, OrdersPath).ConflictCount.Test().Be(0);

            // Deciding in the stale draft does not bring its count back to the list.
            Settle(conflicts[1]);
            view.Session.UnresolvedConflicts.Test().Be(1);
            Item(window, OrdersPath).ConflictCount.Test().Be(0);
            view.Step(redo: false);
            Item(window, OrdersPath).ConflictCount.Test().Be(0);
        }
        finally { await Settled(window); window.Close(); }
    }

    [AvaloniaTest]
    public async Task AConflictCountThatFailsUnexpectedlySurfaces()
    {
        using var repo = TwoFilePlayground();
        var merge = new CountingMerge(new Treesi.Git.GitInspector()) { TallyFailure = new InspectionException("git_failed", "Simulated failure.") };
        // In the app the error guard reports what reaches the interface thread unhandled; here the test takes its place.
        var surfaced = new List<Exception>();
        void Surfaced(object? sender, DispatcherUnhandledExceptionEventArgs args) { surfaced.Add(args.Exception); args.Handled = true; }
        Dispatcher.UIThread.UnhandledException += Surfaced;
        var window = CreateWindow("dark", 1400, 800, merge: merge);
        try
        {
            // A count Git cannot give leaves the plain conflict mark on the file not shown, quietly.
            await OpenConflict(window, repo);
            await (window.PendingConflictTally ?? Task.CompletedTask);
            Badge(window, ReadmePath).Test().Be("!");
            surfaced.Test().BeEmpty();

            // Anything else is a fault: the count's task fails rather than finishing quietly, and the failure reaches the
            // interface thread, where the error guard reports it.
            merge.TallyFailure = new InvalidOperationException("count failed unexpectedly");
            await Refresh(window);
            var counting = window.PendingConflictTally;
            counting.Test().NotBeNull();
            await new Func<Task>(() => counting!).Test().ThrowAsync<InvalidOperationException>();
            Dispatcher.UIThread.RunJobs();
            Dispatcher.UIThread.RunJobs();
            surfaced.Select(error => error.Message).Test().BeEquivalentTo(new[] { "count failed unexpectedly" });
            Badge(window, ReadmePath).Test().Be("!");
        }
        finally
        {
            merge.TallyFailure = null;
            try { await Settled(window); }
            catch (InvalidOperationException) { }
            window.Close();
            Dispatcher.UIThread.UnhandledException -= Surfaced;
        }
    }

    [AvaloniaTest]
    public async Task CountingDoesNotHoldBackApply()
    {
        using var repo = TwoFilePlayground();
        using var hold = new MergeFileHold(repo.Git("rev-parse", ":2:" + ReadmePath).Trim(), firstOnly: true);
        var window = CreateWindow("dark", 1400, 800, merge: new Treesi.Git.GitInspector(hold.Substitute));
        try
        {
            await OpenConflict(window, repo);
            await (window.PendingConflictTally ?? Task.CompletedTask);
            (await window.PendingConflictPrefetch!.Value.Read).Test().NotBeNull();
            // README.md changes outside Treesi, so the next count reads its model again, and Git takes long to merge it.
            File.AppendAllText(Path.Combine(repo.Root, ReadmePath), "Edited outside.\n");
            hold.Arm();
            await Refresh(window);
            await hold.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
            var counting = window.PendingConflictTally;
            counting.Test().NotBeNull();

            // Apply on the file shown, fully resolved, does not wait for the count.
            var view = Get<MergeEditorView>(window, "MergeEditor");
            TakeAll(view, MergeSide.Incoming);
            await ConfirmApply(window, view);
            repo.Git("ls-files", "-u").Contains(OrdersPath, StringComparison.Ordinal).Test().BeFalse();
            counting!.IsCompleted.Test().BeFalse();

            hold.Release();
            await counting.WaitAsync(TimeSpan.FromSeconds(20));
        }
        finally { hold.Release(); await Settled(window); window.Close(); }
    }

    [AvaloniaTest]
    public async Task CancellingWhileWaitingForAPrefetchedReadShowsNothingStale()
    {
        using var repo = TwoFilePlayground();
        using var hold = new MergeFileHold(repo.Git("rev-parse", ":2:" + ReadmePath).Trim(), firstOnly: false);
        hold.Arm();
        var window = CreateWindow("dark", 1400, 800, merge: new Treesi.Git.GitInspector(hold.Substitute));
        try
        {
            await OpenConflict(window, repo);
            var prefetch = window.PendingConflictPrefetch;
            prefetch.Test().NotBeNull();
            prefetch!.Value.Path.Test().Be(ReadmePath);

            // The person goes to the file being read ahead, and cancels while Git still merges it.
            var files = Get<FileTreeView>(window, "ChangedFiles");
            files.SelectedIndex = files.FileItems.Select((item, index) => (item, index)).Single(pair => pair.item.Path == ReadmePath).index;
            Dispatcher.UIThread.RunJobs();
            var loading = window.PendingInspection;
            loading.IsCompleted.Test().BeFalse();
            Click(window, Get<Button>(window, "CancelButton"));
            await loading.WaitAsync(TimeSpan.FromSeconds(20));
            Frame(window);
            window.ShownConflictModel.Test().BeNull();
            Get<MergeEditorView>(window, "MergeEditor").IsVisible.Test().BeFalse();
            Get<TextBlock>(window, "OperationStatus").Text.Test().Be("Diff cancelled");

            hold.Release();
            try { await prefetch.Value.Read.WaitAsync(TimeSpan.FromSeconds(20)); }
            catch (Exception error) when (error is OperationCanceledException or InspectionException) { }
            await Settled(window);
            window.PendingConflictPrefetch.Test().BeNull();
            window.ShownConflictModel.Test().BeNull();
        }
        finally { hold.Release(); await Settled(window); window.Close(); }
    }

    private static ChangedFileItem Item(MainWindow window, string path) =>
        Get<FileTreeView>(window, "ChangedFiles").FileItems.Single(item => item.Path == path);

    private static string Badge(MainWindow window, string path) => Item(window, path).FirstBadge!.Mark;

    private static string Hint(MainWindow window, string path) => Item(window, path).FirstBadge!.Hint;

    // Holds Git's merge-file for the versions of one file (named by its current blob) once armed, as a large file would
    // keep Git busy, until released. With firstOnly, only the first such call after arming waits.
    private sealed class MergeFileHold(string blob, bool firstOnly) : IDisposable
    {
        private readonly ManualResetEventSlim _released = new();
        private int _armed, _calls;
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Arm() => Volatile.Write(ref _armed, 1);

        public void Release() => _released.Set();

        public Treesi.Git.GitResult? Substitute(IReadOnlyList<string> arguments)
        {
            if (Volatile.Read(ref _armed) == 0 || !arguments.Contains("merge-file") || !arguments.Contains(blob)) return null;
            if (firstOnly && Interlocked.Increment(ref _calls) > 1) return null;
            Entered.TrySetResult();
            _released.Wait(TimeSpan.FromSeconds(60));
            return null;
        }

        // The event is left to the collector: a call that was waiting may still be returning from it.
        public void Dispose() => _released.Set();
    }

    // Reads through Git and counts the reads of whole conflict models and of fingerprints alone.
    private sealed class CountingMerge(Treesi.Git.GitInspector git) : IRepositoryMerge
    {
        public int Models => ModelPaths.Count;
        public int Fingerprints => FingerprintPaths.Count;
        public List<string> ModelPaths { get; } = [];
        public List<string> FingerprintPaths { get; } = [];

        public Task<ConflictModel?> ReadConflictModelAsync(RepositoryWriteTarget target, string path, CancellationToken token)
        {
            ModelPaths.Add(path);
            return git.ReadConflictModelAsync(target, path, token);
        }

        public Task<ConflictFingerprint?> ReadConflictFingerprintAsync(RepositoryWriteTarget target, string path, CancellationToken token)
        {
            FingerprintPaths.Add(path);
            return git.ReadConflictFingerprintAsync(target, path, token);
        }

        /// <summary>When set, the first count reads Git at once, then waits here, ignoring cancellation, before it answers.</summary>
        public TaskCompletionSource? FirstTallyHold { get; set; }
        public TaskCompletionSource FirstTallyHeld { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource FirstTallyAnswered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>Whether the interface thread was the caller of the first count; null before one.</summary>
        public bool? FirstTallyOnInterfaceThread { get; private set; }
        private int _tallies;

        /// <summary>When set, every count fails with it instead of asking Git.</summary>
        public Exception? TallyFailure { get; set; }

        // The list's count goes through Git's own pass, which is not a read of the model shown.
        public Task<IReadOnlyList<ConflictTally>> CountConflictsAsync(RepositoryWriteTarget target, IReadOnlyList<string> paths, CancellationToken token)
        {
            var first = Interlocked.Increment(ref _tallies) == 1;
            if (first) FirstTallyOnInterfaceThread = Dispatcher.UIThread.CheckAccess();
            if (TallyFailure is { } failure) return Task.FromException<IReadOnlyList<ConflictTally>>(failure);
            return first && FirstTallyHold is { } hold ? HeldAsync(target, paths, token, hold) : git.CountConflictsAsync(target, paths, token);
        }

        private async Task<IReadOnlyList<ConflictTally>> HeldAsync(RepositoryWriteTarget target, IReadOnlyList<string> paths, CancellationToken token, TaskCompletionSource hold)
        {
            var counted = await git.CountConflictsAsync(target, paths, token);
            FirstTallyHeld.TrySetResult();
            await hold.Task;
            FirstTallyAnswered.TrySetResult();
            return counted;
        }

        public Task<MergeDraft?> ReadMergeAsync(RepositoryWriteTarget target, CancellationToken token) => git.ReadMergeAsync(target, token);
        public Task StartMergeAsync(RepositoryWriteTarget target, MergeSource source, CancellationToken token) => git.StartMergeAsync(target, source, token);
        public Task<ConflictReview> ReadConflictAsync(RepositoryWriteTarget target, string path, DiffOptions options, CancellationToken token) =>
            git.ReadConflictAsync(target, path, options, token);
        public Task ResolveConflictAsync(RepositoryWriteTarget target, string path, ConflictFingerprint fingerprint, ConflictSide side, CancellationToken token) =>
            git.ResolveConflictAsync(target, path, fingerprint, side, token);
        public Task ApplyResolutionAsync(RepositoryWriteTarget target, ConflictModel model, string result, CancellationToken token) =>
            git.ApplyResolutionAsync(target, model, result, token);
        public Task CommitMergeAsync(RepositoryWriteTarget target, MergeDraft draft, CancellationToken token) => git.CommitMergeAsync(target, draft, token);
        public Task AbortMergeAsync(RepositoryWriteTarget target, MergeDraft draft, CancellationToken token) => git.AbortMergeAsync(target, draft, token);
    }

    // The working text with every conflict block replaced by its base section (none in Git's default style).
    private static string WithBases(string text)
    {
        var output = new StringBuilder();
        string? section = null;
        foreach (var line in Regex.Split(text, "(?<=\n)").Where(line => line.Length > 0))
        {
            if (line.StartsWith("<<<<<<<", StringComparison.Ordinal)) section = "current";
            else if (section is not null && line.StartsWith("|||||||", StringComparison.Ordinal)) section = "base";
            else if (section is not null && line.StartsWith("=======", StringComparison.Ordinal)) section = "incoming";
            else if (section is not null && line.StartsWith(">>>>>>>", StringComparison.Ordinal)) section = null;
            else if (section is null or "base") output.Append(line);
        }
        return output.ToString();
    }

    private static ConflictModel Model(string path, string working)
    {
        var model = new MergeModel([new MergeRegion(MergeRegionKind.Conflict, "base\n", "current\n", "incoming\n")], MergeSourceMode.Exact);
        var side = new MergeSideInfo("main", "refs/heads/main", "1111111aaaaaaa", "Subject", "Author", "2026-01-01");
        return new ConflictModel(path, RepositoryOperationKind.Merge, model, side, side, new ConflictFingerprint("head", "index", working));
    }

    // The playground's merge with README.md conflicting too, so applying Orders.cs has a next conflict to move to.
    private static GitFixture TwoFilePlayground()
    {
        var repo = new GitFixture();
        Directory.CreateDirectory(Path.Combine(repo.Root, "src"));
        repo.Write(OrdersPath, OrdersBase);
        repo.Write(ReadmePath, "# Orders\n\nThe base readme.\n");
        repo.Git("add", "--", OrdersPath, ReadmePath);
        repo.Git([.. Quiet, "commit", "-m", "chore: add the order service"]);
        repo.Git("switch", "-c", "topic");
        repo.Write(OrdersPath, OrdersIncoming);
        repo.Write(ReadmePath, "# Orders\n\nThe topic readme.\n");
        repo.Git([.. Quiet, "commit", "-am", "feat: apply discounts to order totals"]);
        repo.Git("switch", "main");
        repo.Write(OrdersPath, OrdersCurrent);
        repo.Write(ReadmePath, "# Orders\n\nThe main readme.\n");
        repo.Git([.. Quiet, "commit", "-am", "fix: use the regional tax rate"]);
        repo.GitAllowingFailure([.. Quiet, "merge", "topic"]);
        return repo;
    }

    // The playground's branches, with topic rebased onto main instead: the rebase stops on Orders.cs.
    private static GitFixture RebasePlayground()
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
        repo.Git("switch", "topic");
        repo.GitAllowingFailure([.. Quiet, "rebase", "main"]);
        return repo;
    }
}
