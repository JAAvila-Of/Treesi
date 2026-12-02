namespace Treesi.Desktop;

// Local syntax cues. Resolution of names belongs to a complete language parser.
internal readonly struct FragmentStructure(FragmentLanguage language)
{
    private static readonly IReadOnlyDictionary<FragmentLanguage, HashSet<string>> Types = new Dictionary<FragmentLanguage, HashSet<string>>
    {
        [FragmentLanguage.CSharp] = Words("bool byte char decimal double dynamic float int long nint nuint object sbyte short string uint ulong ushort void"),
        [FragmentLanguage.Java] = Words("boolean byte char double float int long short void Boolean Byte Character Double Float Integer Long Short String"),
        [FragmentLanguage.TypeScript] = Words("any bigint boolean never number object string symbol unknown void"),
        [FragmentLanguage.Python] = Words("bool bytes dict float int list object set str tuple"),
        [FragmentLanguage.Rust] = Words("bool char f32 f64 i8 i16 i32 i64 i128 isize str u8 u16 u32 u64 u128 usize Self"),
        [FragmentLanguage.Go] = Words("any bool byte complex64 complex128 error float32 float64 int int8 int16 int32 int64 rune string uint uint8 uint16 uint32 uint64 uintptr"),
    };
    private readonly HashSet<string>? _types = Types.GetValueOrDefault(language);

    private bool UsesObjectKeys => language is FragmentLanguage.JavaScript or FragmentLanguage.TypeScript;
    private bool IsJson => language is FragmentLanguage.Json or FragmentLanguage.JsonWithComments;

    public CodeTokenKind QuotedKind(ReadOnlySpan<char> suffix) =>
        ((IsJson || UsesObjectKeys || language is FragmentLanguage.Yaml or FragmentLanguage.Toml) && IsKeySeparator(suffix.TrimStart()))
            ? CodeTokenKind.Property : CodeTokenKind.String;

    public CodeTokenKind? IdentifierKind(ReadOnlySpan<char> word, ReadOnlySpan<char> prefix, ReadOnlySpan<char> suffix, bool isKeyword)
    {
        if (IsJson) return isKeyword ? CodeTokenKind.Keyword : null;
        var next = suffix.TrimStart();
        if (language is FragmentLanguage.Yaml or FragmentLanguage.Toml)
        {
            if (IsKeySeparator(next)) return CodeTokenKind.Property;
            return isKeyword ? CodeTokenKind.Keyword : null;
        }

        var before = prefix.TrimEnd();
        if (language == FragmentLanguage.Shell)
        {
            if (word[0] == '$' || (before.IsEmpty && IsAssignment(next))) return CodeTokenKind.Variable;
            if (!isKeyword && (next.StartsWith("()", StringComparison.Ordinal) ||
                (before.IsEmpty && word is "echo" or "printf" or "read" or "cd" or "test" or "source" or "export" or "set")))
                return CodeTokenKind.Function;
            return isKeyword ? CodeTokenKind.Keyword : null;
        }

        if (word[0] == '@' && (language == FragmentLanguage.Java ||
            (language == FragmentLanguage.Python && before.IsEmpty))) return CodeTokenKind.Directive;
        if (language == FragmentLanguage.CSharp && word[0] == '#' && before.IsEmpty) return CodeTokenKind.Directive;
        if ((UsesObjectKeys && IsKeySeparator(next) && (before.IsEmpty || before[^1] is '{' or ',')) ||
            (!before.IsEmpty && before[^1] == '.' && (before.Length == 1 || before[^2] != '.')))
            return next is ['(', ..] ? CodeTokenKind.Function : CodeTokenKind.Property;

        if (_types?.GetAlternateLookup<ReadOnlySpan<char>>().Contains(word) == true) return CodeTokenKind.Type;
        if (isKeyword) return CodeTokenKind.Keyword;
        var previous = LastWord(before);
        if (IsTypeIntroducer(previous)) return CodeTokenKind.Type;
        if (IsFunctionIntroducer(previous) || next is ['(', ..] ||
            (language == FragmentLanguage.Rust && next is ['!', '(' or '[' or '{', ..])) return CodeTokenKind.Function;
        if (IsVariableIntroducer(previous) ||
            (before.IsEmpty && (IsAssignment(next) || (language == FragmentLanguage.Go && next is [':', '=', ..]))))
            return CodeTokenKind.Variable;
        return null;
    }

    public bool AllowsKeyPunctuation(char character) => language switch
    {
        FragmentLanguage.Yaml or FragmentLanguage.Toml => character is '-' or '.',
        _ => false,
    };

    public int ShellExpansionLength(ReadOnlySpan<char> text)
    {
        if (language != FragmentLanguage.Shell || !text.StartsWith("${", StringComparison.Ordinal)) return 0;
        var end = 2;
        if (end >= text.Length || !(char.IsAsciiLetter(text[end]) || text[end] == '_')) return 0;
        while (end < text.Length && (char.IsAsciiLetterOrDigit(text[end]) || text[end] == '_')) end++;
        return end < text.Length && text[end] == '}' ? end + 1 : 0;
    }

    public bool TryReadTomlSection(ReadOnlySpan<char> text, out int start, out int length)
    {
        start = length = 0;
        if (language != FragmentLanguage.Toml) return false;
        var header = text.TrimStart();
        if (header.IsEmpty || header[0] != '[') return false;
        var brackets = header.StartsWith("[[", StringComparison.Ordinal) ? 2 : 1;
        var closing = header[brackets..].IndexOf(brackets == 2 ? "]]" : "]", StringComparison.Ordinal);
        if (closing < 1) return false;
        if (header.Slice(brackets, closing).IndexOfAny(',', '=', '[') >= 0) return false;
        var tail = header[(brackets + closing + brackets)..].TrimStart();
        if (!tail.IsEmpty && tail[0] != '#') return false;
        start = text.Length - header.Length + brackets;
        length = closing;
        return true;
    }

    private bool IsKeySeparator(ReadOnlySpan<char> next) => language switch
    {
        FragmentLanguage.Toml => next is ['=', ..],
        FragmentLanguage.Yaml => next is [':', ..] &&
            (next.Length == 1 || char.IsWhiteSpace(next[1]) || next[1] is '[' or '{' or ']' or '}' or ','),
        _ => next is [':', ..],
    };

    private bool IsTypeIntroducer(ReadOnlySpan<char> previous) => language switch
    {
        FragmentLanguage.Rust => previous is "struct" or "enum" or "trait" or "type" or "impl",
        FragmentLanguage.Go => previous is "type",
        FragmentLanguage.Python => previous is "class",
        FragmentLanguage.TypeScript => previous is "class" or "interface" or "enum" or "type" or "extends" or "implements" or "new",
        FragmentLanguage.JavaScript => previous is "class" or "extends" or "new",
        FragmentLanguage.Java or FragmentLanguage.CSharp => previous is "class" or "interface" or "enum" or "struct" or "record" or "extends" or "implements" or "new",
        _ => false,
    };

    private bool IsFunctionIntroducer(ReadOnlySpan<char> previous) => language switch
    {
        FragmentLanguage.Python => previous is "def",
        FragmentLanguage.Rust => previous is "fn",
        FragmentLanguage.Go => previous is "func",
        FragmentLanguage.JavaScript or FragmentLanguage.TypeScript => previous is "function",
        _ => false,
    };

    private bool IsVariableIntroducer(ReadOnlySpan<char> previous) => language switch
    {
        FragmentLanguage.Rust => previous is "let" or "mut" or "const" or "static",
        FragmentLanguage.Go => previous is "var" or "const",
        FragmentLanguage.JavaScript or FragmentLanguage.TypeScript => previous is "let" or "const" or "var",
        FragmentLanguage.CSharp => previous is "var",
        _ => false,
    };

    private static bool IsAssignment(ReadOnlySpan<char> next) =>
        next is ['=', ..] && (next.Length == 1 || next[1] is not ('=' or '>'));

    private static ReadOnlySpan<char> LastWord(ReadOnlySpan<char> prefix)
    {
        var start = prefix.Length;
        while (start > 0 && (char.IsLetterOrDigit(prefix[start - 1]) || prefix[start - 1] is '_' or '@' or '$')) start--;
        return prefix[start..];
    }

    private static HashSet<string> Words(string words) => new(words.Split(' '), StringComparer.Ordinal);
}
