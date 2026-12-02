namespace Treesi.Desktop;

public enum CodeTokenKind { Keyword, String, Number, Comment, Type, Function, Property, Variable, Directive }
public readonly record struct CodeToken(int Start, int Length, CodeTokenKind Kind);

// A finite lexer for visible fragments, not a semantic language parser.
public sealed class FragmentLexer(FragmentLanguage language)
{
    public const int MaximumLineLength = 4096;
    private readonly FragmentSyntax _syntax = FragmentSyntax.For(language);
    private readonly FragmentStructure _structure = new(language);
    private int _blockDepth;
    private Quote? _continuedQuote;
    private bool _stopped;

    public static FragmentLanguage Detect(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".cs" or ".csx" => FragmentLanguage.CSharp,
        ".json" => FragmentLanguage.Json,
        ".jsonc" => FragmentLanguage.JsonWithComments,
        ".js" or ".jsx" or ".mjs" or ".cjs" => FragmentLanguage.JavaScript,
        ".ts" or ".tsx" or ".mts" or ".cts" => FragmentLanguage.TypeScript,
        ".py" or ".pyw" or ".pyi" => FragmentLanguage.Python,
        ".rs" => FragmentLanguage.Rust,
        ".go" => FragmentLanguage.Go,
        ".java" => FragmentLanguage.Java,
        ".sh" or ".bash" => FragmentLanguage.Shell,
        ".yaml" or ".yml" => FragmentLanguage.Yaml,
        ".toml" => FragmentLanguage.Toml,
        ".md" or ".markdown" => FragmentLanguage.Markdown,
        _ => FragmentLanguage.Plain,
    };

    public IReadOnlyList<CodeToken> Scan(string text)
    {
        if (_stopped || language is FragmentLanguage.Plain or FragmentLanguage.Markdown) return [];
        if (text.Length > MaximumLineLength) { _stopped = true; return []; }
        List<CodeToken>? tokens = null;
        var keywords = _syntax.Keywords.GetAlternateLookup<ReadOnlySpan<char>>();
        var index = 0;
        void Add(int start, CodeTokenKind kind) => (tokens ??= []).Add(new(start, index - start, kind));

        if (_continuedQuote is null && _structure.TryReadTomlSection(text, out var nameStart, out var nameLength))
        {
            index = nameStart + nameLength;
            Add(nameStart, CodeTokenKind.Directive);
        }

        while (index < text.Length)
        {
            var start = index;
            var character = text[index];
            if (_continuedQuote is { } continued)
            {
                index = SkipQuote(text, index, continued);
                Add(start, CodeTokenKind.String);
                continue;
            }
            if (_blockDepth > 0)
            {
                index = SkipBlockComment(text, index);
                Add(start, CodeTokenKind.Comment);
                continue;
            }
            if (StartsLineComment(text, index))
            {
                index = text.Length;
                Add(start, CodeTokenKind.Comment);
                break;
            }
            if (UsesSlashComments && text.AsSpan(index).StartsWith("/*", StringComparison.Ordinal))
            {
                _blockDepth = 1;
                index = SkipBlockComment(text, index + 2);
                Add(start, CodeTokenKind.Comment);
                continue;
            }
            if (ReadQuote(text, ref index) is { } quote)
            {
                index = SkipQuote(text, index, quote);
                Add(start, _structure.QuotedKind(text.AsSpan(index)));
                continue;
            }
            if (character == '$' && _structure.ShellExpansionLength(text.AsSpan(index)) is var expansion && expansion > 0)
            {
                index += expansion;
                Add(start, CodeTokenKind.Variable);
                continue;
            }
            if (char.IsDigit(character))
            {
                index++;
                while (index < text.Length && (char.IsAsciiLetterOrDigit(text[index]) || text[index] is '.' or '_')) index++;
                Add(start, CodeTokenKind.Number);
                continue;
            }
            if (IsIdentifierStart(character) || (character == '\'' && language == FragmentLanguage.Rust))
            {
                index++;
                if (language == FragmentLanguage.Rust && character == 'r' && index < text.Length && text[index] == '#') index++;
                while (index < text.Length && (IsIdentifierStart(text[index]) || char.IsDigit(text[index]) ||
                    _structure.AllowsKeyPunctuation(text[index]))) index++;
                var word = text.AsSpan(start, index - start);
                if (_structure.IdentifierKind(word, text.AsSpan(0, start), text.AsSpan(index), keywords.Contains(word)) is { } kind)
                    Add(start, kind);
                continue;
            }
            index++;
        }
        return tokens is null ? [] : tokens;
    }

    private bool UsesSlashComments => _syntax.Comments is FragmentComments.CStyle or FragmentComments.NestedCStyle;

    private bool StartsLineComment(string text, int index) => _syntax.Comments switch
    {
        FragmentComments.CStyle or FragmentComments.NestedCStyle =>
            text.AsSpan(index).StartsWith("//", StringComparison.Ordinal),
        FragmentComments.Hash => text[index] == '#',
        FragmentComments.HashAtBoundary => text[index] == '#' &&
            (index == 0 || char.IsWhiteSpace(text[index - 1]) ||
                (language == FragmentLanguage.Shell && text[index - 1] is ';' or '|' or '&' or '(' or ')' or '<' or '>')),
        _ => false,
    };

    private int SkipBlockComment(string text, int index)
    {
        if (_syntax.Comments != FragmentComments.NestedCStyle)
        {
            var end = text.IndexOf("*/", index, StringComparison.Ordinal);
            if (end < 0) return text.Length;
            _blockDepth = 0;
            return end + 2;
        }
        while (index + 1 < text.Length)
        {
            var remaining = text.AsSpan(index);
            if (remaining.StartsWith("/*", StringComparison.Ordinal)) { _blockDepth++; index += 2; }
            else if (remaining.StartsWith("*/", StringComparison.Ordinal))
            {
                index += 2;
                if (--_blockDepth == 0) return index;
            }
            else index++;
        }
        return text.Length;
    }

    private bool IsIdentifierStart(char value) => char.IsLetter(value) || value is '_' or '@' ||
        (value == '$' && language is FragmentLanguage.JavaScript or FragmentLanguage.TypeScript or FragmentLanguage.Shell or FragmentLanguage.Java) ||
        (value == '#' && language is FragmentLanguage.JavaScript or FragmentLanguage.TypeScript or FragmentLanguage.CSharp);

    private Quote? ReadQuote(string text, ref int index)
    {
        var remaining = text.AsSpan(index);
        var quote = remaining[0];
        if (language == FragmentLanguage.CSharp && remaining.StartsWith("@\"", StringComparison.Ordinal))
        {
            index += 2;
            return new("\"", CanContinue: true, DoubledEscape: true);
        }
        if (language == FragmentLanguage.Rust && quote is 'r' or 'b' or 'c')
        {
            var prefix = quote == 'r' ? 1 : 2;
            if (prefix == 1 || (remaining.Length >= 2 && remaining[1] == 'r'))
            {
                var next = prefix;
                while (next < remaining.Length && remaining[next] == '#') next++;
                if (next < remaining.Length && remaining[next] == '"')
                {
                    index += next + 1;
                    return new("\"" + new string('#', next - prefix), CanContinue: true);
                }
            }
        }
        if (quote == '`' && _syntax.Backticks)
        {
            index++;
            return new("`", CanContinue: true, BackslashEscape: language != FragmentLanguage.Go);
        }
        if (quote != '"' && (quote != '\'' || !_syntax.SingleQuotes)) return null;
        if (language == FragmentLanguage.Rust && quote == '\'' && !StartsRustCharacter(remaining))
            return null;
        var delimiter = quote == '"' ? "\"" : "'";
        var escaped = quote == '"' || language is not (FragmentLanguage.Shell or FragmentLanguage.Yaml or FragmentLanguage.Toml);
        if (remaining.Length >= 3 && remaining[1] == quote && remaining[2] == quote)
        {
            if (_syntax.TripleQuotes && (quote == '"' || language is FragmentLanguage.Python or FragmentLanguage.Toml))
            {
                index += 3;
                return new(quote == '"' ? "\"\"\"" : "'''", CanContinue: true, BackslashEscape: escaped);
            }
            if (language == FragmentLanguage.CSharp && quote == '"')
            {
                var count = 3;
                while (count < remaining.Length && remaining[count] == quote) count++;
                index += count;
                return new(new string(quote, count), CanContinue: true);
            }
        }
        index++;
        return new(delimiter, _syntax.MultilineQuotes, escaped, DoubledEscape: quote == '\'' && language == FragmentLanguage.Yaml);
    }

    private static bool StartsRustCharacter(ReadOnlySpan<char> text)
    {
        if (text.Length < 3) return false;
        var closingQuote = char.IsSurrogatePair(text[1], text[2]) ? 3 : 2;
        return text[1] == '\\' || (closingQuote < text.Length && text[closingQuote] == '\'');
    }

    private int SkipQuote(string text, int index, Quote quote)
    {
        while (index < text.Length)
        {
            if (quote.BackslashEscape && text[index] == '\\') { index = Math.Min(index + 2, text.Length); continue; }
            if (!text.AsSpan(index).StartsWith(quote.Delimiter, StringComparison.Ordinal)) { index++; continue; }
            index += quote.Delimiter.Length;
            if (quote.DoubledEscape && index < text.Length && text[index] == quote.Delimiter[0]) { index++; continue; }
            _continuedQuote = null;
            return index;
        }
        _continuedQuote = quote.CanContinue ? quote : null;
        return text.Length;
    }

    private readonly record struct Quote(string Delimiter, bool CanContinue, bool BackslashEscape = false, bool DoubledEscape = false);
}
