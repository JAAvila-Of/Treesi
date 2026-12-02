using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Domain;

namespace Treesi.Tests;

[TestFixture]
public sealed class WordMergeTests
{
    [Test]
    public void DisjointEditsOnTheSameLineMerge()
    {
        var merged = WordMerge.TryMerge("a = 1; b = 2;", "a = 10; b = 2;", "a = 1; b = 20;", out var text);

        merged.Test().BeTrue();
        text.Test().Be("a = 10; b = 20;");
    }

    [Test]
    public void PlaygroundTaxRateConflictIsSimple()
    {
        const string taxRate = "        private readonly decimal _taxRate = 0.21m;\n";
        const string discount = "        private readonly decimal _discount = 0.10m;\n";

        var merged = WordMerge.TryMerge(taxRate, taxRate.Replace("0.21m", "0.19m", StringComparison.Ordinal), taxRate + discount, out var text);

        merged.Test().BeTrue();
        text.Test().Be("        private readonly decimal _taxRate = 0.19m;\n" + discount);
    }

    [Test]
    public void OverlappingEditsAreNotSimple()
    {
        var merged = WordMerge.TryMerge("a = 1;", "a = 2;", "a = 3;", out var text);

        merged.Test().BeFalse();
        text.Test().Be(string.Empty);
    }

    [Test]
    public void OversizedRegionsAreNotSimple()
    {
        // "x" separated by single spaces: 2,001 words and 2,000 runs of whitespace make 4,001 tokens.
        var oversized = string.Join(' ', Enumerable.Repeat("x", 2_001));
        // 3,999 tokens, and 4,000 with the added `;`.
        var largest = string.Join(' ', Enumerable.Repeat("x", 2_000));

        WordMerge.TryMerge(oversized, oversized + ";", oversized, out _).Test().BeFalse();
        WordMerge.TryMerge("x", oversized, "x", out _).Test().BeFalse();
        WordMerge.TryMerge(largest, largest + ";", largest, out var merged).Test().BeTrue();
        merged.Test().Be(largest + ";");
    }

    [Test]
    public void IdenticalChangesOnBothSidesMergeOnce()
    {
        var merged = WordMerge.TryMerge("call(a, b);", "call(a, c);", "call(a, c);", out var text);

        merged.Test().BeTrue();
        text.Test().Be("call(a, c);");
    }

    [Test]
    public void DifferentInsertionsAtTheSamePointAreNotSimple()
    {
        WordMerge.TryMerge("f(a);", "f(a, b);", "f(a, c);", out _).Test().BeFalse();
    }

    [Test]
    public void ChangesThatTouchAreNotSimple()
    {
        // Current replaces `a`, incoming replaces the `.` right after it: no token between them.
        WordMerge.TryMerge("a.b", "x.b", "a,b", out _).Test().BeFalse();
        // One token apart they merge.
        WordMerge.TryMerge("a.b", "x.b", "a.y", out var merged).Test().BeTrue();
        merged.Test().Be("x.y");
    }

    [Test]
    public void OneSidedChangesTakeThatSide()
    {
        WordMerge.TryMerge("keep\nold\n", "keep\nold\n", "keep\nnew\n", out var merged).Test().BeTrue();
        merged.Test().Be("keep\nnew\n");
    }
}
