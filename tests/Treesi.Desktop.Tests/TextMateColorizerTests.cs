using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Domain;

namespace Treesi.Desktop.Tests;

[TestFixture]
public sealed class TextMateColorizerTests
{
    [TestCase("View.TSX", "const view = <Widget value={42} />;", "Widget", CodeTokenKind.Type)]
    [TestCase("Value.cs", "var message = $\"Count: {count + 42}\";", "42", CodeTokenKind.Number)]
    [TestCase("value.rs", "let message = \"value: \\n\";", "\\n", CodeTokenKind.Directive)]
    public void BundledGrammarSuppliesTokensBeyondTheLocalLexer(string path, string text, string expected, CodeTokenKind kind)
    {
        var language = FragmentLexer.Detect(path);
        var scope = TextMateColorizer.ScopeFor(path, language)!;
        var result = TextMateColorizer.TryReadTokens(scope, text, CancellationToken.None);
        (result is not null).Test().BeTrue();
        ContainsColor(result![1], text, expected, kind).Test().BeTrue();
        ContainsColor(new FragmentLexer(language).Scan(text), text, expected, kind).Test().BeFalse();
    }

    [Test]
    public void FilesKeepMultilineContextWhileDiffsResetAtHunkBoundaries()
    {
        const string line = "return value;";
        var files = TextMateColorizer.TryReadTokens("source.ts", $"/* Start\n{line}\n*/", CancellationToken.None);
        (files is not null).Test().BeTrue();
        files![2].Single().Kind.Test().Be(CodeTokenKind.Comment);

        var patchLine = new DiffLine(DiffLineKind.Added, null, 20, line);
        var diff = new FileDiff("example.ts", Comparison.Head, "", false, [new("@@ -19,0 +20 @@", [patchLine])]);
        ContainsColor(DiffPresentation.Create(diff).ForLine(patchLine)!.Tokens, line, "return", CodeTokenKind.Keyword).Test().BeTrue();
    }

    [Test]
    public void DiffGrammarSeparatesSidesAndResetsAcrossMissingContext()
    {
        var removed = new DiffLine(DiffLineKind.Removed, 8, null, "/*");
        var template = new DiffLine(DiffLineKind.Added, null, 8, "const message = `value: ${42}`;");
        var shared = new DiffLine(DiffLineKind.Context, 9, 9, "return value;");
        var tooLong = new DiffLine(DiffLineKind.Context, 10, 10, new string('x', FragmentLexer.MaximumLineLength + 1));
        var skipped = new DiffLine(DiffLineKind.Context, 11, 11, "return value;");
        var later = new DiffLine(DiffLineKind.Context, 22, 22, "return value;");
        var diff = new FileDiff("view.ts", Comparison.Head, "", false,
            [new("@@ -8,4 +8,4 @@", [removed, template, shared, tooLong, skipped]), new("@@ -22 +22 @@", [later])]);
        var result = TextMateColorizer.TryColorDiff("source.ts", diff, DiffPresentation.Create(diff), CancellationToken.None);
        (result is not null).Test().BeTrue();
        ContainsColor(result!.ForLine(template)!.Tokens, template.Text, "42", CodeTokenKind.Number).Test().BeTrue();
        result.ForLine(shared)!.BeforeTokens!.Single().Kind.Test().Be(CodeTokenKind.Comment);
        ContainsColor(result.ForLine(shared)!.Tokens, shared.Text, "return", CodeTokenKind.Keyword).Test().BeTrue();
        result.ForLine(skipped)!.Tokens.Count.Test().Be(0);
        ContainsColor(result.ForLine(later)!.BeforeTokens!, later.Text, "return", CodeTokenKind.Keyword).Test().BeTrue();
    }

    [TestCase("main.go", "package main", "package", CodeTokenKind.Keyword)]
    [TestCase("Main.java", "class Main {}", "class", CodeTokenKind.Keyword)]
    [TestCase("App.jsx", "const app = <Widget />;", "Widget", CodeTokenKind.Type)]
    [TestCase("app.mjs", "const size = 42;", "42", CodeTokenKind.Number)]
    [TestCase("settings.json", "{\"limit\": 42}", "42", CodeTokenKind.Number)]
    [TestCase("settings.jsonc", "// configured limit", "// configured limit", CodeTokenKind.Comment)]
    [TestCase("main.pyi", "return None", "return", CodeTokenKind.Keyword)]
    [TestCase("build.bash", "echo \"ready\"", "\"ready\"", CodeTokenKind.String)]
    [TestCase("ci.yaml", "steps: 42", "42", CodeTokenKind.Number)]
    [TestCase("Cargo.toml", "version = \"0.1\"", "version", CodeTokenKind.Property)]
    [TestCase("README.MD", "# Treesi", "Treesi", CodeTokenKind.Type)]
    [TestCase("CONTRIBUTING.markdown", "Use `git status` here.", "git status", CodeTokenKind.String)]
    [TestCase("README.md", "Try **Treesi** or see [docs](./docs).", "Treesi", CodeTokenKind.Keyword)]
    [TestCase("README.md", "Try **Treesi** or see [docs](./docs).", "./docs", CodeTokenKind.Property)]
    [TestCase("README.md", "> Review changes here.", "Review changes", CodeTokenKind.Comment)]
    public void FileExtensionsResolveToWorkingBundledGrammars(string path, string text, string expected, CodeTokenKind kind)
    {
        var scope = TextMateColorizer.ScopeFor(path, FragmentLexer.Detect(path));
        (scope is not null).Test().BeTrue();
        var result = TextMateColorizer.TryReadTokens(scope!, text, CancellationToken.None);
        (result is not null).Test().BeTrue();
        ContainsColor(result![1], text, expected, kind).Test().BeTrue();
    }

    [Test]
    public void MarkdownFencesKeepCodeColorWithoutLoadingAnEmbeddedGrammar()
    {
        const string text = "Before\n```typescript\nconst count = 42;\n```\nAfter";
        var scope = TextMateColorizer.ScopeFor("README.md", FragmentLanguage.Markdown)!;
        var result = TextMateColorizer.TryReadTokens(scope, text, CancellationToken.None);
        (result is not null).Test().BeTrue();
        ContainsColor(result![3], "const count = 42;", "const count = 42;", CodeTokenKind.String).Test().BeTrue();
        result.ContainsKey(5).Test().BeFalse();
    }

    [Test]
    public void MissingGrammarUsesTheLocalLexerAndCancelledRequestsStop()
    {
        const string text = "const value = 42;";
        (TextMateColorizer.TryReadTokens("missing", text, CancellationToken.None) is null).Test().BeTrue();
        var fallback = FileSyntaxColors.ReadLocalTokens(FragmentLanguage.TypeScript, text, CancellationToken.None);
        ContainsColor(fallback[1], "const value = 42;", "const", CodeTokenKind.Keyword).Test().BeTrue();
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Action read = () => TextMateColorizer.TryReadTokens("source.ts", "const value = 42;", cancelled.Token);
        read.Test().Throw<OperationCanceledException>();
    }

    private static bool ContainsColor(IEnumerable<CodeToken> tokens, string line, string expected, CodeTokenKind kind) =>
        tokens.Any(token => token.Kind == kind && line.AsSpan(token.Start, token.Length).Contains(expected, StringComparison.Ordinal));
}
