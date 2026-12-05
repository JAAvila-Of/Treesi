using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using AvaloniaEdit;
using Treesi.Domain;

namespace Treesi.Desktop.Merging;

public sealed partial class MergeEditorView
{
    // The pane the next Find starts in: the one that last had focus or held the last match, the Result at first.
    private int _findPane = 1;

    private void TrackFindPane()
    {
        for (var index = 0; index < 3; index++)
        {
            var pane = index;
            Pane(index).GotFocus += (_, _) => _findPane = pane;
        }
    }

    private TextEditor Pane(int index) => index switch { 0 => CurrentEditor, 1 => ResultEditor, _ => IncomingEditor };

    /// <summary>
    /// Selects the next (or previous) match of <paramref name="term"/>, ignoring case, in the pane that last had focus
    /// and then in the others in the order Current, Result, Incoming, wrapping around. A folded side holding the match
    /// unfolds. Only selection, scroll and folding change: the session and its history are left alone.
    /// </summary>
    /// <returns>False when the term occurs nowhere.</returns>
    public bool Find(string term, bool backwards)
    {
        if (string.IsNullOrEmpty(term)) return false;
        var step = backwards ? 2 : 1;
        // The starting pane continues after (or before) its selection; every later visit searches a whole pane, and the
        // last visit returns to the starting pane for the part before the selection.
        for (var visit = 0; visit <= 3; visit++)
        {
            var index = (_findPane + visit * step) % 3;
            var editor = Pane(index);
            var text = editor.Text;
            var anchor = visit == 0 ? Anchor(editor, backwards) : backwards ? text.Length : 0;
            var match = backwards
                ? anchor > 0 ? text.LastIndexOf(term, Math.Min(anchor - 1, text.Length - 1), StringComparison.OrdinalIgnoreCase) : -1
                : anchor <= text.Length ? text.IndexOf(term, anchor, StringComparison.OrdinalIgnoreCase) : -1;
            if (match < 0) continue;
            Select(index, match, term.Length);
            return true;
        }
        return false;
    }

    private static int Anchor(TextEditor editor, bool backwards) =>
        editor.SelectionLength == 0 ? editor.CaretOffset : backwards ? editor.SelectionStart : editor.SelectionStart + editor.SelectionLength;

    private void Select(int index, int start, int length)
    {
        _findPane = index;
        var editor = Pane(index);
        var unfolded = false;
        if (index != 1 && (index == 0 ? _currentFolded : _incomingFolded))
        {
            // Fold moves focus to the strip or header, which would take the keyboard from the field that asked.
            var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as InputElement;
            Fold(index == 0 ? MergeSide.Current : MergeSide.Incoming, false);
            focused?.Focus();
            unfolded = true;
        }
        editor.Select(start, length);
        _findPane = index;
        editor.TextArea.Caret.BringCaretToView();
        // An unfolded side has no size until it is laid out, so the reveal repeats once it has one.
        if (unfolded) Dispatcher.UIThread.Post(() => { if (IsEffectivelyVisible && editor.SelectionStart == start) editor.TextArea.Caret.BringCaretToView(); }, DispatcherPriority.Loaded);
    }
}
