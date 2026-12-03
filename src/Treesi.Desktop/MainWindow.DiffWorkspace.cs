using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using Avalonia.Threading;
using AvaloniaEdit;
using Treesi.Domain;

namespace Treesi.Desktop;

public sealed partial class MainWindow
{
    private readonly DiffSyntaxUpgrade _diffSyntax = new();
    internal Task PendingDiffSyntax => _diffSyntax.Pending;
    private TextEditor _before = null!, _after = null!;
    private DiffDecoration _beforeDecoration = null!, _afterDecoration = null!;
    private DiffConnectorGutter _splitGutter = null!;
    private int _blockJump;
    private DiffScrollLink _scrollLink = null!;
    internal DiffDecoration UnifiedDiffDecoration => _decoration;
    private TabStrip _diffMode = null!;
    private Control _splitView = null!;
    private Button _previousBlock = null!, _nextBlock = null!;
    private TextBlock _blockPosition = null!;
    private FileDiff? _currentDiff;
    private SplitDiff? _splitDiff;
    private IReadOnlyList<int> _unifiedBlocks = [];
    // The first row of each of Git's hunks in the unified view: block staging works on hunks, which can hold several blocks.
    private IReadOnlyList<int> _unifiedHunks = [];
    private IReadOnlyDictionary<int, DiffLine> _unifiedLines = new Dictionary<int, DiffLine>();
    private int _blockIndex = -1;
    private TextEditor _activeSplitEditor = null!;
    private TextEditor ActiveEditor => _diffMode.SelectedIndex == 1 ? _activeSplitEditor : _diff;

    private void InitializeDiffWorkspace()
    {
        _before = Required<TextEditor>("BeforeEditor"); _after = Required<TextEditor>("AfterEditor");
        _activeSplitEditor = _after;
        // The connector channel between the sides shows the line numbers, so the editors have no number margins.
        _beforeDecoration = new DiffDecoration(_before, 1, Required<DiffOverviewRuler>("BeforeEditorRuler"), showNumbers: false);
        _afterDecoration = new DiffDecoration(_after, 2, Required<DiffOverviewRuler>("AfterEditorRuler"), showNumbers: false);
        _splitGutter = Required<DiffConnectorGutter>("SplitGutter");
        _splitGutter.Attach(_before, _after);
        _diffMode = Required<TabStrip>("DiffModeSelector"); _splitView = Required<Control>("SplitView");
        _previousBlock = Required<Button>("PreviousBlockButton"); _nextBlock = Required<Button>("NextBlockButton");
        _blockPosition = Required<TextBlock>("BlockPosition");
        foreach (var editor in new[] { _before, _after })
        {
            editor.Options.EnableHyperlinks = false; editor.Options.EnableEmailHyperlinks = false;
            editor.Options.AllowScrollBelowDocument = false;
            editor.HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Visible;
            editor.GotFocus += (_, _) => _activeSplitEditor = editor;
        }
        _scrollLink = new DiffScrollLink(_before, _after, () => _splitDiff, () => _splitView.IsVisible);
        _diffMode.SelectionChanged += (_, _) => ApplyDiffMode();
        _previousBlock.Click += (_, _) => NavigateBlock(-1);
        _nextBlock.Click += (_, _) => NavigateBlock(1);
        ClearDiffWorkspace();
    }

    private sealed record PreparedDiff(DiffDocument Document, DiffPresentation Presentation)
    {
        public IReadOnlyDictionary<int, DiffLine> Lines => Document.Lines;
        public IReadOnlyList<int> Blocks => Document.HunkLines;
        public IReadOnlyList<int> Hunks => Document.HunkStarts ?? [];
        internal static PreparedDiff Create(FileDiff diff) => new(DiffSourceMap.UnifiedDocument(diff), DiffPresentation.Create(diff));
    }

    private void SetWorkspaceDiff(FileDiff result, bool animate = true, PreparedDiff? prepared = null)
    {
        prepared ??= PreparedDiff.Create(result);
        HideMergeEditor();
        _currentDiff = result; _splitDiff = null; _blockIndex = -1;
        _unifiedBlocks = prepared.Blocks;
        _unifiedHunks = prepared.Hunks;
        _unifiedLines = prepared.Lines;
        _presentation = prepared.Presentation;
        ApplyDiffColorScheme(ReferenceEquals(_mergeConflict?.Diff, result) ? DiffColorScheme.Blocks : DiffColorScheme.Classic);
        _decoration.SetDiff(result, _presentation, prepared.Document);
        if (_unifiedBlocks.Count == 0) _diffMode.SelectedIndex = 0;
        _diffMode.IsEnabled = _unifiedBlocks.Count > 0;
        ToolTip.SetTip(_diffMode, _unifiedBlocks.Count == 0 ? "Side-by-side layout requires text change blocks." : "Diff layout");
        _previousBlock.IsEnabled = _nextBlock.IsEnabled = _unifiedBlocks.Count > 0;
        _blockPosition.Text = $"{_unifiedBlocks.Count} change {(_unifiedBlocks.Count == 1 ? "block" : "blocks")}";
        var endpoints = result.Comparison switch
        {
            Comparison.Staged => ("HEAD", "INDEX"),
            Comparison.Head => ("HEAD", "WORKING TREE"),
            _ => ("INDEX", "WORKING TREE")
        };
        Required<TextBlock>("BeforeLabel").Text = endpoints.Item1;
        Required<TextBlock>("AfterLabel").Text = endpoints.Item2;
        if (ReferenceEquals(_mergeConflict?.Diff, result))
        {
            Required<TextBlock>("BeforeLabel").Text = "CURRENT";
            Required<TextBlock>("AfterLabel").Text = "INCOMING";
        }
        ToolTip.SetTip(Required<TextBlock>("BeforeLabel"), null);
        ToolTip.SetTip(Required<TextBlock>("AfterLabel"), null);
        if (result.Revisions is { } revisions)
        {
            Required<TextBlock>("BeforeLabel").Text = revisions.IsRootComparison ? "EMPTY TREE" : $"{(revisions.Mode == RevisionComparisonMode.MergeBase ? "MERGE BASE" : "BASE")} {revisions.EffectiveBaseCommitId[..12]}";
            Required<TextBlock>("AfterLabel").Text = $"TARGET {revisions.TargetCommitId[..12]}";
            ToolTip.SetTip(Required<TextBlock>("BeforeLabel"), revisions.IsRootComparison ? "Empty tree before the initial commit." : $"{revisions.BaseName}: {revisions.BaseCommitId}. Effective base: {revisions.EffectiveBaseCommitId}");
            ToolTip.SetTip(Required<TextBlock>("AfterLabel"), $"{revisions.TargetName}: {revisions.TargetCommitId}");
        }
        ApplyDiffMode(animate);
        UpdateAccessibleComparison();
        _diffSyntax.Start(result, _presentation, presentation =>
        {
            _presentation = presentation;
            _decoration.SetPresentation(presentation);
            if (_splitDiff is not null)
            {
                _beforeDecoration.SetPresentation(presentation);
                _afterDecoration.SetPresentation(presentation);
            }
        });
    }

    /// <summary>Colours every editor and the channel of the comparison: block colours for a conflict, red and green otherwise.</summary>
    internal void ApplyDiffColorScheme(DiffColorScheme scheme)
    {
        _decoration.ColorScheme = _beforeDecoration.ColorScheme = _afterDecoration.ColorScheme = scheme;
        _splitGutter.ColorScheme = scheme;
    }

    private void ApplyDiffMode(bool animate = true)
    {
        if (_currentDiff is null) return;
        var split = _diffMode.SelectedIndex == 1;
        var moveFocus = split ? _diff.IsKeyboardFocusWithin : _splitView.IsKeyboardFocusWithin;
        Required<TextBlock>("DiffLayoutLabel").Text = split ? "SPLIT" : "UNIFIED";
        if (split && _splitDiff is null)
        {
            _splitDiff = SplitDiff.Create(_currentDiff);
            _beforeDecoration.SetDocument(_splitDiff.Before, _presentation); _afterDecoration.SetDocument(_splitDiff.After, _presentation);
            _splitGutter.Show(_splitDiff);
        }
        _diff.IsVisible = !split; _splitView.IsVisible = split;
        if (moveFocus)
        {
            var target = ActiveEditor.TextArea;
            if (!target.Focus(Avalonia.Input.NavigationMethod.Tab)) Dispatcher.UIThread.Post(() =>
            {
                if (!_closed && target.IsEffectivelyVisible) target.Focus(Avalonia.Input.NavigationMethod.Tab);
            }, DispatcherPriority.Loaded);
        }
        if (animate) _motion.Reveal(Required<Control>("DiffSurface"));
        if (_blockIndex >= 0)
        {
            // A layout change keeps the current block in place without travelling to it again.
            ScrollToBlock(animate: false);
            var expected = _currentDiff; var version = _sessionVersion;
            Dispatcher.UIThread.Post(() =>
            {
                if (!_closed && version == _sessionVersion && ReferenceEquals(_currentDiff, expected) && _blockIndex >= 0) ScrollToBlock(animate: false);
            }, DispatcherPriority.Loaded);
        }
    }

    private void NavigateBlock(int direction)
    {
        if (_unifiedBlocks.Count == 0) return;
        _blockIndex = _blockIndex < 0 ? (direction > 0 ? 0 : _unifiedBlocks.Count - 1)
            : (_blockIndex + direction + _unifiedBlocks.Count) % _unifiedBlocks.Count;
        ScrollToBlock();
    }

    /// <summary>
    /// Travels to the current block, then selects its first row and highlights it on each side shown.
    /// Only one side scrolls; the scroll link brings the other side level with it. In the split layout the side that
    /// has rows in the block leads, because an insertion point stands for the whole block on the other side.
    /// Selection waits for the scroll to land, since moving the caret first would make an editor jump at once, and a
    /// jump that a newer one replaced does nothing when it ends.
    /// </summary>
    private async void ScrollToBlock(bool animate = true)
    {
        var jump = ++_blockJump;
        var diff = _currentDiff;
        _blockPosition.Text = $"Block {_blockIndex + 1} of {_unifiedBlocks.Count}";
        _status.Text = $"Change block {_blockIndex + 1} of {_unifiedBlocks.Count}";
        UpdateBlockWriteChrome();
        var targets = new List<(TextEditor Editor, DiffDecoration Decoration, int Row)>();
        if (_diffMode.SelectedIndex == 1 && _splitDiff is { } split)
        {
            var beforeRow = split.Before.HunkLines[_blockIndex];
            var afterRow = split.After.HunkLines[_blockIndex];
            var afterIsInsertion = split.After.Insertions?.ContainsKey(afterRow) == true;
            targets.Add(afterIsInsertion ? (_before, _beforeDecoration, beforeRow) : (_after, _afterDecoration, afterRow));
            targets.Add(afterIsInsertion ? (_after, _afterDecoration, afterRow) : (_before, _beforeDecoration, beforeRow));
        }
        else targets.Add((_diff, _decoration, _unifiedBlocks[_blockIndex]));
        var lead = targets[0];
        var landed = await RevealLine(lead.Editor, Math.Clamp(lead.Row, 1, lead.Editor.Document.LineCount), animate);
        if (!landed || jump != _blockJump || !ReferenceEquals(diff, _currentDiff)) return;
        foreach (var (editor, decoration, row) in targets)
        {
            var number = Math.Clamp(row, 1, editor.Document.LineCount);
            var line = editor.Document.GetLineByNumber(number);
            editor.Select(line.Offset, line.Length);
            if (animate) _ = decoration.FlashRun(number);
        }
    }

    /// <summary>
    /// Puts a row at the reading line, or with wrap on, the visual row that holds a column. Wrapped rows measured once
    /// they are shown can move the destination, so the place is kept while they settle.
    /// </summary>
    private static async Task<bool> RevealLine(TextEditor editor, int number, bool animate = false, int column = 1)
    {
        if (editor.FindDescendantOfType<ScrollViewer>() is not { } scroll) return true;
        if (!animate)
        {
            DiffScrollLink.KeepReading(editor, scroll, number, column);
            return true;
        }
        var document = editor.Document;
        var landed = await DiffMotion.ScrollAsync(scroll, DiffScrollLink.ReadingOffset(editor, scroll, number, column));
        // A document replaced while the scroll ran has rows of its own; keeping this row there would pull it about.
        if (landed && editor.WordWrap && ReferenceEquals(editor.Document, document)) DiffScrollLink.KeepReading(editor, scroll, number, column);
        return landed;
    }

    private void ClearDiffWorkspace()
    {
        _diffSyntax.Cancel();
        _presentation = null;
        _unifiedLines = new Dictionary<int, DiffLine>();
        _currentDiff = null; _splitDiff = null; _unifiedBlocks = []; _unifiedHunks = []; _blockIndex = -1;
        _mergeConflict = null;
        HideMergeEditor();
        _splitView.IsVisible = false;
        _diffMode.IsEnabled = _previousBlock.IsEnabled = _nextBlock.IsEnabled = false;
        _blockPosition.Text = "No change blocks";
        _beforeDecoration.Clear(); _afterDecoration.Clear();
        UpdateBlockWriteChrome();
        UpdateConflictChrome();
        UpdateAccessibleComparison();
    }

    private static void RevealMatch(TextEditor editor, int offset, int length)
    {
        // Wrapped text never scrolls sideways; the match's own visual row is already at the reading line.
        if (editor.WordWrap || editor.FindDescendantOfType<ScrollViewer>() is not { } scroll) return;
        var start = editor.Document.GetLocation(offset);
        var end = editor.Document.GetLocation(offset + length);
        var view = editor.TextArea.TextView;
        var left = view.GetVisualPosition(new TextViewPosition(start.Line, start.Column), AvaloniaEdit.Rendering.VisualYPosition.LineTop).X;
        var right = view.GetVisualPosition(new TextViewPosition(end.Line, end.Column), AvaloniaEdit.Rendering.VisualYPosition.LineTop).X;
        if (left < scroll.Offset.X || right > scroll.Offset.X + scroll.Viewport.Width)
            scroll.Offset = scroll.Offset.WithX(Math.Max(0, left - scroll.Viewport.Width / 4));
    }
}
