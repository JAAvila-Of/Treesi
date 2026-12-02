using System.Globalization;
using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Domain;

namespace Treesi.Desktop.Tests;

[TestFixture]
public sealed class SourcePresentationTests
{
    [Test]
    public void MultipleEditsHaveSeparateRangesAndUnrelatedLinesKeepOnlyTheirLineBackground()
    {
        var budget = InlineChanges.CellBudget;
        var changes = InlineChanges.Compare("var limit = 10; return oldName;", "var limit = 20; return newName;", ref budget);
        (changes.Before.Count >= 2).Test().BeTrue(); (changes.After.Count >= 2).Test().BeTrue();
        InlineChanges.Compare("abc", "XYZ", ref budget).Test().Be(InlineChanges.Empty);
        InlineChanges.Compare("identical", "identical", ref budget).Test().Be(InlineChanges.Empty);
        InlineChanges.Compare("", "added", ref budget).Before.Count.Test().Be(0);
        (budget >= 0 && budget < InlineChanges.CellBudget).Test().BeTrue();
    }

    [TestCase("a👩🏽‍💻z", "a👨🏽‍💻z")]
    [TestCase("cafe\u0301!", "cafe\u0300!")]
    [TestCase("a🇵🇪z", "a🇨🇱z")]
    public void ChangedRangesNeverSplitUnicodeTextElements(string before, string after)
    {
        var budget = InlineChanges.CellBudget; var changes = InlineChanges.Compare(before, after, ref budget);
        foreach (var (text, spans) in new[] { (before, changes.Before), (after, changes.After) })
        {
            var boundaries = StringInfo.ParseCombiningCharacters(text).Append(text.Length).ToHashSet();
            foreach (var span in spans) { boundaries.Contains(span.Start).Test().BeTrue(); boundaries.Contains(span.Start + span.Length).Test().BeTrue(); }
            spans.Count.Test().BePositive();
        }
    }

    [Test]
    public void ExhaustedBudgetUsesLinearFallbackAndLongLinesAreSkipped()
    {
        var budget = 0;
        var before = new string('a', 300) + "old" + new string('z', 300);
        var after = new string('a', 300) + "new" + new string('z', 300);
        var fallback = InlineChanges.Compare(before, after, ref budget);
        fallback.Before.Single().Test().Be(new TextSpan(300, 3)); fallback.After.Single().Test().Be(new TextSpan(300, 3)); budget.Test().Be(0);
        InlineChanges.Compare(new string('x', 4097), "short", ref budget).Test().Be(InlineChanges.Empty);
    }

    [Test]
    public void LexerKeepsCommentsStringsAndEscapesOutOfKeywordColors()
    {
        var lexer = new FragmentLexer(FragmentLanguage.CSharp);
        var text = "public string name = \"return \\\"true\\\"\"; // false 123";
        var tokens = lexer.Scan(text);
        tokens.Count(token => token.Kind == CodeTokenKind.Keyword).Test().Be(1);
        tokens.Count(token => token.Kind == CodeTokenKind.Type).Test().Be(1);
        tokens.Single(token => token.Kind == CodeTokenKind.String).Start.Test().Be(text.IndexOf('"'));
        tokens.Last().Kind.Test().Be(CodeTokenKind.Comment);
        var escaped = lexer.Scan("var @class = 42;");
        escaped.Count(token => token.Kind == CodeTokenKind.Keyword).Test().Be(1);
        escaped.Single(token => token.Kind == CodeTokenKind.Number).Length.Test().Be(2);
    }

    [Test]
    public void MultilineVerbatimAndRawStringsKeepStateAndJsonHasOnlyItsOwnKeywords()
    {
        var lexer = new FragmentLexer(FragmentLanguage.CSharp);
        lexer.Scan("var text = @\"first");
        lexer.Scan("public \"\"value\"\"\"); return true;").Count(token => token.Kind == CodeTokenKind.Keyword).Test().Be(2);
        lexer.Scan("var text = \"\"\"");
        lexer.Scan("return 42;").Single().Kind.Test().Be(CodeTokenKind.String);
        lexer.Scan("\"\"\"; return false;").Count(token => token.Kind == CodeTokenKind.Keyword).Test().Be(2);
        var json = new FragmentLexer(FragmentLanguage.Json).Scan("{\"true\": false, \"value\": 123, \"type\": \"public\"}");
        json.Count(token => token.Kind == CodeTokenKind.Keyword).Test().Be(1);
        json.Count(token => token.Kind == CodeTokenKind.Number).Test().Be(1);
        new FragmentLexer(FragmentLanguage.Plain).Scan("return true;").Count.Test().Be(0);
    }

    [Test]
    public void BeforeAndAfterStatesStaySeparateAndResetAtHunkBoundaries()
    {
        var removed = new DiffLine(DiffLineKind.Removed, 1, null, "/* old comment");
        var added = new DiffLine(DiffLineKind.Added, null, 1, "var count = 42;");
        var context = new DiffLine(DiffLineKind.Context, 2, 2, "return true;");
        var later = new DiffLine(DiffLineKind.Removed, 30, null, "return false;");
        var diff = new FileDiff("sample.cs", Comparison.Revisions, "", false, [new("@@ -1,2 +1,2 @@", [removed, added, context]), new("@@ -30 +30 @@", [later])]);
        var presentation = DiffPresentation.Create(diff);
        presentation.ForLine(removed)!.Tokens.Single().Kind.Test().Be(CodeTokenKind.Comment);
        presentation.ForLine(added)!.Tokens.Any(token => token.Kind == CodeTokenKind.Number).Test().BeTrue();
        presentation.ForLine(context)!.Tokens.All(token => token.Kind == CodeTokenKind.Keyword).Test().BeTrue();
        presentation.ForLine(later)!.Tokens.Any(token => token.Kind == CodeTokenKind.Keyword).Test().BeTrue();
    }

    [TestCase("app.JSX", FragmentLanguage.JavaScript, "const name = 'value' + 42; // note", "const", "'value'", "// note")]
    [TestCase("app.tsx", FragmentLanguage.TypeScript, "interface Name { value: 'value' | 42 } // note", "interface", "'value'", "// note")]
    [TestCase("app.pyi", FragmentLanguage.Python, "return 'value', 42 # note", "return", "'value'", "# note")]
    [TestCase("lib.rs", FragmentLanguage.Rust, "let name = r#\"value\"#; 42; // note", "let", "r#\"value\"#", "// note")]
    [TestCase("main.go", FragmentLanguage.Go, "return \"value\", 42 // note", "return", "\"value\"", "// note")]
    [TestCase("Main.java", FragmentLanguage.Java, "return \"value\" + 42; // note", "return", "\"value\"", "// note")]
    [TestCase("build.sh", FragmentLanguage.Shell, "if echo 'value' 42; then # note", "if", "'value'", "# note")]
    [TestCase("ci.yml", FragmentLanguage.Yaml, "key: [true, 'value', 42] # note", "true", "'value'", "# note")]
    [TestCase("Cargo.toml", FragmentLanguage.Toml, "key = [true, 'value', 42] # note", "true", "'value'", "# note")]
    [TestCase("settings.jsonc", FragmentLanguage.JsonWithComments, "[true, \"value\", 42] // note", "true", "\"value\"", "// note")]
    public void SupportedTypesProduceSyntaxTokensInDiffs(
        string path, FragmentLanguage language, string text, string keyword, string literal, string comment)
    {
        FragmentLexer.Detect(path).Test().Be(language);
        var line = new DiffLine(DiffLineKind.Added, null, 1, text);
        var diff = new FileDiff(path, Comparison.Head, "", false, [new("@@ -0,0 +1 @@", [line])]);
        var diffTokens = DiffPresentation.Create(diff).ForLine(line)!.Tokens;

        string[] Fragments(CodeTokenKind kind) => diffTokens.Where(token => token.Kind == kind)
            .Select(token => text.Substring(token.Start, token.Length)).ToArray();
        Fragments(CodeTokenKind.Keyword).Contains(keyword).Test().BeTrue();
        Fragments(CodeTokenKind.String).Single().Test().Be(literal);
        Fragments(CodeTokenKind.Number).Single().Test().Be("42");
        Fragments(CodeTokenKind.Comment).Single().Test().Be(comment);
    }

    [TestCase(FragmentLanguage.Python, "name = '''", "return", "'''; return")]
    [TestCase(FragmentLanguage.JavaScript, "const name = \x60", "return", "\x60; return")]
    [TestCase(FragmentLanguage.Go, "name := \x60", "return", "\x60; return")]
    [TestCase(FragmentLanguage.Rust, "let name = r##\"", "return \"#", "\"##; return")]
    public void MultilineQuotesSuppressKeywordsUntilTheClosingDelimiter(FragmentLanguage language, string start, string middle, string end)
    {
        var lexer = new FragmentLexer(language);
        lexer.Scan(start);
        lexer.Scan(middle).Single().Kind.Test().Be(CodeTokenKind.String);
        lexer.Scan(end).Last().Kind.Test().Be(CodeTokenKind.Keyword);
    }

    [TestCase(FragmentLanguage.CSharp, "class Viewer { string Read() => repo.Path; }", "Viewer", CodeTokenKind.Type)]
    [TestCase(FragmentLanguage.CSharp, "class Viewer { string Read() => repo.Path; }", "Read", CodeTokenKind.Function)]
    [TestCase(FragmentLanguage.CSharp, "  #nullable enable", "#nullable", CodeTokenKind.Directive)]
    [TestCase(FragmentLanguage.JavaScript, "const options = { retries: 3 };", "retries", CodeTokenKind.Property)]
    [TestCase(FragmentLanguage.JavaScript, "const options = { retries: 3 };", "options", CodeTokenKind.Variable)]
    [TestCase(FragmentLanguage.TypeScript, "interface Options { enabled: boolean }", "boolean", CodeTokenKind.Type)]
    [TestCase(FragmentLanguage.Python, "@dataclass", "@dataclass", CodeTokenKind.Directive)]
    [TestCase(FragmentLanguage.Python, "def from_path(path: str):", "from_path", CodeTokenKind.Function)]
    [TestCase(FragmentLanguage.Java, "@Override public String name() {", "@Override", CodeTokenKind.Directive)]
    [TestCase(FragmentLanguage.Go, "count := len(items)", "count", CodeTokenKind.Variable)]
    [TestCase(FragmentLanguage.Rust, "println!(\"hello\")", "println", CodeTokenKind.Function)]
    [TestCase(FragmentLanguage.Shell, "echo ${VERSION}", "${VERSION}", CodeTokenKind.Variable)]
    [TestCase(FragmentLanguage.Yaml, "runs-on: ubuntu-latest", "runs-on", CodeTokenKind.Property)]
    [TestCase(FragmentLanguage.Toml, "[[bin.tools]] # note", "bin.tools", CodeTokenKind.Directive)]
    [TestCase(FragmentLanguage.Toml, "project.name = 'treesi'", "project.name", CodeTokenKind.Property)]
    [TestCase(FragmentLanguage.Json, "{\"path\": \"./src\"}", "\"path\"", CodeTokenKind.Property)]
    public void RecognizesStructuralTokensByLanguage(FragmentLanguage language, string text, string expected, CodeTokenKind kind)
    {
        var tokens = new FragmentLexer(language).Scan(text);
        tokens.Where(token => token.Kind == kind)
            .Any(token => text.AsSpan(token.Start, token.Length).SequenceEqual(expected)).Test().BeTrue();
    }

    [TestCase(FragmentLanguage.JavaScript, "const text = 'repo.name(3)'; // build()")]
    [TestCase(FragmentLanguage.Python, "text = 'Class.run()' # def wrong():")]
    [TestCase(FragmentLanguage.Yaml, "url: https://example.org:8080")]
    public void StructureRulesLeaveStringsCommentsAndScalarValuesIntact(FragmentLanguage language, string text)
    {
        var tokens = new FragmentLexer(language).Scan(text);
        tokens.Any(token => token.Kind is CodeTokenKind.Function or CodeTokenKind.Type).Test().BeFalse();
        if (language == FragmentLanguage.Yaml)
            tokens.Count(token => token.Kind == CodeTokenKind.Property).Test().Be(1);
    }

    [Test]
    public void RustRecognizesNestedCommentsAndDoesNotTreatLifetimesAsStrings()
    {
        var lexer = new FragmentLexer(FragmentLanguage.Rust);
        lexer.Scan("/* outer /* nested */ let value").Single().Kind.Test().Be(CodeTokenKind.Comment);
        lexer.Scan("still comment */ pub fn value<'a>(c: &'a str) { 'x'; }")
            .Select(token => token.Kind).SequenceEqual(new[]
            { CodeTokenKind.Comment, CodeTokenKind.Keyword, CodeTokenKind.Keyword, CodeTokenKind.Function, CodeTokenKind.Type, CodeTokenKind.String }).Test().BeTrue();
    }

    [Test]
    public void MetadataAndUnpairedLinesGetNoInlineRangesAndOversizedLexingStopsTheFragment()
    {
        var oldLine = new DiffLine(DiffLineKind.Removed, 1, null, "return oldValue;");
        var marker = new DiffLine(DiffLineKind.Metadata, null, null, "\\ No newline at end of file");
        var newLine = new DiffLine(DiffLineKind.Added, null, 1, "return newValue;");
        var extra = new DiffLine(DiffLineKind.Added, null, 2, "return true;");
        var presentation = DiffPresentation.Create(new("example.cs", Comparison.Revisions, "", false, [new("@@ -1 +1,2 @@", [oldLine, marker, newLine, extra])]));
        presentation.ForLine(marker).Test().BeNull(); presentation.ForLine(extra)!.Changes.Count.Test().Be(0);
        presentation.ForLine(newLine)!.Changes.Count.Test().BePositive();
        var lexer = new FragmentLexer(FragmentLanguage.CSharp); lexer.Scan(new string('a', 4097)); lexer.Scan("return true;").Count.Test().Be(0);
        FragmentLexer.Detect("unknown.txt").Test().Be(FragmentLanguage.Plain); FragmentLexer.Detect("settings.JSON").Test().Be(FragmentLanguage.Json);
    }

    [Test]
    public void TotalCharacterBudgetBoundsRetainedStylesAndJsonDoesNotUseCSharpKeywords()
    {
        var count = DiffPresentation.CharacterBudget / 4096 + 2;
        var lines = Enumerable.Range(1, count).Select(row => new DiffLine(DiffLineKind.Context, row, row, new string('a', 4096))).ToArray();
        var presentation = DiffPresentation.Create(new("bounded.cs", Comparison.Head, "", false, [new($"@@ -1,{count} +1,{count} @@", lines)]));
        var retained = lines.Where(line => presentation.ForLine(line) is not null).Sum(line => line.Text.Length);
        (retained <= DiffPresentation.CharacterBudget).Test().BeTrue(); presentation.ForLine(lines[^1]).Test().BeNull();
        var json = new DiffLine(DiffLineKind.Added, null, 1, "{\"public\": true, \"limit\": 42}");
        var styled = DiffPresentation.Create(new("settings.json", Comparison.Head, "", false, [new("@@ -0,0 +1 @@", [json])])).ForLine(json)!;
        styled.Tokens.Count(token => token.Kind == CodeTokenKind.Keyword).Test().Be(1);
        styled.Tokens.Count(token => token.Kind == CodeTokenKind.Property).Test().Be(2);
    }
}
