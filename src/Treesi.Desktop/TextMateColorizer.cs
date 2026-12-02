using System.Diagnostics;
using TextMateSharp.Grammars;
using TextMateSharp.Internal.Grammars.Reader;
using TextMateSharp.Internal.Themes.Reader;
using TextMateSharp.Internal.Types;
using TextMateSharp.Registry;
using TextMateSharp.Themes;
using Treesi.Domain;

namespace Treesi.Desktop;

internal static class TextMateColorizer
{
    private static readonly TimeSpan FileBudget = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan LineBudget = TimeSpan.FromMilliseconds(75);
    private static readonly IReadOnlyDictionary<string, string> Assets = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["source.cs"] = "csharp.tmLanguage.json",
        ["source.go"] = "go.tmLanguage.json",
        ["source.java"] = "java.tmLanguage.json",
        ["source.js"] = "JavaScript.tmLanguage.json",
        ["source.js.jsx"] = "JavaScriptReact.tmLanguage.json",
        ["source.json"] = "JSON.tmLanguage.json",
        ["source.json.comments"] = "JSONC.tmLanguage.json",
        ["source.python"] = "MagicPython.tmLanguage.json",
        ["source.rust"] = "rust.tmLanguage.json",
        ["source.shell"] = "shell-unix-bash.tmLanguage.json",
        ["source.toml"] = "toml.tmLanguage.json",
        ["source.ts"] = "TypeScript.tmLanguage.json",
        ["source.tsx"] = "TypeScriptReact.tmLanguage.json",
        ["source.yaml"] = "yaml.tmLanguage.json",
        ["text.html.markdown"] = "markdown.tmLanguage.json",
    };

    private static readonly SemaphoreSlim ScanGate = new(1);
    private static (string Scope, IGrammar? Grammar)? _cachedGrammar;

    internal static string? ScopeFor(string path, FragmentLanguage language) => language switch
    {
        FragmentLanguage.CSharp => "source.cs",
        FragmentLanguage.Go => "source.go",
        FragmentLanguage.Java => "source.java",
        FragmentLanguage.JavaScript => Path.GetExtension(path).Equals(".jsx", StringComparison.OrdinalIgnoreCase) ? "source.js.jsx" : "source.js",
        FragmentLanguage.Json => "source.json",
        FragmentLanguage.JsonWithComments => "source.json.comments",
        FragmentLanguage.Markdown => "text.html.markdown",
        FragmentLanguage.Python => "source.python",
        FragmentLanguage.Rust => "source.rust",
        FragmentLanguage.Shell => "source.shell",
        FragmentLanguage.Toml => "source.toml",
        FragmentLanguage.TypeScript => Path.GetExtension(path).Equals(".tsx", StringComparison.OrdinalIgnoreCase) ? "source.tsx" : "source.ts",
        FragmentLanguage.Yaml => "source.yaml",
        _ => null,
    };

    internal static IReadOnlyDictionary<int, IReadOnlyList<CodeToken>>? TryReadTokens(string scope, string text, CancellationToken token)
        => WithGrammar<IReadOnlyDictionary<int, IReadOnlyList<CodeToken>>>(scope, token, grammar =>
        {
            var rows = new Dictionary<int, IReadOnlyList<CodeToken>>();
            IStateStack? state = null;
            using var lines = new StringReader(text);
            var remaining = DiffPresentation.CharacterBudget;
            var started = Stopwatch.GetTimestamp();
            for (var number = 1; remaining > 0 && lines.ReadLine() is { } line; number++)
            {
                token.ThrowIfCancellationRequested();
                remaining -= line.Length + 1;
                if (remaining < 0 || line.Length > FragmentLexer.MaximumLineLength) break;
                if (!TryTokenize(grammar, line, started, ref state, out var tokens)) return null;
                if (tokens.Count > 0) rows.Add(number, tokens);
            }
            return rows;
        });

    internal static DiffPresentation? TryColorDiff(string scope, FileDiff diff, DiffPresentation initial, CancellationToken token)
        => WithGrammar(scope, token, grammar =>
        {
            var colors = new Dictionary<DiffLine, DiffLinePresentation>(ReferenceEqualityComparer.Instance);
            var started = Stopwatch.GetTimestamp();
            var remaining = DiffPresentation.CharacterBudget;
            foreach (var hunk in diff.Hunks)
            {
                IStateStack? before = null, after = null;
                foreach (var line in hunk.Lines)
                {
                    token.ThrowIfCancellationRequested();
                    if (line.Kind == DiffLineKind.Metadata) continue;
                    remaining -= line.Text.Length + 1;
                    if (remaining < 0) return initial.WithColors(colors);
                    if (line.Text.Length > FragmentLexer.MaximumLineLength) break;
                    IReadOnlyList<CodeToken> oldTokens = [], newTokens = [];
                    if ((line.Kind is DiffLineKind.Removed or DiffLineKind.Context) &&
                        !TryTokenize(grammar, line.Text, started, ref before, out oldTokens)) return initial.WithColors(colors);
                    if ((line.Kind is DiffLineKind.Added or DiffLineKind.Context) &&
                        !TryTokenize(grammar, line.Text, started, ref after, out newTokens)) return initial.WithColors(colors);
                    if (initial.ForLine(line) is not { } style) continue;
                    colors[line] = style with
                    {
                        Tokens = line.Kind == DiffLineKind.Removed ? oldTokens : newTokens,
                        BeforeTokens = line.Kind == DiffLineKind.Context ? oldTokens : null,
                    };
                }
            }
            return initial.WithColors(colors);
        });

    private static T? WithGrammar<T>(string scope, CancellationToken token, Func<IGrammar, T?> read) where T : class
    {
        ScanGate.Wait(token);
        try
        {
            if (!Assets.ContainsKey(scope) || GetGrammar(scope) is not { } grammar) return null;
            token.ThrowIfCancellationRequested();
            return read(grammar);
        }
        catch (Exception error) when (error is TypeInitializationException or DllNotFoundException or EntryPointNotFoundException or
            BadImageFormatException or IOException or ArgumentException or InvalidOperationException || error.GetType().Assembly == typeof(Registry).Assembly)
        {
            // The source viewer can still use the bounded local lexer without a grammar.
            return null;
        }
        finally { ScanGate.Release(); }
    }

    private static bool TryTokenize(IGrammar grammar, string text, long started, ref IStateStack? state, out IReadOnlyList<CodeToken> tokens)
    {
        tokens = [];
        var lineStarted = Stopwatch.GetTimestamp();
        var available = FileBudget - Stopwatch.GetElapsedTime(started, lineStarted);
        if (available <= TimeSpan.Zero) return false;
        var allowance = available < LineBudget ? available : LineBudget;
        var result = grammar.TokenizeLine(text, state, allowance);
        if (Stopwatch.GetElapsedTime(lineStarted) >= allowance) return false;
        state = result.RuleStack;
        tokens = ReadLine(result.Tokens, text.Length) ?? [];
        return true;
    }

    private static IGrammar? GetGrammar(string scope)
    {
        if (_cachedGrammar is { } cached && cached.Scope == scope) return cached.Grammar;
        _cachedGrammar = null;
        var grammar = new Registry(new EmbeddedGrammars(scope)).LoadGrammar(scope);
        // Compile the trusted grammar with empty input before starting the budget for repository text.
        grammar?.TokenizeLine(string.Empty);
        _cachedGrammar = (scope, grammar);
        return grammar;
    }

    private static IReadOnlyList<CodeToken>? ReadLine(IToken[] tokens, int length)
    {
        List<CodeToken>? styled = null;
        foreach (var token in tokens)
        {
            var start = token.StartIndex;
            var end = Math.Min(token.EndIndex, length);
            if (start < 0 || start >= end || Classify(token.Scopes) is not { } kind) continue;
            styled ??= [];
            if (styled.Count > 0 && styled[^1] is var previous && previous.Kind == kind && previous.Start + previous.Length == start)
                styled[^1] = previous with { Length = end - previous.Start };
            else
                styled.Add(new(start, end - start, kind));
        }
        return styled;
    }

    private static CodeTokenKind? Classify(List<string> scopes)
    {
        for (var index = scopes.Count - 1; index > 0; index--)
        {
            var scope = scopes[index].AsSpan();
            if (scope.StartsWith("comment.", StringComparison.Ordinal)) return CodeTokenKind.Comment;
            if (scope.StartsWith("markup.", StringComparison.Ordinal) && ClassifyMarkup(scope) is { } markup)
                return markup;
            if (scope.StartsWith("constant.character.escape", StringComparison.Ordinal) ||
                scope.StartsWith("meta.preprocessor", StringComparison.Ordinal) ||
                scope.StartsWith("storage.type.attribute", StringComparison.Ordinal)) return CodeTokenKind.Directive;
            if (scope.StartsWith("constant.numeric", StringComparison.Ordinal)) return CodeTokenKind.Number;
            if (scope.StartsWith("variable.other.property", StringComparison.Ordinal) ||
                scope.StartsWith("variable.object.property", StringComparison.Ordinal) ||
                scope.StartsWith("variable.other.key", StringComparison.Ordinal) ||
                scope.StartsWith("support.type.property-name", StringComparison.Ordinal) ||
                scope.StartsWith("entity.other.attribute-name", StringComparison.Ordinal) ||
                scope.StartsWith("entity.name.tag.yaml", StringComparison.Ordinal) ||
                scope.StartsWith("string.other.link", StringComparison.Ordinal)) return CodeTokenKind.Property;
            if (scope.StartsWith("string.", StringComparison.Ordinal)) return CodeTokenKind.String;
            if (scope.StartsWith("entity.name.type", StringComparison.Ordinal) ||
                scope.StartsWith("entity.name.tag", StringComparison.Ordinal) ||
                scope.StartsWith("support.type", StringComparison.Ordinal) ||
                scope.StartsWith("support.class", StringComparison.Ordinal) ||
                scope.StartsWith("storage.type.primitive", StringComparison.Ordinal)) return CodeTokenKind.Type;
            if (scope.StartsWith("entity.name.function", StringComparison.Ordinal) ||
                scope.StartsWith("support.function", StringComparison.Ordinal) ||
                scope.StartsWith("entity.name.macro", StringComparison.Ordinal)) return CodeTokenKind.Function;
            if (scope.StartsWith("variable.", StringComparison.Ordinal)) return CodeTokenKind.Variable;
            if (scope.StartsWith("keyword.", StringComparison.Ordinal) ||
                scope.StartsWith("storage.", StringComparison.Ordinal) ||
                scope.StartsWith("constant.language", StringComparison.Ordinal)) return CodeTokenKind.Keyword;
        }
        return null;
    }

    private static CodeTokenKind? ClassifyMarkup(ReadOnlySpan<char> scope)
    {
        if (scope.StartsWith("markup.heading", StringComparison.Ordinal)) return CodeTokenKind.Type;
        if (scope.StartsWith("markup.bold", StringComparison.Ordinal) ||
            scope.StartsWith("markup.italic", StringComparison.Ordinal) ||
            scope.StartsWith("markup.strikethrough", StringComparison.Ordinal)) return CodeTokenKind.Keyword;
        if (scope.StartsWith("markup.underline.link", StringComparison.Ordinal)) return CodeTokenKind.Property;
        if (scope.StartsWith("markup.inline.raw", StringComparison.Ordinal) ||
            scope.StartsWith("markup.raw", StringComparison.Ordinal) ||
            scope.StartsWith("markup.fenced_code", StringComparison.Ordinal)) return CodeTokenKind.String;
        if (scope.StartsWith("markup.quote", StringComparison.Ordinal)) return CodeTokenKind.Comment;
        return null;
    }

    private sealed class EmbeddedGrammars(string rootScope) : IRegistryOptions
    {
        public IRawGrammar? GetGrammar(string scopeName)
        {
            // Markdown fences and shell heredocs can reference many other grammars. Keep one root grammar per viewer.
            if (scopeName != rootScope || !Assets.TryGetValue(scopeName, out var file)) return null;
            using var stream = typeof(EmbeddedGrammars).Assembly.GetManifestResourceStream($"Treesi.Desktop.Assets.Syntax.{file}")
                ?? throw new IOException("The embedded syntax grammar is missing.");
            using var reader = new StreamReader(stream);
            return GrammarReader.ReadGrammarSync(reader);
        }

        public IRawTheme? GetTheme(string scopeName) => null;
        public IRawTheme GetDefaultTheme()
        {
            // The engine requires a theme. Treesi maps the returned scopes to its own brushes.
            using var stream = new MemoryStream("""{"name":"Treesi","settings":[]}"""u8.ToArray());
            using var reader = new StreamReader(stream);
            return ThemeReader.ReadThemeSync(reader);
        }
        public ICollection<string>? GetInjections(string scopeName) => null;
    }
}
