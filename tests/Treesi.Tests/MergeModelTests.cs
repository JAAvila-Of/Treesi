using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Domain;

namespace Treesi.Tests;

[TestFixture]
public sealed class MergeModelTests
{
    private static readonly MergeMarkers Markers = new("current-5f1c", "base-5f1c", "incoming-5f1c", 32);
    private static readonly string Open = new string('<', 32) + " current-5f1c\n";
    private static readonly string BaseMark = new string('|', 32) + " base-5f1c\n";
    private static readonly string Separator = new string('=', 32) + "\n";
    private static readonly string Close = new string('>', 32) + " incoming-5f1c\n";

    private const string DescribeCurrent = "        public string Describe(int id) => $\"Order #{id:D6} — totals include tax at the regional rate configured for the current billing period and are rounded to two decimals\";";
    private const string DescribeIncoming = "        public string Describe(int id) => $\"Order {id} (discount {_discount:P0} applied to every positive line, rounded away from zero to two decimals, see the pricing policy document for the full list of exceptions)\";";

    private static readonly string OrdersBase = Text(
        "namespace Playground.Orders",
        "{",
        "    public sealed class OrderService",
        "    {",
        "        private readonly decimal _taxRate = 0.21m;",
        "",
        "        public decimal Total(IReadOnlyList<decimal> lines)",
        "        {",
        "            var sum = 0m;",
        "            foreach (var line in lines)",
        "            {",
        "                if (line > 0)",
        "                {",
        "                    sum += line;",
        "                }",
        "            }",
        "            return sum * (1 + _taxRate);",
        "        }",
        "",
        "        public string Describe(int id) => $\"Order {id}\";",
        "    }",
        "}");

    // `git merge-file -p --diff3 --diff-algorithm=histogram --marker-size=32` (Git 2.48) over the playground's Orders.cs.
    private static readonly string OrdersDiff3 =
        Text("namespace Playground.Orders", "{", "    public sealed class OrderService", "    {")
        + Open + Text("        private readonly decimal _taxRate = 0.19m;")
        + BaseMark + Text("        private readonly decimal _taxRate = 0.21m;")
        + Separator + Text("        private readonly decimal _taxRate = 0.21m;", "        private readonly decimal _discount = 0.10m;")
        + Close
        + Text(
            "",
            "        public decimal Total(IReadOnlyList<decimal> lines)",
            "        {",
            "            var sum = 0m;",
            "            foreach (var line in lines)",
            "            {",
            "                if (line >= 0)",
            "                {",
            "                    sum += line * (1 - _discount);",
            "                }",
            "            }")
        + Open + Text("            return decimal.Round(sum * (1 + _taxRate), 2);")
        + BaseMark + Text("            return sum * (1 + _taxRate);")
        + Separator + Text("            return Math.Round(sum * (1 + _taxRate), 2, MidpointRounding.AwayFromZero);")
        + Close
        + Text("        }", "")
        + Open + Text(DescribeCurrent)
        + BaseMark + Text("        public string Describe(int id) => $\"Order {id}\";")
        + Separator + Text(DescribeIncoming)
        + Close
        + Text("    }", "}");

    // `git merge-file -p --diff-algorithm=histogram --marker-size=32` (default `merge` style): Git joins the last two
    // conflicts, which are only two lines apart.
    private static readonly string OrdersMergeStyle =
        Text("namespace Playground.Orders", "{", "    public sealed class OrderService", "    {")
        + Open + Text("        private readonly decimal _taxRate = 0.19m;")
        + Separator + Text("        private readonly decimal _taxRate = 0.21m;", "        private readonly decimal _discount = 0.10m;")
        + Close
        + Text(
            "",
            "        public decimal Total(IReadOnlyList<decimal> lines)",
            "        {",
            "            var sum = 0m;",
            "            foreach (var line in lines)",
            "            {",
            "                if (line >= 0)",
            "                {",
            "                    sum += line * (1 - _discount);",
            "                }",
            "            }")
        + Open + Text("            return decimal.Round(sum * (1 + _taxRate), 2);", "        }", "", DescribeCurrent)
        + Separator + Text("            return Math.Round(sum * (1 + _taxRate), 2, MidpointRounding.AwayFromZero);", "        }", "", DescribeIncoming)
        + Close
        + Text("    }", "}");

    // The playground's working file after `git merge feature/discounts` (merge.conflictStyle=merge).
    private static readonly string OrdersWorkingFile = OrdersMergeStyle
        .Replace(Open, "<<<<<<< HEAD\n", StringComparison.Ordinal)
        .Replace(Separator, "=======\n", StringComparison.Ordinal)
        .Replace(Close, ">>>>>>> feature/discounts\n", StringComparison.Ordinal);

    // `git diff -U0 --histogram` base -> current.
    private static readonly DiffHunk[] OrdersCurrentHunks =
    [
        Hunk(5, 1, 5, ["        private readonly decimal _taxRate = 0.21m;"], ["        private readonly decimal _taxRate = 0.19m;"]),
        Hunk(12, 1, 12, ["                if (line > 0)"], ["                if (line >= 0)"]),
        Hunk(17, 1, 17, ["            return sum * (1 + _taxRate);"], ["            return decimal.Round(sum * (1 + _taxRate), 2);"]),
        Hunk(20, 1, 20, ["        public string Describe(int id) => $\"Order {id}\";"], [DescribeCurrent])
    ];

    // `git diff -U0 --histogram` base -> incoming.
    private static readonly DiffHunk[] OrdersIncomingHunks =
    [
        Hunk(5, 0, 6, [], ["        private readonly decimal _discount = 0.10m;"]),
        Hunk(14, 1, 15, ["                    sum += line;"], ["                    sum += line * (1 - _discount);"]),
        Hunk(17, 1, 18, ["            return sum * (1 + _taxRate);"], ["            return Math.Round(sum * (1 + _taxRate), 2, MidpointRounding.AwayFromZero);"]),
        Hunk(20, 1, 21, ["        public string Describe(int id) => $\"Order {id}\";"], [DescribeIncoming])
    ];

    [Test]
    public void SplitsGitDiff3OutputIntoRegions()
    {
        var model = MergeModelBuilder.FromGit(OrdersDiff3, Markers, OrdersCurrentHunks, OrdersIncomingHunks, OrdersBase);

        model.Test().NotBeNull();
        model!.Mode.Test().Be(MergeSourceMode.Exact);
        string.Join(",", model.Regions.Select(region => region.Kind)).Test().Be(
            "Unchanged,Conflict,Unchanged,Current,Unchanged,Incoming,Unchanged,Conflict,Unchanged,Conflict,Unchanged");
        model.ConflictCount.Test().Be(3);
        var conflict = model.Regions[1];
        conflict.Current.Test().Be("        private readonly decimal _taxRate = 0.19m;\n");
        conflict.Base.Test().Be("        private readonly decimal _taxRate = 0.21m;\n");
        conflict.Incoming.Test().Be("        private readonly decimal _taxRate = 0.21m;\n        private readonly decimal _discount = 0.10m;\n");
        var current = model.Regions[3];
        current.Base.Test().Be("                if (line > 0)\n");
        current.Current.Test().Be("                if (line >= 0)\n");
        current.Incoming.Test().Be(current.Base);
        var incoming = model.Regions[5];
        incoming.Incoming.Test().Be("                    sum += line * (1 - _discount);\n");
        incoming.Current.Test().Be(incoming.Base);
        model.GitResult.Test().Be(Text(
            "namespace Playground.Orders",
            "{",
            "    public sealed class OrderService",
            "    {",
            "        private readonly decimal _taxRate = 0.21m;",
            "",
            "        public decimal Total(IReadOnlyList<decimal> lines)",
            "        {",
            "            var sum = 0m;",
            "            foreach (var line in lines)",
            "            {",
            "                if (line >= 0)",
            "                {",
            "                    sum += line * (1 - _discount);",
            "                }",
            "            }",
            "            return sum * (1 + _taxRate);",
            "        }",
            "",
            "        public string Describe(int id) => $\"Order {id}\";",
            "    }",
            "}"));
    }

    [Test]
    public void IdenticalChangesOnBothSidesAreBoth()
    {
        DiffHunk[] change = [Hunk(2, 1, 2, ["b"], ["x"])];

        var model = MergeModelBuilder.FromGit("a\nx\nc\n", Markers, change, change, "a\nb\nc\n");

        model.Test().NotBeNull();
        string.Join(",", model!.Regions.Select(region => region.Kind)).Test().Be("Unchanged,Both,Unchanged");
        model.Regions[1].Test().Be(new MergeRegion(MergeRegionKind.Both, "b\n", "x\n", "x\n"));
        model.ConflictCount.Test().Be(0);
        model.GitResult.Test().Be("a\nx\nc\n");
    }

    [Test]
    public void PureInsertionsAttributeToTheirSide()
    {
        var model = MergeModelBuilder.FromGit("1\n2\n3\nn1\nn2\n4\n5\n", Markers, [], [Hunk(3, 0, 4, [], ["n1", "n2"])], "1\n2\n3\n4\n5\n");

        model.Test().NotBeNull();
        string.Join(",", model!.Regions.Select(region => region.Kind)).Test().Be("Unchanged,Incoming,Unchanged");
        model.Regions[0].Base.Test().Be("1\n2\n3\n");
        model.Regions[1].Test().Be(new MergeRegion(MergeRegionKind.Incoming, "", "", "n1\nn2\n"));
        model.Regions[2].Base.Test().Be("4\n5\n");
        model.GitResult.Test().Be("1\n2\n3\nn1\nn2\n4\n5\n");
    }

    [Test]
    public void MarkerLikeContentDoesNotSplitRegions()
    {
        const string baseText = "<<<<<<< old\n=======\nkeep\nvalue = 1\nend\n";
        var diff3 = "<<<<<<< old\n=======\nkeep\n" + Open + "value = 2\n" + BaseMark + "value = 1\n" + Separator + "value = 3\n" + Close + "end\n";

        var model = MergeModelBuilder.FromGit(diff3, Markers, [Hunk(4, 1, 4, ["value = 1"], ["value = 2"])],
            [Hunk(4, 1, 4, ["value = 1"], ["value = 3"])], baseText);

        model.Test().NotBeNull();
        string.Join(",", model!.Regions.Select(region => region.Kind)).Test().Be("Unchanged,Conflict,Unchanged");
        model.Regions[0].Base.Test().Be("<<<<<<< old\n=======\nkeep\n");
        model.Regions[1].Test().Be(new MergeRegion(MergeRegionKind.Conflict, "value = 1\n", "value = 2\n", "value = 3\n"));
        model.GitResult.Test().Be(baseText);
    }

    [Test]
    public void AttributionMismatchReturnsNull()
    {
        var missingHunk = OrdersCurrentHunks.Where((_, index) => index != 1).ToArray();
        DiffHunk[] wrongText = [Hunk(3, 0, 4, [], ["other", "n2"])];

        MergeModelBuilder.FromGit(OrdersDiff3, Markers, missingHunk, OrdersIncomingHunks, OrdersBase).Test().BeNull();
        MergeModelBuilder.FromGit("1\n2\n3\nn1\nn2\n4\n5\n", Markers, [], wrongText, "1\n2\n3\n4\n5\n").Test().BeNull();
        MergeModelBuilder.FromGit(OrdersDiff3, Markers, OrdersCurrentHunks, OrdersIncomingHunks, OrdersBase.Replace("0.21m", "0.22m")).Test().BeNull();
    }

    [Test]
    public void OverlappingHunksOutsideAConflictReturnNull()
    {
        var model = MergeModelBuilder.FromGit("1\nx\ny\n", Markers, [Hunk(2, 2, 2, ["2", "3"], ["x"])], [Hunk(3, 1, 3, ["3"], ["y"])], "1\n2\n3\n");

        model.Test().BeNull();
    }

    [Test]
    public void HunksOutsideTheBaseReturnNull()
    {
        MergeModelBuilder.FromGit("1\n", Markers, [Hunk(int.MaxValue, 1, 1, ["9"], ["x"])], [], "1\n").Test().BeNull();
        MergeModelBuilder.FromGit("1\nx\n", Markers, [Hunk(int.MaxValue - 1, 0, 2, [], ["x"])], [], "1\n").Test().BeNull();
        // The incoming hunk on line 2 overlaps the current change on lines 1-2 but Git wrote no conflict there.
        MergeModelBuilder.FromGit("z\n" + Open + "x\n" + BaseMark + "3\n" + Separator + "y\n" + Close, Markers,
            [Hunk(1, 2, 1, ["1", "2"], ["z"]), Hunk(3, 1, 2, ["3"], ["x"])],
            [Hunk(2, 1, 2, ["2"], ["w"]), Hunk(3, 1, 3, ["3"], ["y"])], "1\n2\n3\n").Test().BeNull();
    }

    [Test]
    public void FromMarkersHonoursAWiderMarkerSize()
    {
        const string working = "a\n<<<<<<<<<< ours\nx\n<<<<<<< inner\n=======\n>>>>>>> inner\n==========\ny\n>>>>>>>>>> theirs\nc\n";

        var wide = MergeModelBuilder.FromMarkers(working, workingMarkerSize: 10);
        var standard = MergeModelBuilder.FromMarkers(working);

        string.Join(",", wide.Regions.Select(region => region.Kind)).Test().Be("Unchanged,Conflict,Unchanged");
        wide.Regions[1].Test().Be(new MergeRegion(MergeRegionKind.Conflict, "", "x\n<<<<<<< inner\n=======\n>>>>>>> inner\n", "y\n"));
        wide.GitResult.Test().Be("a\nc\n");
        standard.ConflictCount.Test().Be(1);
        standard.Regions[1].Test().Be(new MergeRegion(MergeRegionKind.Conflict, "", "", ""));
        new Action(() => MergeModelBuilder.FromMarkers(working, workingMarkerSize: 0)).Test().Throw<ArgumentOutOfRangeException>();
    }

    [Test]
    public void WorkingFileMatchesWithItsOwnMarkerSize()
    {
        const string working = "top\n<<<<<<<<<< HEAD\nmine1\n==========\ntheirs1\n>>>>>>>>>> feature\nkeep one\nkeep two\nkeep three\nkeep four\n"
            + "<<<<<<<<<< HEAD\nmine2\n==========\ntheirs2\n>>>>>>>>>> feature\nbottom\n";

        MergeModelBuilder.MatchesWorkingFile(TwoConflictsMergeStyle, Markers, working, workingMarkerSize: 10).Test().BeTrue();
        MergeModelBuilder.MatchesWorkingFile(TwoConflictsMergeStyle, Markers, working).Test().BeFalse();
        new Action(() => MergeModelBuilder.MatchesWorkingFile(TwoConflictsMergeStyle, Markers, working, workingMarkerSize: 0))
            .Test().Throw<ArgumentOutOfRangeException>();
    }

    [Test]
    public void EditedWorkingFileFallsBackToMarkers()
    {
        const string working = "top\n<<<<<<< HEAD\nmine1\n=======\ntheirs1\n>>>>>>> feature\nkeep one\nkeep two\nkeep three\nkeep four\nmine2 and theirs2\nbottom\n";

        MergeModelBuilder.MatchesWorkingFile(TwoConflictsMergeStyle, Markers, working).Test().BeFalse();
        var fallback = MergeModelBuilder.FromMarkers(working);

        fallback.Mode.Test().Be(MergeSourceMode.MarkersOnly);
        fallback.ConflictCount.Test().Be(1);
        string.Join(",", fallback.Regions.Select(region => region.Kind)).Test().Be("Unchanged,Conflict,Unchanged");
        fallback.Regions[1].Test().Be(new MergeRegion(MergeRegionKind.Conflict, "", "mine1\n", "theirs1\n"));
        fallback.GitResult.Test().Be("top\nkeep one\nkeep two\nkeep three\nkeep four\nmine2 and theirs2\nbottom\n");
    }

    [Test]
    public void MarkersWithBaseSectionKeepTheBase()
    {
        var model = MergeModelBuilder.FromMarkers("a\n<<<<<<< ours\nx\n||||||| base\nb\n=======\ny\n>>>>>>> theirs\nc\n");

        string.Join(",", model.Regions.Select(region => region.Kind)).Test().Be("Unchanged,Conflict,Unchanged");
        model.Regions[1].Test().Be(new MergeRegion(MergeRegionKind.Conflict, "b\n", "x\n", "y\n"));
        model.GitResult.Test().Be("a\nb\nc\n");
    }

    [Test]
    public void MarkersOnlyIgnoresIncompleteOrWiderMarkerBlocks()
    {
        var model = MergeModelBuilder.FromMarkers("<<<<<<<< wide\n=======\n>>>>>>> x\n<<<<<<< open\nno end\n");

        model.ConflictCount.Test().Be(0);
        model.GitResult.Test().Be("<<<<<<<< wide\n=======\n>>>>>>> x\n<<<<<<< open\nno end\n");
    }

    [Test]
    public void CrlfWorkingFileStillMatches()
    {
        const string working = "top\r\n<<<<<<< HEAD\r\nmine1\r\n=======\r\ntheirs1\r\n>>>>>>> feature\r\nkeep one\r\nkeep two\r\nkeep three\r\nkeep four\r\n"
            + "<<<<<<< HEAD\r\nmine2\r\n=======\r\ntheirs2\r\n>>>>>>> feature\r\nbottom\r\n";

        MergeModelBuilder.MatchesWorkingFile(TwoConflictsMergeStyle, Markers, working).Test().BeTrue();
        MergeModelBuilder.MatchesWorkingFile(TwoConflictsMergeStyle, Markers, working.Replace("keep two", "kept two")).Test().BeFalse();
    }

    [Test]
    public void Diff3StyleWorkingFileMatches()
    {
        const string working = "top\n<<<<<<< HEAD\nmine1\n||||||| base\nold1\n=======\ntheirs1\n>>>>>>> feature\nkeep one\nkeep two\nkeep three\nkeep four\n"
            + "<<<<<<< HEAD\nmine2\n||||||| base\nold2\n=======\ntheirs2\n>>>>>>> feature\nbottom\n";

        MergeModelBuilder.MatchesWorkingFile(TwoConflictsDiff3, Markers, working).Test().BeTrue();
        MergeModelBuilder.MatchesWorkingFile(TwoConflictsDiff3, Markers, working.Replace("old2", "older2")).Test().BeFalse();
        MergeModelBuilder.MatchesWorkingFile(TwoConflictsMergeStyle, Markers, working).Test().BeFalse();
    }

    [Test]
    public void DefaultMergeStyleOutputMatchesTheWorkingFile()
    {
        var model = MergeModelBuilder.FromGit(OrdersDiff3, Markers, OrdersCurrentHunks, OrdersIncomingHunks, OrdersBase);

        MergeModelBuilder.MatchesWorkingFile(OrdersMergeStyle, Markers, OrdersWorkingFile).Test().BeTrue();
        MergeModelBuilder.MatchesWorkingFile(OrdersDiff3, Markers, OrdersWorkingFile).Test().BeFalse();
        model!.ConflictCount.Test().Be(3);
    }

    [Test]
    public void MergeStyleMismatchIsDetected()
    {
        var handResolved = OrdersWorkingFile.Replace(
            "<<<<<<< HEAD\n        private readonly decimal _taxRate = 0.19m;\n=======\n        private readonly decimal _taxRate = 0.21m;\n"
            + "        private readonly decimal _discount = 0.10m;\n>>>>>>> feature/discounts\n",
            "        private readonly decimal _taxRate = 0.19m;\n        private readonly decimal _discount = 0.10m;\n", StringComparison.Ordinal);

        handResolved.Test().NotBe(OrdersWorkingFile);
        MergeModelBuilder.MatchesWorkingFile(OrdersMergeStyle, Markers, handResolved).Test().BeFalse();
        MergeModelBuilder.FromMarkers(handResolved).ConflictCount.Test().Be(1);
    }

    [Test]
    public void ConflictSidesWithoutFinalNewlineKeepGitsAddedLineBreakOutOfTheBase()
    {
        // Git ends every conflict section with a line break, even when the file's last line has none.
        var diff3 = "a\n" + Open + "x\n" + BaseMark + "b\n" + Separator + "y\n" + Close;

        var model = MergeModelBuilder.FromGit(diff3, Markers, [Hunk(2, 1, 2, ["b"], ["x"], withoutFinalNewline: true)],
            [Hunk(2, 1, 2, ["b"], ["y"], withoutFinalNewline: true)], "a\nb");

        model.Test().NotBeNull();
        model!.Regions[1].Test().Be(new MergeRegion(MergeRegionKind.Conflict, "b", "x", "y"));
        model.GitResult.Test().Be("a\nb");
    }

    [Test]
    public void CrlfGitOutputKeepsItsLineBreaks()
    {
        var diff3 = "a\r\n" + Crlf(Open) + "x\r\n" + Crlf(BaseMark) + "b\r\n" + Crlf(Separator) + "y\r\n" + Crlf(Close) + "c\r\n";

        var model = MergeModelBuilder.FromGit(diff3, Markers, [Hunk(2, 1, 2, ["b"], ["x"])], [Hunk(2, 1, 2, ["b"], ["y"])], "a\r\nb\r\nc\r\n");

        model.Test().NotBeNull();
        var conflict = model!.Regions[1];
        conflict.Kind.Test().Be(MergeRegionKind.Conflict);
        Visible(conflict.Base).Test().Be(Visible("b\r\n"));
        Visible(conflict.Current).Test().Be(Visible("x\r\n"));
        Visible(conflict.Incoming).Test().Be(Visible("y\r\n"));
        Visible(model.GitResult).Test().Be(Visible("a\r\nb\r\nc\r\n"));
    }

    // FluentOperations' string `Be` does not tell line-break styles apart, so line breaks are compared spelled out.
    private static string Visible(string text) => text.Replace("\r", "\\r", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal);

    private static string Crlf(string line) => line.Replace("\n", "\r\n", StringComparison.Ordinal);

    // Two conflicts four lines apart, as `git merge-file -p` writes them in the default `merge` style and with --diff3.
    private static readonly string TwoConflictsMergeStyle = "top\n" + Open + "mine1\n" + Separator + "theirs1\n" + Close
        + "keep one\nkeep two\nkeep three\nkeep four\n" + Open + "mine2\n" + Separator + "theirs2\n" + Close + "bottom\n";

    private static readonly string TwoConflictsDiff3 = "top\n" + Open + "mine1\n" + BaseMark + "old1\n" + Separator + "theirs1\n" + Close
        + "keep one\nkeep two\nkeep three\nkeep four\n" + Open + "mine2\n" + BaseMark + "old2\n" + Separator + "theirs2\n" + Close + "bottom\n";

    // Builds a hunk the way PatchParser reads a `-U0` patch: texts without line breaks, numbered lines, Git's header.
    private static DiffHunk Hunk(int oldStart, int oldCount, int newStart, string[] removed, string[] added, bool withoutFinalNewline = false)
    {
        var header = $"@@ -{Range(oldStart, oldCount)} +{Range(newStart, added.Length)} @@";
        var noNewline = new DiffLine(DiffLineKind.Metadata, null, null, "\\ No newline at end of file");
        var lines = new List<DiffLine>();
        lines.AddRange(removed.Select((text, index) => new DiffLine(DiffLineKind.Removed, oldStart + index, null, text)));
        if (withoutFinalNewline && removed.Length > 0) lines.Add(noNewline);
        lines.AddRange(added.Select((text, index) => new DiffLine(DiffLineKind.Added, null, newStart + index, text)));
        if (withoutFinalNewline && added.Length > 0) lines.Add(noNewline);
        return new DiffHunk(header, lines);
    }

    private static string Range(int start, int count) => count == 1 ? start.ToString(System.Globalization.CultureInfo.InvariantCulture) : $"{start},{count}";

    private static string Text(params string[] lines) => string.Concat(lines.Select(line => line + "\n"));
}
