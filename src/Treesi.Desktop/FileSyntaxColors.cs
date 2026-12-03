using Avalonia.Controls;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;

namespace Treesi.Desktop;

internal sealed class FileSyntaxColors : DocumentColorizingTransformer
{
    private readonly TextEditor _editor;
    internal static readonly IReadOnlyDictionary<int, IReadOnlyList<CodeToken>> NoTokens = new Dictionary<int, IReadOnlyList<CodeToken>>();
    private IReadOnlyDictionary<int, IReadOnlyList<CodeToken>> _tokens = NoTokens;

    internal FileSyntaxColors(TextEditor editor)
    {
        _editor = editor;
        editor.TextArea.TextView.LineTransformers.Add(this);
    }

    internal static IReadOnlyDictionary<int, IReadOnlyList<CodeToken>> ReadLocalTokens(FragmentLanguage language, string text, CancellationToken token)
    {
        if (language is FragmentLanguage.Plain or FragmentLanguage.Markdown) return NoTokens;
        var rows = new Dictionary<int, IReadOnlyList<CodeToken>>();
        var lexer = new FragmentLexer(language);
        using var lines = new StringReader(text);
        var remaining = DiffPresentation.CharacterBudget;
        for (var number = 1; remaining > 0 && lines.ReadLine() is { } line; number++)
        {
            token.ThrowIfCancellationRequested();
            remaining -= line.Length + 1;
            if (remaining < 0) break;
            var tokens = lexer.Scan(line);
            if (tokens.Count > 0) rows.Add(number, tokens);
        }
        return rows;
    }

    internal void SetText(string text, IReadOnlyDictionary<int, IReadOnlyList<CodeToken>>? tokens = null)
    {
        _tokens = tokens ?? NoTokens;
        _editor.Text = text;
        // A new text has its own indentation, never the previous text's.
        if (_editor is CodeEditor code) code.IndentGuides.Invalidate();
        _editor.TextArea.TextView.Redraw();
    }

    internal void SetTokens(IReadOnlyDictionary<int, IReadOnlyList<CodeToken>> tokens)
    {
        _tokens = tokens;
        _editor.TextArea.TextView.Redraw();
    }

    protected override void ColorizeLine(DocumentLine line)
    {
        if (!_tokens.TryGetValue(line.LineNumber, out var tokens)) return;
        foreach (var token in tokens)
        {
            var start = line.Offset + token.Start;
            var end = start + token.Length;
            if (end > line.EndOffset || _editor.FindResource(_editor.ActualThemeVariant, "Code." + token.Kind) is not IBrush brush) continue;
            ChangeLinePart(start, end, element => element.TextRunProperties.SetForegroundBrush(brush));
        }
    }
}
