using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using AvaloniaEdit;
using Treesi.Domain;

namespace Treesi.Desktop;

public sealed partial class RepositoryFilesView
{
    private readonly DiffSyntaxUpgrade _historySyntax = new();
    private DiffDecoration _patchDecoration = null!, _historyBefore = null!, _historyAfter = null!;
    private FileDiff? _historyPatch;
    private DiffPresentation? _historyPresentation;
    private IReadOnlyDictionary<int, DiffLine>? _historyUnifiedLines;
    private SplitDiff? _historySplit;
    private string? _historyCommit;
    private RevisionEndpoints? _historyEndpoints;
    private DiffOptions _historyOptions = DiffOptions.Default;
    private TextEditor _activeHistorySide = null!;
    private TextEditor ActiveHistoryEditor => HistoryDiffSplit.IsVisible ? _activeHistorySide : RepositoryFilePatch;
    internal Task PendingHistorySyntax => _historySyntax.Pending;

    private void InitializeHistoryDiff()
    {
        _patchDecoration = new(RepositoryFilePatch, ruler: RepositoryFilePatchRuler);
        _historyBefore = new(HistoryBeforeEditor, 1, HistoryBeforeEditorRuler, showNumbers: false);
        _historyAfter = new(HistoryAfterEditor, 2, HistoryAfterEditorRuler, showNumbers: false);
        HistoryGutter.Attach(HistoryBeforeEditor, HistoryAfterEditor);
        _activeHistorySide = HistoryAfterEditor;
        foreach (var editor in new[] { HistoryBeforeEditor, HistoryAfterEditor })
        {
            editor.Options.EnableHyperlinks = false;
            editor.Options.EnableEmailHyperlinks = false;
            editor.Options.AllowScrollBelowDocument = false;
            editor.HorizontalScrollBarVisibility = ScrollBarVisibility.Visible;
            editor.GotFocus += (_, _) => _activeHistorySide = editor;
        }
        _ = new DiffScrollLink(HistoryBeforeEditor, HistoryAfterEditor, () => _historySplit, () => HistoryDiffSplit.IsEffectivelyVisible);
        HistoryDiffLayout.SelectionChanged += (_, _) => ApplyHistoryDiffLayout();
        HistoryFullContext.Click += (_, _) =>
        {
            if (_historyCommit is { } commit) Pending = ShowPatchAsync(commit, retain: true);
        };
    }

    private async Task ShowPatchAsync(string commit, bool retain = false)
    {
        if (_tree is not { } tree || _file is not { } file || _history is null || _revisions is null) return;
        Stop(ref _readingPatch);
        var request = _readingPatch = new CancellationTokenSource();
        var token = request.Token;
        var options = new DiffOptions(DiffOptions.Default.ContextLines, DiffOptions.Default.Whitespace, HistoryFullContext.IsChecked == true);
        var cachedEndpoints = retain && commit == _historyCommit ? _historyEndpoints : null;
        if (!retain)
        {
            ClearHistoryDiff();
            RepositoryFilePatch.Text = "Reading changes…";
        }
        HistoryFullContext.IsEnabled = false;
        RepositoryFileStatus.Text = retain ? "Updating context…" : "Reading changes…";
        try
        {
            var endpoints = cachedEndpoints ?? (await _history.CommitAsync(tree.Root, commit, token)).Comparison();
            var patch = await _revisions.DiffAsync(endpoints, file.Path, options, token);
            if (request != _readingPatch || token.IsCancellationRequested) return;
            var message = patch.IsBinary ? "Binary change" :
                patch.Patch.Length > TextPreview.CharacterLimit ? "This change exceeds the text preview limit." :
                patch.Patch.Length == 0 ? "No change at this path against the first parent." : null;
            if (message is not null)
            {
                ReportHistoryDiffFailure(message, retain);
                return;
            }

            var prepared = patch.Patch.Length >= 16000
                ? await Task.Run(() => PrepareHistoryDiff(patch), token)
                : PrepareHistoryDiff(patch);
            if (request != _readingPatch || token.IsCancellationRequested) return;
            var anchor = retain ? CaptureHistoryDiffAnchor() : null;
            _historyPatch = patch;
            _historyCommit = commit;
            _historyEndpoints = endpoints;
            _historyOptions = options;
            _historyPresentation = prepared.Presentation;
            _historyUnifiedLines = prepared.Document.Lines;
            _historySplit = null;
            _patchDecoration.SetDiff(patch, prepared.Presentation, prepared.Document);
            HistoryDiffLayout.IsEnabled = patch.Hunks.Count > 0;
            ApplyHistoryDiffLayout();
            if (anchor is not null) RestoreHistoryDiffAnchor(anchor);
            RepositoryFileStatus.Text = ScopeLabel(tree);
            _historySyntax.Start(patch, prepared.Presentation, presentation =>
            {
                _historyPresentation = presentation;
                _patchDecoration.SetPresentation(presentation);
                if (_historySplit is not null)
                {
                    _historyBefore.SetPresentation(presentation);
                    _historyAfter.SetPresentation(presentation);
                }
            });
        }
        catch (OperationCanceledException) when (request != _readingPatch || token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (request == _readingPatch) ReportHistoryDiffFailure(ErrorMessage(error, "The commit change could not be read."), retain);
        }
        finally
        {
            if (request == _readingPatch) HistoryFullContext.IsEnabled = _historyPatch?.Hunks.Count > 0;
        }
    }

    private static (DiffDocument Document, DiffPresentation Presentation) PrepareHistoryDiff(FileDiff patch) =>
        (DiffSourceMap.UnifiedDocument(patch), DiffPresentation.Create(patch));

    private void ApplyHistoryDiffLayout()
    {
        var split = HistoryDiffLayout.SelectedIndex == 1 && _historyPatch?.Hunks.Count > 0;
        var moveFocus = split ? RepositoryFilePatch.IsKeyboardFocusWithin : HistoryDiffSplit.IsKeyboardFocusWithin;
        if (split && _historySplit is null)
        {
            _historySplit = SplitDiff.Create(_historyPatch!);
            _historyBefore.SetDocument(_historySplit.Before, _historyPresentation);
            _historyAfter.SetDocument(_historySplit.After, _historyPresentation);
            HistoryGutter.Show(_historySplit);
        }
        RepositoryFilePatch.IsVisible = !split;
        HistoryDiffSplit.IsVisible = split;
        if (moveFocus) ActiveHistoryEditor.TextArea.Focus(NavigationMethod.Tab);
    }

    private DiffSourceAnchor? CaptureHistoryDiffAnchor()
    {
        var editor = ActiveHistoryEditor;
        if (HistoryRows(editor) is not { } rows) return null;
        var location = editor.Document.GetLocation(editor.SelectionStart);
        return DiffSourceMap.Capture(rows, location.Line, location.Column, editor.SelectedText);
    }

    private void RestoreHistoryDiffAnchor(DiffSourceAnchor anchor)
    {
        var editor = ActiveHistoryEditor;
        if (HistoryRows(editor) is not { } rows || DiffSourceMap.Locate(rows, anchor) is not { } row) return;
        var line = editor.Document.GetLineByNumber(row);
        var offset = line.Offset + Math.Min(anchor.Column - 1, line.Length);
        var selected = anchor.SelectedText;
        var length = selected.Length <= line.EndOffset - offset && editor.Document.GetText(offset, selected.Length) == selected ? selected.Length : 0;
        editor.Select(offset, length);
        editor.ScrollToLine(row);
    }

    private IReadOnlyDictionary<int, DiffLine>? HistoryRows(TextEditor editor) => editor == HistoryBeforeEditor
        ? _historySplit?.Before.Lines : editor == HistoryAfterEditor ? _historySplit?.After.Lines : _historyUnifiedLines;

    private void ReportHistoryDiffFailure(string message, bool retain)
    {
        if (retain)
        {
            HistoryFullContext.IsChecked = _historyOptions.FullContext;
            RepositoryFileStatus.Text = message + " Previous comparison retained.";
            return;
        }
        RepositoryFilePatch.Text = message;
        RepositoryFileStatus.Text = message;
    }

    private void ClearHistoryDiff()
    {
        _historySyntax.Cancel();
        _historyPatch = null;
        _historyCommit = null;
        _historyEndpoints = null;
        _historyPresentation = null;
        _historyUnifiedLines = null;
        _historySplit = null;
        _patchDecoration.Clear();
        _historyBefore.Clear();
        _historyAfter.Clear();
        HistoryDiffLayout.IsEnabled = HistoryFullContext.IsEnabled = false;
        ApplyHistoryDiffLayout();
    }
}
