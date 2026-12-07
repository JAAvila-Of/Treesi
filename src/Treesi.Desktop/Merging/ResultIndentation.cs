using AvaloniaEdit.Document;
using AvaloniaEdit.Indentation;

namespace Treesi.Desktop.Merging;

/// <summary>
/// Auto-indent for the Result editor. It only ever inserts: AvaloniaEdit's default strategy replaces a new line's
/// leading whitespace with the previous line's, which would remove existing text and could resolve a pending conflict
/// that starts on that line.
/// </summary>
internal sealed class ResultIndentation : IIndentationStrategy
{
    /// <summary>Gives the line the previous line's indent, unless it already starts with whitespace.</summary>
    public void IndentLine(TextDocument document, DocumentLine line)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(line);
        if (line.PreviousLine is not { } previous) return;
        var want = TextUtilities.GetWhitespaceAfter(document, previous.Offset);
        if (want.Length == 0) return;
        var have = TextUtilities.GetWhitespaceAfter(document, line.Offset);
        if (have.Length > 0) return;
        document.Insert(line.Offset, document.GetText(want.Offset, want.Length));
    }

    /// <summary>Re-indenting a range is not offered in the Result.</summary>
    public void IndentLines(TextDocument document, int beginLine, int endLine)
    {
    }
}
