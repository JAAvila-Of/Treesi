using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaEdit;
using Treesi.Application;
using Treesi.Desktop.Appearance;
using Treesi.Domain;

namespace Treesi.Desktop.Merging;

/// <summary>
/// The three-pane merge editor: the current side, the result that will be saved and the incoming side. The result takes
/// half the width and each side a quarter; the separators drag, and a side folds to a narrow strip that still marks its
/// conflicts. Each pane shows only its own lines; the channels and the scroll link join regions of different heights.
/// </summary>
public sealed partial class MergeEditorView : UserControl
{
    /// <summary>Width of a folded side's strip.</summary>
    public const double FoldStripWidth = 22;

    /// <summary>Below this editor width both sides start folded, so the result keeps room to read and edit.</summary>
    public const double CompactWidth = 760;

    private const double SideWidthStep = 0.01;
    private static readonly MergeSession Empty = MergeSession.Start(new MergeModel([], MergeSourceMode.Exact));
    private readonly MergeDecoration _currentDecoration, _resultDecoration, _incomingDecoration;
    private readonly FileSyntaxColors _currentColors, _resultColors, _incomingColors;
    private readonly MergeScrollLink _scroll;
    private ReadingPreferences? _reading;
    private MergeSession _session = Empty;
    private MergeLayout _layout = MergeLayout.Create(Empty);
    private FragmentLanguage _language = FragmentLanguage.Plain;
    private double _sideWidth = MergeLayoutPreference.Default.MergeSideWidth;
    private readonly DispatcherTimer _recolour = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private bool _currentFolded, _incomingFolded, _compactPending, _settingResult;
    private MergeSide? _dragging;

    public MergeEditorView()
    {
        InitializeComponent();
        foreach (var editor in new TextEditor[] { CurrentEditor, ResultEditor, IncomingEditor })
        {
            editor.Options.EnableHyperlinks = false; editor.Options.EnableEmailHyperlinks = false;
            editor.Options.AllowScrollBelowDocument = false;
            // The window's Find field serves every pane, so AvaloniaEdit's own unthemed search panel must never open.
            editor.TemplateApplied += (_, _) => editor.SearchPanel?.Uninstall();
            editor.SearchPanel?.Uninstall();
        }
        ResultEditor.TextArea.IndentationStrategy = new ResultIndentation();
        _currentDecoration = new MergeDecoration(CurrentEditor, MergePane.Current);
        _resultDecoration = new MergeDecoration(ResultEditor, MergePane.Result);
        _incomingDecoration = new MergeDecoration(IncomingEditor, MergePane.Incoming);
        _currentColors = new FileSyntaxColors(CurrentEditor);
        _resultColors = new FileSyntaxColors(ResultEditor);
        _incomingColors = new FileSyntaxColors(IncomingEditor);
        CurrentGutter.Attach(CurrentEditor, ResultEditor);
        IncomingGutter.Attach(ResultEditor, IncomingEditor);
        _scroll = new MergeScrollLink(CurrentEditor, ResultEditor, IncomingEditor, () => _layout,
            () => IsEffectivelyVisible && !_currentFolded, () => IsEffectivelyVisible && !_incomingFolded);
        CurrentHeader.Click += (_, _) => Fold(MergeSide.Current, true);
        IncomingHeader.Click += (_, _) => Fold(MergeSide.Incoming, true);
        AttachDetails(CurrentDetailsButton, PlacementMode.BottomEdgeAlignedLeft);
        AttachDetails(IncomingDetailsButton, PlacementMode.BottomEdgeAlignedRight);
        CurrentFoldStrip.Click += (_, _) => Fold(MergeSide.Current, false);
        IncomingFoldStrip.Click += (_, _) => Fold(MergeSide.Incoming, false);
        AttachGrip(CurrentGrip, MergeSide.Current);
        AttachGrip(IncomingGrip, MergeSide.Incoming);
        ResultEditor.TextChanged += (_, _) => RecolourResult();
        _recolour.Tick += (_, _) =>
        {
            _recolour.Stop();
            _resultColors.SetTokens(Tokens(ResultEditor.Text));
        };
        ActualThemeVariantChanged += (_, _) =>
        {
            foreach (var editor in new TextEditor[] { CurrentEditor, ResultEditor, IncomingEditor }) editor.TextArea.TextView.Redraw();
        };
        SizeChanged += (_, args) =>
        {
            if (!_compactPending || args.NewSize.Width <= 0) return;
            _compactPending = false;
            if (args.NewSize.Width < CompactWidth) { _currentFolded = _incomingFolded = true; ApplyLayout(); }
        };
        ApplyLayout();
        InitializeActions();
        TrackFindPane();
    }

    /// <summary>The decisions shown, from which the result text was built.</summary>
    public MergeSession Session => _session;

    /// <summary>The last copy of a commit ID from a side's details, so tests can wait for it.</summary>
    internal Task PendingCopy { get; private set; } = Task.CompletedTask;

    /// <summary>Raised when the view shows another session: a new conflict, an action, a hand edit, undo or redo.</summary>
    public event EventHandler<MergeSession>? SessionChanged;

    /// <summary>The text that will be saved, editable by hand.</summary>
    public TextEditor Result => ResultEditor;

    public ReadOnlyDiffEditor CurrentSide => CurrentEditor;

    public ReadOnlyDiffEditor IncomingSide => IncomingEditor;

    public bool CurrentFolded => _currentFolded;

    public bool IncomingFolded => _incomingFolded;

    /// <summary>The conflict shown, or null before the first one.</summary>
    public ConflictModel? Model { get; private set; }

    /// <summary>Where each region of the session sits in each pane.</summary>
    internal MergeLayout Layout => _layout;

    /// <summary>The fraction of the panes' width each unfolded side takes.</summary>
    internal double SideWidth => _sideWidth;

    /// <summary>Takes wrapping and the remembered layout from the window's reading preferences, and keeps wrap in step.</summary>
    internal void Attach(ReadingPreferences reading)
    {
        _reading = reading;
        // The result leads when wrap changes; the sides follow it through the scroll link.
        reading.Attach(ResultEditor);
        reading.Attach(CurrentEditor, () => false);
        reading.Attach(IncomingEditor, () => false);
        var layout = reading.MergeLayout;
        _sideWidth = MergeLayoutPreference.SideWidthOf(layout.MergeSideWidth);
        _currentFolded = layout.MergeCurrentFolded; _incomingFolded = layout.MergeIncomingFolded;
        ApplyLayout();
    }

    /// <summary>
    /// Shows a conflict: each side its own stage text, the result the session's text. Folding starts from the remembered
    /// layout, with both sides folded while the editor is narrower than <see cref="CompactWidth"/>.
    /// </summary>
    public void Show(ConflictModel model, MergeSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        var history = new MergeHistory();
        history.Reset(session);
        Show(model, history);
    }

    /// <summary>
    /// Shows a conflict with the steps already taken on it, such as a draft left when switching files: the result is
    /// the history's current session, and undo goes on from there. The view keeps adding its steps to
    /// <paramref name="history"/>.
    /// </summary>
    public void Show(ConflictModel model, MergeHistory history)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(history);
        var session = history.Current ?? throw new ArgumentException("The history has no session to show.", nameof(history));
        // Another file starts Find over in the Result; the same file shown again, as a live refresh does, keeps its place.
        if (Model?.Path != model.Path) ResetFind();
        Model = model;
        _session = session;
        _group = null;
        _layout = MergeLayout.Create(session);
        _language = FragmentLexer.Detect(model.Path);
        ShowHeaders(model);
        var regions = session.Regions;
        var current = string.Concat(regions.Select(state => state.Region.Current));
        var incoming = string.Concat(regions.Select(state => state.Region.Incoming));
        _currentColors.SetText(current, Tokens(current));
        _incomingColors.SetText(incoming, Tokens(incoming));
        _recolour.Stop();
        _settingResult = true;
        try { _resultColors.SetText(session.Result, Tokens(session.Result)); }
        finally { _settingResult = false; }
        // Undo goes on from the steps of this file, never from the previous file's.
        UseHistory(history);
        MergeModeNotice.IsVisible = model.Model.Mode == MergeSourceMode.MarkersOnly;
        _outsideChange = false;
        MergeOutsideNotice.IsVisible = false;
        ShowWarnings([]);
        ShowSession();
        StartSimpleCheck();
        CheckResult(afterTyping: false);
        foreach (var editor in new TextEditor[] { CurrentEditor, ResultEditor, IncomingEditor }) editor.ScrollToHome();
        _scroll.Hold(0, 0, 0);
        StartFolded();
        SessionChanged?.Invoke(this, session);
    }

    /// <summary>Drops the conflict shown, releasing its texts.</summary>
    internal void Clear()
    {
        if (Model is null) return;
        Model = null;
        _session = Empty; _layout = MergeLayout.Create(Empty);
        _group = null;
        _recolour.Stop();
        _currentColors.SetText(""); _incomingColors.SetText("");
        _settingResult = true;
        try { _resultColors.SetText(""); }
        finally { _settingResult = false; }
        UseHistory(null);
        StartSimpleCheck();
        MergeModeNotice.IsVisible = MergeOutsideNotice.IsVisible = _outsideChange = false;
        foreach (var decoration in new[] { _currentDecoration, _resultDecoration, _incomingDecoration }) decoration.Clear();
        CheckResult(afterTyping: false);
        CurrentGutter.Show(null, null); IncomingGutter.Show(null, null);
        CurrentFoldMarks.Show(null, null, MergeSide.Current); IncomingFoldMarks.Show(null, null, MergeSide.Incoming);
        ResultRuler.Show(Array.Empty<DiffOverviewMark>());
        UpdateToolbar();
    }

    private IReadOnlyDictionary<int, IReadOnlyList<CodeToken>> Tokens(string text) =>
        FileSyntaxColors.ReadLocalTokens(_language, text, CancellationToken.None);

    // Edits shift rows, so the result's syntax colours are read again once the text has rested for a moment: one
    // reading per pause in typing, never one per key.
    private void RecolourResult()
    {
        if (_settingResult) return;
        _recolour.Stop();
        _recolour.Start();
    }

    private void ShowHeaders(ConflictModel model)
    {
        SideHeader(CurrentHeader, CurrentHeaderText, CurrentFoldLabel, CurrentFoldStrip, "Current", model.Current);
        SideHeader(IncomingHeader, IncomingHeaderText, IncomingFoldLabel, IncomingFoldStrip, "Incoming", model.Incoming);
        ((Flyout)CurrentDetailsButton.Flyout!).Content = SideDetails(CurrentDetailsButton, "Current", model.Current);
        ((Flyout)IncomingDetailsButton.Flyout!).Content = SideDetails(IncomingDetailsButton, "Incoming", model.Incoming);
        ResultHeaderText.Inlines = [new Run("Result") { FontWeight = FontWeight.SemiBold }, new Run(" · " + model.Path)];
        AutomationProperties.SetName(ResultHeader, "Result · " + model.Path);
        ToolTip.SetTip(ResultHeader, model.Path);
    }

    private static void SideHeader(Button header, TextBlock text, TextBlock foldLabel, Button strip, string title, MergeSideInfo side)
    {
        var (name, commit) = SideName(side);
        var inlines = new InlineCollection { new Run(title) { FontWeight = FontWeight.SemiBold } };
        if (name.Length > 0) inlines.Add(new Run(" · " + name));
        if (commit is not null) inlines.Add(new Run((name.Length > 0 ? " " : " · ") + commit) { FontFamily = new FontFamily("Cascadia Mono,Consolas,Menlo,monospace"), FontSize = 10.5 });
        text.Inlines = inlines;
        var label = title + (name.Length > 0 ? " · " + name : "") + (commit is null ? "" : (name.Length > 0 ? " " : " · ") + commit);
        AutomationProperties.SetName(header, label);
        var details = string.Join("\n", new[] { side.Subject, $"{side.Author} · {CommitDates.Describe(side.AuthoredAt)}", side.CommitId }.Where(line => !string.IsNullOrWhiteSpace(line)));
        ToolTip.SetTip(header, details + "\nClick to fold this side");
        foldLabel.Text = title + (name.Length > 0 ? " · " + name : "");
        AutomationProperties.SetName(strip, "Show the " + title.ToLowerInvariant() + " side · " + label);
        ToolTip.SetTip(strip, label + "\nClick to show this side");
    }

    /// <summary>
    /// Gives a side's (i) button its details flyout. It closes with Escape or a click outside; opening it moves the focus
    /// to the copy button so the keyboard can reach it, and closing it gives the focus back to the (i) button.
    /// </summary>
    private static void AttachDetails(Button button, PlacementMode placement)
    {
        var flyout = new Flyout { Placement = placement };
        flyout.FlyoutPresenterClasses.Add("merge-side-details");
        flyout.Opened += (_, _) =>
        {
            if (flyout.Content is not StackPanel { Children: [.., Button copy] }) return;
            copy.Content = CopyCommitText;
            // The popup is laid out after Opened, so the focus moves once it can take it.
            Dispatcher.UIThread.Post(() => { if (flyout.IsOpen) copy.Focus(NavigationMethod.Tab); }, DispatcherPriority.Loaded);
        };
        flyout.Closed += (_, _) => { if (button.IsEffectivelyVisible) button.Focus(NavigationMethod.Tab); };
        button.Flyout = flyout;
    }

    private const string CopyCommitText = "Copy commit ID";

    /// <summary>A side's commit: subject, author, local date and the full commit ID, with a button that copies the ID.</summary>
    private StackPanel SideDetails(Button owner, string title, MergeSideInfo side)
    {
        var panel = new StackPanel { Spacing = 3 };
        panel.Classes.Add("merge-side-details");
        AutomationProperties.SetName(panel, title + " commit details");
        void Line(string text, string? style, bool selectable = false)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            var line = selectable ? new SelectableTextBlock { Text = text } : new TextBlock { Text = text };
            if (style is not null) line.Classes.Add(style);
            panel.Children.Add(line);
        }
        Line(side.Subject, "merge-details-subject", selectable: true);
        Line(side.Author, null);
        Line(CommitDates.Describe(side.AuthoredAt), null);
        Line(side.CommitId, "merge-details-commit", selectable: true);
        var copy = new Button { Content = CopyCommitText, IsEnabled = side.CommitId.Length > 0 };
        copy.Classes.Add("merge-details-copy");
        AutomationProperties.SetName(copy, "Copy the " + title.ToLowerInvariant() + " commit ID");
        copy.Click += (_, _) => PendingCopy = CopyCommitAsync(copy, side.CommitId);
        panel.Children.Add(copy);
        // The flyout closes on Escape wherever the focus is inside it.
        panel.AddHandler(KeyDownEvent, (_, args) =>
        {
            if (args.Key != Key.Escape) return;
            args.Handled = true;
            owner.Flyout?.Hide();
        }, RoutingStrategies.Tunnel | RoutingStrategies.Bubble);
        return panel;
    }

    private async Task CopyCommitAsync(Button copy, string commit)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        try
        {
            await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(clipboard, commit);
            copy.Content = "Copied";
        }
        catch (Exception) { copy.Content = "Could not copy"; }
    }

    /// <summary>The side's display name and short commit, leaving out the commit when the name already carries it.</summary>
    internal static (string Name, string? Commit) SideName(MergeSideInfo side)
    {
        var commit = side.CommitId.Length >= 7 ? side.CommitId[..7] : side.CommitId;
        var name = side.Label?.Trim() ?? "";
        return (name, commit.Length == 0 || name.Contains(commit, StringComparison.OrdinalIgnoreCase) ? null : commit);
    }

    private void StartFolded()
    {
        var remembered = _reading?.MergeLayout ?? MergeLayoutPreference.Default;
        _currentFolded = remembered.MergeCurrentFolded; _incomingFolded = remembered.MergeIncomingFolded;
        var width = Bounds.Width > 0 ? Bounds.Width : Parent is Control host ? host.Bounds.Width : 0;
        _compactPending = width <= 0;
        if (width > 0 && width < CompactWidth) _currentFolded = _incomingFolded = true;
        ApplyLayout();
    }

    /// <summary>Folds a side to its strip or shows it again, remembering the choice.</summary>
    internal void Fold(MergeSide side, bool folded)
    {
        if ((side == MergeSide.Current ? _currentFolded : _incomingFolded) == folded) return;
        if (side == MergeSide.Current) _currentFolded = folded; else _incomingFolded = folded;
        ApplyLayout();
        // Only the person's choice is remembered: a side folded for a narrow window keeps its remembered state.
        var remembered = _reading?.MergeLayout ?? MergeLayoutPreference.Default;
        _reading?.SetMergeLayout(side == MergeSide.Current ? remembered with { MergeCurrentFolded = folded } : remembered with { MergeIncomingFolded = folded });
        if (!folded) Dispatcher.UIThread.Post(() => { if (IsEffectivelyVisible) _scroll.Align(side); }, DispatcherPriority.Loaded);
        (folded ? (Control)(side == MergeSide.Current ? CurrentFoldStrip : IncomingFoldStrip) : side == MergeSide.Current ? CurrentHeader : IncomingHeader)
            .Focus(NavigationMethod.Tab);
    }

    /// <summary>
    /// Shares the width: each unfolded side <see cref="SideWidth"/>, the result the rest. A folded side becomes a strip,
    /// and its share goes half to the result and half to the other side, or all to the result when both are folded. With
    /// the side width capped at a third, the result is never narrower than a side in any of these cases.
    /// </summary>
    private void ApplyLayout()
    {
        var (current, result, incoming) = Weights(_sideWidth, _currentFolded, _incomingFolded);
        var columns = MergePanes.ColumnDefinitions;
        columns[0].Width = _currentFolded ? new GridLength(FoldStripWidth) : new GridLength(current, GridUnitType.Star);
        columns[2].Width = new GridLength(result, GridUnitType.Star);
        columns[4].Width = _incomingFolded ? new GridLength(FoldStripWidth) : new GridLength(incoming, GridUnitType.Star);
        foreach (var control in new Control[] { CurrentHeaderBar, CurrentEditor, CurrentChannelHeader, CurrentGutter, CurrentGrip }) control.IsVisible = !_currentFolded;
        foreach (var control in new Control[] { IncomingHeaderBar, IncomingEditor, IncomingChannelHeader, IncomingGutter, IncomingGrip }) control.IsVisible = !_incomingFolded;
        if (_currentFolded) CurrentDetailsButton.Flyout?.Hide();
        if (_incomingFolded) IncomingDetailsButton.Flyout?.Hide();
        CurrentFoldStrip.IsVisible = _currentFolded;
        IncomingFoldStrip.IsVisible = _incomingFolded;
        // The channel on the result's left numbers it; with the current side folded the result numbers its own lines.
        ResultEditor.ShowLineNumbers = _currentFolded;
    }

    private static (double Current, double Result, double Incoming) Weights(double side, bool currentFolded, bool incomingFolded)
    {
        double current = currentFolded ? 0 : side, incoming = incomingFolded ? 0 : side, result = 1 - 2 * side;
        if (currentFolded && incomingFolded) result += 2 * side;
        else if (currentFolded) { result += side / 2; incoming += side / 2; }
        else if (incomingFolded) { result += side / 2; current += side / 2; }
        return (current, result, incoming);
    }

    private void AttachGrip(Border grip, MergeSide side)
    {
        grip.Focusable = true;
        grip.PointerPressed += (_, args) =>
        {
            if (!args.GetCurrentPoint(grip).Properties.IsLeftButtonPressed) return;
            args.Handled = true;
            if (args.ClickCount == 2) { SetSideWidth(MergeLayoutPreference.Default.MergeSideWidth, save: true); return; }
            _dragging = side;
            grip.Classes.Add("dragging");
            args.Pointer.Capture(grip);
        };
        grip.PointerMoved += (_, args) =>
        {
            if (_dragging != side) return;
            var x = args.GetPosition(MergePanes).X;
            var pixels = side == MergeSide.Current ? x : MergePanes.Bounds.Width - x;
            if (SideFraction(side, pixels) is { } fraction) SetSideWidth(fraction, save: false);
        };
        grip.PointerReleased += (_, args) =>
        {
            if (_dragging != side) return;
            args.Pointer.Capture(null);
            EndDrag();
        };
        grip.PointerCaptureLost += (_, _) => { if (_dragging == side) EndDrag(); };
        grip.KeyDown += (_, args) =>
        {
            // The arrow that moves the separator outward widens the side.
            var outward = side == MergeSide.Current ? Key.Right : Key.Left;
            var inward = side == MergeSide.Current ? Key.Left : Key.Right;
            if (args.Key == outward) SetSideWidth(_sideWidth + SideWidthStep, save: true);
            else if (args.Key == inward) SetSideWidth(_sideWidth - SideWidthStep, save: true);
            else if (args.Key is Key.Home or Key.Enter) SetSideWidth(MergeLayoutPreference.Default.MergeSideWidth, save: true);
            else return;
            args.Handled = true;
        };

        void EndDrag()
        {
            _dragging = null;
            grip.Classes.Remove("dragging");
            SetSideWidth(_sideWidth, save: true);
        }
    }

    /// <summary>The side width that gives a side <paramref name="pixels"/> of the panes' shared width, or null before layout.</summary>
    private double? SideFraction(MergeSide side, double pixels)
    {
        var fixedWidth = 0d;
        foreach (var control in new Control[] { CurrentGutter, IncomingGutter, CurrentFoldStrip, IncomingFoldStrip, ResultRuler })
            if (control.IsVisible) fixedWidth += control.Bounds.Width;
        var shared = MergePanes.Bounds.Width - fixedWidth;
        if (shared <= 0) return null;
        var otherFolded = side == MergeSide.Current ? _incomingFolded : _currentFolded;
        // With the other side folded this side also holds half of that side's share.
        return pixels / shared / (otherFolded ? 1.5 : 1);
    }

    private void SetSideWidth(double width, bool save)
    {
        _sideWidth = Math.Clamp(width, MergeLayoutPreference.MinimumSideWidth, MergeLayoutPreference.MaximumSideWidth);
        ApplyLayout();
        if (save && _reading is { } reading) reading.SetMergeLayout(reading.MergeLayout with { MergeSideWidth = _sideWidth });
    }
}
