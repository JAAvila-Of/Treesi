using AvaloniaEdit.Document;
using JAAvila.FluentOperations;
using NUnit.Framework;

namespace Treesi.Desktop.Tests;

[TestFixture]
public sealed class IndentGuideLayoutTests
{
    private sealed class Source(Func<int, int> start) : IIndentRowSource
    {
        public int ContentStart(int row) => start(row);
    }

    private const string Sample = "class A\n{\n    void M()\n    {\n        x();\n\n        y();\n    }\n}";

    private static IndentGuideLayout Layout(string text, IIndentRowSource? rows = null, int tabSize = 4) =>
        new(new TextDocument(text), rows, tabSize);

    private static int[] Depths(IndentGuideLayout layout, int rows) => Enumerable.Range(1, rows).Select(layout.Depth).ToArray();

    [Test]
    public void IndentUnitIsInferredFromTheDominantSpacing()
    {
        Layout("a:\n  b:\n    c: 1\n  d: 2\n").Unit.Test().Be(new IndentUnit(2, false));
        Layout("class A\n{\n    int x;\n    void M()\n    {\n        y();\n    }\n}").Unit.Test().Be(new IndentUnit(4, false));
        Layout("class A\n{\n    void M()\n    {\n        a(1,\n          2);\n        b(1,\n          2);\n        c(1,\n          2);\n    }\n}").Unit.Test().Be(new IndentUnit(4, false));
        Layout("[\n  {\n    \"k0\": 1,\n    \"k1\": 1,\n    \"k2\": 1,\n    \"k3\": 1,\n    \"k4\": 1,\n  }\n]").Unit.Test().Be(new IndentUnit(2, false));
        Layout("a:\n  b:\n    c: 1\n    d: >\n        long text\n    e: 1\n  f:\n    g: 1").Unit.Test().Be(new IndentUnit(2, false));
        Layout(Dto()).Unit.Test().Be(new IndentUnit(4, false));
        Layout(Rows(8, 8, 8, 12, 12, 8, 8)).Unit.Test().Be(new IndentUnit(4, false));
        Layout(Rows(8, 30, 30, 30, 8)).Unit.Test().Be(new IndentUnit(4, false));
        Layout("a\n   b\n      c\n   d").Unit.Test().Be(new IndentUnit(3, false));
        Layout("a\n        b\n                c\n        d").Unit.Test().Be(new IndentUnit(8, false));
    }

    [Test]
    public void RowsAcrossABreakAreNotNeighboursForSteps()
    {
        const string text = "        a\nsep\n                b";
        Layout("        a\n                b").Unit.Test().Be(new IndentUnit(8, false));
        Layout(text, new Source(row => row == 2 ? IndentGuideLayout.BreakRow : 0)).Unit.Test().Be(new IndentUnit(4, false));
    }

    private static string Rows(params int[] indents) => string.Join('\n', indents.Select(n => new string(' ', n) + "x"));

    private static string Dto() => string.Join('\n', new[] { "namespace N", "{", "    public class D", "    {" }
        .Concat(Enumerable.Range(0, 20).Select(i => $"        public int P{i} {{ get; set; }}")).Concat(["    }", "}"]));

    [Test]
    public void TabIndentedTextUsesTheTabWidth()
    {
        const string text = "a\n\tb\n\t\tc\n\td";
        Layout(text).Unit.Test().Be(new IndentUnit(4, true));
        Layout(text, tabSize: 8).Unit.Test().Be(new IndentUnit(8, true));
    }

    [Test]
    public void UnindentedTextFallsBackToFour() => Layout("a\nb").Unit.Test().Be(new IndentUnit(4, false));

    [Test]
    public void DepthCountsLevelsAfterTheContentColumn()
    {
        Depths(Layout("a\n    b\n        c\n      d"), 4).SequenceEqual([0, 1, 2, 1]).Test().BeTrue();
        var prefixed = Layout("+a\n+    b\n-        c", new Source(_ => 1));
        Depths(prefixed, 3).SequenceEqual([0, 1, 2]).Test().BeTrue();
        var tabs = Layout("+\t\tb", new Source(_ => 1));
        tabs.Depth(1).Test().Be(2);
        tabs.Unit.GuideColumn(1, 1).Test().Be(4);
    }

    [Test]
    public void BlankRowsContinueTheEnclosingBlock()
    {
        Layout("if\n    a\n\n    b\nc").Depth(3).Test().Be(1);
        Layout("    a\n\nb").Depth(2).Test().Be(0);
        Layout("        a\n\n    b").Depth(2).Test().Be(1);
    }

    [Test]
    public void BreakRowsStopGuides()
    {
        var layout = Layout("    a\nsep\n\n    b", new Source(row => row == 2 ? IndentGuideLayout.BreakRow : 0));
        layout.Depth(2).Test().Be(0);
        layout.Depth(3).Test().Be(0);
        layout.Depth(4).Test().Be(1);

        var blank = Layout("    a\n\n    b", new Source(row => row == 2 ? IndentGuideLayout.BlankRow : 0));
        blank.Depth(2).Test().Be(1);
    }

    [Test]
    public void ActiveGuideIsTheInnermostBlockAroundTheCaret()
    {
        var layout = Layout(Sample);
        layout.Active(5, 5).Test().Be(new ActiveGuide(1, 5, 7));
        layout.Active(4, 4).Test().Be(new ActiveGuide(1, 5, 7));
        layout.Active(3, 3).Test().Be(new ActiveGuide(0, 3, 8));
        layout.Active(1, 1).Test().BeNull();
        layout.Active(5, 8).Test().Be(new ActiveGuide(0, 3, 8));
    }

    [Test]
    public void DegenerateDocumentsHaveNoGuides()
    {
        Depths(Layout(""), 3).All(d => d == 0).Test().BeTrue();
        Depths(Layout("   \n\t\n"), 4).All(d => d == 0).Test().BeTrue();
        var breaks = Layout("    a\n    b", new Source(_ => IndentGuideLayout.BreakRow));
        Depths(breaks, 3).All(d => d == 0).Test().BeTrue();
        Layout("").Active(1, 1).Test().BeNull();
    }

    [Test]
    public void InferenceReadsAtMostTheSampleLimit()
    {
        var layout = Layout(string.Join('\n', Enumerable.Repeat("    x", 10_000)));
        layout.ResetCounter();
        _ = layout.Unit;
        (layout.RowsMeasured <= IndentGuideLayout.SampleLimit).Test().BeTrue();
    }
}
