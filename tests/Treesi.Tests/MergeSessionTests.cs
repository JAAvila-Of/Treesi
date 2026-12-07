using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Domain;

namespace Treesi.Tests;

[TestFixture]
public sealed class MergeSessionTests
{
    private const string TaxRateBase = "        private readonly decimal _taxRate = 0.21m;\n";
    private const string TaxRateCurrent = "        private readonly decimal _taxRate = 0.19m;\n";
    private const string Discount = "        private readonly decimal _discount = 0.10m;\n";
    private const string ReturnBase = "            return sum * (1 + _taxRate);\n";
    private const string ReturnCurrent = "            return decimal.Round(sum * (1 + _taxRate), 2);\n";
    private const string ReturnIncoming = "            return Math.Round(sum * (1 + _taxRate), 2, MidpointRounding.AwayFromZero);\n";
    private const string DescribeBase = "        public string Describe(int id) => $\"Order {id}\";\n";
    private const string DescribeCurrent = "        public string Describe(int id) => $\"Order #{id:D6} — totals include tax at the regional rate configured for the current billing period and are rounded to two decimals\";\n";
    private const string DescribeIncoming = "        public string Describe(int id) => $\"Order {id} (discount {_discount:P0} applied to every positive line, rounded away from zero to two decimals, see the pricing policy document for the full list of exceptions)\";\n";
    private const string Closing = "    }\n}\n";

    // The playground's Orders.cs merge, region by region, as MergeModelTests reads it from Git: three conflicts and
    // two non-conflict changes (one per side).
    private static readonly MergeModel Orders = new(
    [
        Unchanged("namespace Playground.Orders\n{\n    public sealed class OrderService\n    {\n"),
        new MergeRegion(MergeRegionKind.Conflict, TaxRateBase, TaxRateCurrent, TaxRateBase + Discount),
        Unchanged("\n        public decimal Total(IReadOnlyList<decimal> lines)\n        {\n            var sum = 0m;\n"
            + "            foreach (var line in lines)\n            {\n"),
        new MergeRegion(MergeRegionKind.Current, "                if (line > 0)\n", "                if (line >= 0)\n", "                if (line > 0)\n"),
        Unchanged("                {\n"),
        new MergeRegion(MergeRegionKind.Incoming, "                    sum += line;\n", "                    sum += line;\n",
            "                    sum += line * (1 - _discount);\n"),
        Unchanged("                }\n            }\n"),
        new MergeRegion(MergeRegionKind.Conflict, ReturnBase, ReturnCurrent, ReturnIncoming),
        Unchanged("        }\n\n"),
        new MergeRegion(MergeRegionKind.Conflict, DescribeBase, DescribeCurrent, DescribeIncoming),
        Unchanged(Closing)
    ], MergeSourceMode.Exact);

    private const int TaxRate = 1;
    private const int CurrentChange = 3;
    private const int IncomingChange = 5;
    private const int Return = 7;
    private const int Describe = 9;

    [Test]
    public void StartsFromGitsResult()
    {
        var session = MergeSession.Start(Orders);

        session.Result.Test().Be(Orders.GitResult);
        session.UnresolvedConflicts.Test().Be(3);
        session.ChangeCount.Test().Be(2);
        session.IsComplete.Test().BeFalse();
        Statuses(session).Test().Be("Unchanged,Pending,Unchanged,Applied,Unchanged,Applied,Unchanged,Pending,Unchanged,Pending,Unchanged");
        session.Regions[TaxRate].Text.Test().Be(TaxRateBase);
        session.Regions[TaxRate].Taken.Count.Test().Be(0);
        session.Regions[TaxRate].Discarded.Count.Test().Be(0);
    }

    [Test]
    public void TakingBothSidesKeepsTheOrderTaken()
    {
        var session = MergeSession.Start(Orders).Take(TaxRate, MergeSide.Incoming).Take(TaxRate, MergeSide.Current);

        var region = session.Regions[TaxRate];
        region.Status.Test().Be(MergeRegionStatus.Resolved);
        region.Text.Test().Be(TaxRateBase + Discount + TaxRateCurrent);
        string.Join(",", region.Taken).Test().Be("Incoming,Current");
        session.UnresolvedConflicts.Test().Be(2);
        session.Result.Test().Contain(TaxRateBase + Discount + TaxRateCurrent);
        // Taking a side that is already taken changes nothing.
        session.Take(TaxRate, MergeSide.Current).Regions[TaxRate].Text.Test().Be(region.Text);
    }

    [Test]
    public void DiscardingBothSidesKeepsTheBase()
    {
        var oneSide = MergeSession.Start(Orders).Discard(Return, MergeSide.Current);
        var bothSides = oneSide.Discard(Return, MergeSide.Incoming);

        oneSide.Regions[Return].Status.Test().Be(MergeRegionStatus.Pending);
        oneSide.UnresolvedConflicts.Test().Be(3);
        bothSides.Regions[Return].Status.Test().Be(MergeRegionStatus.Resolved);
        bothSides.Regions[Return].Text.Test().Be(ReturnBase);
        string.Join(",", bothSides.Regions[Return].Discarded).Test().Be("Current,Incoming");
        bothSides.UnresolvedConflicts.Test().Be(2);
        bothSides.Result.Test().Be(Orders.GitResult);
    }

    [Test]
    public void TakingOneSideLeavesTheConflictPendingUntilTheOtherIsDecided()
    {
        var taken = MergeSession.Start(Orders).Take(Return, MergeSide.Current);
        // The result already shows the side taken, but the incoming side has not been decided.
        taken.Regions[Return].Text.Test().Be(ReturnCurrent);
        taken.Regions[Return].Status.Test().Be(MergeRegionStatus.Pending);
        taken.UnresolvedConflicts.Test().Be(3);
        taken.IsComplete.Test().BeFalse();

        var discarded = taken.Discard(Return, MergeSide.Incoming);
        discarded.Regions[Return].Status.Test().Be(MergeRegionStatus.Resolved);
        discarded.Regions[Return].Text.Test().Be(ReturnCurrent);
        string.Join(",", discarded.Regions[Return].Taken).Test().Be("Current");
        string.Join(",", discarded.Regions[Return].Discarded).Test().Be("Incoming");
        discarded.UnresolvedConflicts.Test().Be(2);

        // Discarding first and taking the other side afterwards resolves it the same way.
        var otherOrder = MergeSession.Start(Orders).Discard(Return, MergeSide.Incoming).Take(Return, MergeSide.Current);
        otherOrder.Regions[Return].Status.Test().Be(MergeRegionStatus.Resolved);
        otherOrder.Regions[Return].Text.Test().Be(ReturnCurrent);
    }

    [Test]
    public void DiscardingATakenSideReturnsToPending()
    {
        var taken = MergeSession.Start(Orders).Take(Return, MergeSide.Current);
        var discarded = taken.Discard(Return, MergeSide.Current);
        var switched = discarded.Take(Return, MergeSide.Current);

        taken.Regions[Return].Text.Test().Be(ReturnCurrent);
        discarded.Regions[Return].Status.Test().Be(MergeRegionStatus.Pending);
        discarded.Regions[Return].Text.Test().Be(ReturnBase);
        discarded.Regions[Return].Taken.Count.Test().Be(0);
        string.Join(",", discarded.Regions[Return].Discarded).Test().Be("Current");
        // Taking it back shows it again, but the incoming side is still undecided.
        switched.Regions[Return].Status.Test().Be(MergeRegionStatus.Pending);
        switched.Regions[Return].Discarded.Count.Test().Be(0);
        switched.Regions[Return].Text.Test().Be(ReturnCurrent);
    }

    [Test]
    public void TakingBothSidesWithoutAFinalLineBreakKeepsThemOnSeparateLines()
    {
        var model = new MergeModel([Unchanged("a\r\n"), new MergeRegion(MergeRegionKind.Conflict, "b", "x", "y")], MergeSourceMode.Exact);

        var session = MergeSession.Start(model).Take(1, MergeSide.Current).Take(1, MergeSide.Incoming);

        Visible(session.Result).Test().Be(Visible("a\r\nx\r\ny"));
    }

    [Test]
    public void SidesJoinWithTheRegionsOwnLineBreakFirst()
    {
        var crlfRegion = new MergeModel([Unchanged("a\n"), new MergeRegion(MergeRegionKind.Conflict, "b\r\nc", "x", "y")], MergeSourceMode.Exact);
        var lfFile = new MergeModel([Unchanged("a\n"), new MergeRegion(MergeRegionKind.Conflict, "b", "x", "y")], MergeSourceMode.Exact);
        var noBreaks = new MergeModel([new MergeRegion(MergeRegionKind.Conflict, "b", "x", "y")], MergeSourceMode.Exact);

        Visible(MergeSession.Start(crlfRegion).Take(1, MergeSide.Current).Take(1, MergeSide.Incoming).Result).Test().Be(Visible("a\nx\r\ny"));
        Visible(MergeSession.Start(lfFile).Take(1, MergeSide.Current).Take(1, MergeSide.Incoming).Result).Test().Be(Visible("a\nx\ny"));
        Visible(MergeSession.Start(noBreaks).Take(0, MergeSide.Incoming).Take(0, MergeSide.Current).Result).Test().Be(Visible("y\nx"));
    }

    [Test]
    public void ToggleRevertsAndReappliesAChange()
    {
        var start = MergeSession.Start(Orders);
        var reverted = start.Toggle(CurrentChange);
        var reapplied = reverted.Toggle(CurrentChange);

        reverted.Regions[CurrentChange].Status.Test().Be(MergeRegionStatus.Reverted);
        reverted.Regions[CurrentChange].Text.Test().Be("                if (line > 0)\n");
        reverted.Result.Test().Be(Orders.GitResult.Replace("line >= 0", "line > 0", StringComparison.Ordinal));
        reverted.ChangeCount.Test().Be(2);
        reapplied.Regions[CurrentChange].Status.Test().Be(MergeRegionStatus.Applied);
        reapplied.Result.Test().Be(Orders.GitResult);
        start.Toggle(0).Result.Test().Be(start.Result);
        start.Toggle(TaxRate).Regions[TaxRate].Status.Test().Be(MergeRegionStatus.Pending);
    }

    [Test]
    public void TakeAndDiscardOnlyAffectTheChangesSide()
    {
        var start = MergeSession.Start(Orders);

        var otherSide = start.Discard(CurrentChange, MergeSide.Incoming);
        var discarded = start.Discard(CurrentChange, MergeSide.Current);
        var taken = discarded.Take(CurrentChange, MergeSide.Current);

        otherSide.Regions[CurrentChange].Status.Test().Be(MergeRegionStatus.Applied);
        discarded.Regions[CurrentChange].Status.Test().Be(MergeRegionStatus.Reverted);
        discarded.Take(CurrentChange, MergeSide.Incoming).Regions[CurrentChange].Status.Test().Be(MergeRegionStatus.Reverted);
        taken.Regions[CurrentChange].Status.Test().Be(MergeRegionStatus.Applied);
        taken.Result.Test().Be(Orders.GitResult);
    }

    [Test]
    public void ChangesOnBothSidesRespondToEitherSide()
    {
        var model = new MergeModel([Unchanged("a\n"), new MergeRegion(MergeRegionKind.Both, "b\n", "x\n", "x\n")], MergeSourceMode.Exact);
        var reverted = MergeSession.Start(model).Discard(1, MergeSide.Incoming);

        reverted.Result.Test().Be("a\nb\n");
        reverted.CanReapply(MergeSide.Current).Test().BeTrue();
        reverted.CanReapply(MergeSide.Incoming).Test().BeTrue();
        reverted.Take(1, MergeSide.Current).Result.Test().Be("a\nx\n");
        reverted.Reapply(MergeSide.Incoming).Result.Test().Be("a\nx\n");
    }

    [Test]
    public void ReapplyIsOnlyAvailableAfterARevert()
    {
        var start = MergeSession.Start(Orders);
        var reverted = start.Toggle(CurrentChange).Toggle(IncomingChange);
        var incomingOnly = reverted.Reapply(MergeSide.Incoming);

        start.CanReapply(null).Test().BeFalse();
        start.Toggle(CurrentChange).CanReapply(null).Test().BeTrue();
        start.Toggle(CurrentChange).CanReapply(MergeSide.Incoming).Test().BeFalse();
        incomingOnly.Regions[IncomingChange].Status.Test().Be(MergeRegionStatus.Applied);
        incomingOnly.Regions[CurrentChange].Status.Test().Be(MergeRegionStatus.Reverted);
        incomingOnly.CanReapply(MergeSide.Incoming).Test().BeFalse();
        incomingOnly.CanReapply(MergeSide.Current).Test().BeTrue();
        reverted.Reapply(null).Result.Test().Be(Orders.GitResult);
    }

    [Test]
    public void ResolveSimpleOnlyTouchesSimpleConflicts()
    {
        var start = MergeSession.Start(Orders);
        var resolved = start.ResolveSimple();

        start.SimpleConflictCount.Test().Be(1);
        resolved.UnresolvedConflicts.Test().Be(2);
        resolved.SimpleConflictCount.Test().Be(0);
        resolved.Regions[TaxRate].Status.Test().Be(MergeRegionStatus.AutoResolved);
        resolved.Regions[TaxRate].Text.Test().Be(TaxRateCurrent + Discount);
        resolved.Regions[Return].Status.Test().Be(MergeRegionStatus.Pending);
        resolved.Regions[Describe].Status.Test().Be(MergeRegionStatus.Pending);
        resolved.Toggle(TaxRate).Regions[TaxRate].Status.Test().Be(MergeRegionStatus.Pending);
        resolved.Toggle(TaxRate).Regions[TaxRate].Text.Test().Be(TaxRateBase);
        resolved.Take(TaxRate, MergeSide.Current).Regions[TaxRate].Text.Test().Be(TaxRateCurrent);
    }

    [Test]
    public void ResolveSimpleLeavesDecidedConflictsAlone()
    {
        var decided = MergeSession.Start(Orders).Discard(TaxRate, MergeSide.Incoming);

        var resolved = decided.ResolveSimple();

        decided.Regions[TaxRate].Status.Test().Be(MergeRegionStatus.Pending);
        decided.SimpleConflictCount.Test().Be(0);
        resolved.Regions[TaxRate].Status.Test().Be(MergeRegionStatus.Pending);
        string.Join(",", resolved.Regions[TaxRate].Discarded).Test().Be("Incoming");
        resolved.Regions[TaxRate].Text.Test().Be(TaxRateBase);
        resolved.UnresolvedConflicts.Test().Be(3);
    }

    [Test]
    public void EditAcrossRegionsCollapsesThem()
    {
        var session = MergeSession.Start(Orders).Edit(Return, Describe, "            return 0m;\n");

        session.Regions.Count.Test().Be(9);
        var edited = session.Regions[Return];
        edited.Status.Test().Be(MergeRegionStatus.Edited);
        edited.Region.Kind.Test().Be(MergeRegionKind.Conflict);
        edited.Region.Base.Test().Be(ReturnBase + "        }\n\n" + DescribeBase);
        edited.Text.Test().Be("            return 0m;\n");
        session.UnresolvedConflicts.Test().Be(1);
        session.Result.Test().EndWith("            return 0m;\n" + Closing);

        var plain = MergeSession.Start(Orders).Edit(2, 4, "x\n");
        plain.Regions[2].Region.Kind.Test().Be(MergeRegionKind.Current);
        plain.Regions[2].Status.Test().Be(MergeRegionStatus.Edited);
        plain.ChangeCount.Test().Be(2);
        var unchanged = MergeSession.Start(Orders).Edit(4, 4, "x\n");
        unchanged.Regions[4].Region.Kind.Test().Be(MergeRegionKind.Unchanged);
        unchanged.ChangeCount.Test().Be(2);
        plain.UnresolvedConflicts.Test().Be(3);
        new Action(() => MergeSession.Start(Orders).Edit(4, 3, "")).Test().Throw<ArgumentOutOfRangeException>();
    }

    [Test]
    public void JoiningAChangeToTheTextBeforeItKeepsItAChange()
    {
        // Backspace at the first column of an applied change joins it into the unchanged region above it.
        var start = MergeSession.Start(Orders);
        var joined = start.Regions[2].Text[..^1] + start.Regions[CurrentChange].Text;

        var session = start.Edit(2, CurrentChange, joined);

        session.Regions[2].Region.Kind.Test().Be(MergeRegionKind.Current);
        session.Regions[2].Status.Test().Be(MergeRegionStatus.Edited);
        session.ChangeCount.Test().Be(start.ChangeCount);
        session.UnresolvedConflicts.Test().Be(3);
    }

    [Test]
    public void ConflictsWithoutAKnownBaseAreNeverSimple()
    {
        // A merge-style block has no base section, so a delete/modify conflict reads with an empty base and an empty
        // current side; the word merge would otherwise take the incoming change over the deletion.
        var markers = MergeModelBuilder.FromMarkers("a\n<<<<<<< ours\n=======\nchanged\n>>>>>>> theirs\nc\n");
        var exact = new MergeModel([new MergeRegion(MergeRegionKind.Conflict, "", "", "added\n")], MergeSourceMode.Exact);

        var session = MergeSession.Start(markers);

        markers.Mode.Test().Be(MergeSourceMode.MarkersOnly);
        session.UnresolvedConflicts.Test().Be(1);
        session.SimpleConflictCount.Test().Be(0);
        session.ResolveSimple().Test().BeSameAs(session);
        MergeSession.Start(exact).SimpleConflictCount.Test().Be(1);
    }

    [Test]
    public void RestoreReturnsToStart()
    {
        var start = MergeSession.Start(Orders);
        var changed = start.Take(TaxRate, MergeSide.Current).Toggle(CurrentChange).ResolveSimple().Edit(Return, Describe, "x\n");

        var restored = changed.Restore();

        restored.Result.Test().Be(start.Result);
        Statuses(restored).Test().Be(Statuses(start));
        restored.UnresolvedConflicts.Test().Be(3);
    }

    [Test]
    public void SpansCoverTheResultExactly()
    {
        var session = MergeSession.Start(Orders)
            .Take(TaxRate, MergeSide.Incoming).Take(TaxRate, MergeSide.Current)
            .Toggle(IncomingChange)
            .Edit(Return, Return, "")
            .Edit(Describe, Describe, "        // described elsewhere\n");

        var next = 0;
        for (var index = 0; index < session.Regions.Count; index++)
        {
            var (start, length) = session.Spans[index];
            start.Test().Be(next);
            session.Result.Substring(start, length).Test().Be(session.Regions[index].Text);
            next = start + length;
        }
        session.Spans.Count.Test().Be(session.Regions.Count);
        next.Test().Be(session.Result.Length);
    }

    [Test]
    public void RegionIndexesOutsideTheSessionThrow()
    {
        var session = MergeSession.Start(Orders);

        new Action(() => session.Take(11, MergeSide.Current)).Test().Throw<ArgumentOutOfRangeException>();
        new Action(() => session.Discard(-1, MergeSide.Current)).Test().Throw<ArgumentOutOfRangeException>();
        new Action(() => session.Toggle(11)).Test().Throw<ArgumentOutOfRangeException>();
    }

    // FluentOperations' string `Be` does not tell line-break styles apart, so line breaks are compared spelled out.
    private static string Visible(string text) => text.Replace("\r", "\\r", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal);

    private static string Statuses(MergeSession session) => string.Join(",", session.Regions.Select(region => region.Status));

    private static MergeRegion Unchanged(string text) => new(MergeRegionKind.Unchanged, text, text, text);

    private static MergeModel EmptyConflict(string lineBreak = "\n") => new([
        Unchanged("a" + lineBreak),
        new MergeRegion(MergeRegionKind.Conflict, "", "c" + lineBreak, "i" + lineBreak),
        Unchanged("b" + lineBreak)], MergeSourceMode.Exact);

    [Test]
    public void JoiningLinesAroundAnEmptyPendingConflictKeepsItPending()
    {
        var session = MergeSession.Start(EmptyConflict()).Edit(0, 2, "ab\n");
        Statuses(session).Test().Be("Edited,Pending");
        session.Regions[1].Text.Test().Be("");
        session.UnresolvedConflicts.Test().Be(1);
        string.Equals(session.Result, "ab\n", StringComparison.Ordinal).Test().BeTrue();
    }

    [Test]
    public void TypingIntoAnEmptyConflictStillResolvesIt() =>
        MergeSession.Start(EmptyConflict()).Edit(1, 1, "typed\n").UnresolvedConflicts.Test().Be(0);

    [Test]
    public void TypingIntoAnEmptyConflictThatJoinsTheLineAfterItResolvesIt()
    {
        // A key typed at an empty conflict, with no line break yet, joins the line after it: the edit starts at the conflict.
        var session = MergeSession.Start(EmptyConflict()).Edit(1, 2, "xb\n");
        Statuses(session).Test().Be("Unchanged,Edited");
        session.Regions[1].Region.Kind.Test().Be(MergeRegionKind.Conflict);
        session.UnresolvedConflicts.Test().Be(0);
        string.Equals(session.Result, "a\nxb\n", StringComparison.Ordinal).Test().BeTrue();
    }

    [Test]
    public void DecidedEmptyConflictsStillCollapse()
    {
        var session = MergeSession.Start(EmptyConflict()).Discard(1, MergeSide.Current).Discard(1, MergeSide.Incoming).Edit(0, 2, "ab\n");
        session.Regions.Count.Test().Be(1);
        session.Regions[0].Status.Test().Be(MergeRegionStatus.Edited);
    }

    [TestCase("\n")]
    [TestCase("\r\n")]
    public void TakeAfterAnUnterminatedLineStartsOnItsOwnLine(string lineBreak)
    {
        var session = MergeSession.Start(EmptyConflict(lineBreak)).Edit(0, 2, "ab").Take(1, MergeSide.Current);
        string.Equals(session.Result, "ab" + lineBreak + "c" + lineBreak, StringComparison.Ordinal).Test().BeTrue();
    }

    [Test]
    public void EmptyConflictsAfterAnUnterminatedLineNeverJoinItInAnyOrder()
    {
        // Two empty conflicts after a last line whose break was deleted by hand.
        var model = new MergeModel([
            Unchanged("a\n"),
            new MergeRegion(MergeRegionKind.Conflict, "", "c\n", "i\n"),
            new MergeRegion(MergeRegionKind.Conflict, "", "d\n", "j\n")], MergeSourceMode.Exact);
        var unterminated = MergeSession.Start(model).Edit(0, 0, "a");

        // The second conflict taken first still starts its own line, and keeps it once the first is decided either way.
        var second = unterminated.Take(2, MergeSide.Current);
        Visible(second.Result).Test().Be(Visible("a\nd\n"));
        Visible(second.Discard(1, MergeSide.Current).Discard(1, MergeSide.Incoming).Result).Test().Be(Visible("a\nd\n"));
        Visible(second.Take(1, MergeSide.Current).Result).Test().Be(Visible("a\nc\nd\n"));
        // In the usual order nothing changes.
        Visible(unterminated.Take(1, MergeSide.Current).Take(2, MergeSide.Current).Result).Test().Be(Visible("a\nc\nd\n"));
    }

    [Test]
    public void ARetakenConflictAfterToggleGetsItsLeadingBreak()
    {
        var model = new MergeModel([
            Unchanged("a\n"),
            new MergeRegion(MergeRegionKind.Conflict, "one two\n", "ONE two\n", "one TWO\n")], MergeSourceMode.Exact);
        var resolved = MergeSession.Start(model).ResolveSimple();
        resolved.Regions[1].Status.Test().Be(MergeRegionStatus.AutoResolved);
        var session = resolved.Toggle(1).Edit(0, 0, "a").Take(1, MergeSide.Current);
        Statuses(session).Test().Be("Edited,Pending");
        string.Equals(session.Result, "a\nONE two\n", StringComparison.Ordinal).Test().BeTrue();
    }

    [Test]
    public void ALeadingBreakDoesNotStayWhenThePreviousRegionGainsOne()
    {
        var model = new MergeModel([
            Unchanged("a"),
            new MergeRegion(MergeRegionKind.Conflict, "", "x\n", "i\n")], MergeSourceMode.Exact);
        var taken = MergeSession.Start(model).Take(1, MergeSide.Current);
        string.Equals(taken.Result, "a\nx\n", StringComparison.Ordinal).Test().BeTrue();

        var session = taken.Edit(0, 0, "a\n");
        string.Equals(session.Result, "a\nx\n", StringComparison.Ordinal).Test().BeTrue();
        // Losing the break again brings the leading one back.
        string.Equals(session.Edit(0, 0, "a").Result, "a\nx\n", StringComparison.Ordinal).Test().BeTrue();
    }

    [Test]
    public void AToggledConflictRedecidesTheOneAfterItBecauseItsTextChangedWhatPrecedes()
    {
        var model = new MergeModel([
            Unchanged("a\n"),
            new MergeRegion(MergeRegionKind.Conflict, "", "z\n", "z\n"),
            new MergeRegion(MergeRegionKind.Conflict, "", "x\n", "i\n")], MergeSourceMode.Exact);
        var resolved = MergeSession.Start(model).ResolveSimple();
        resolved.Regions[1].Status.Test().Be(MergeRegionStatus.AutoResolved);
        // The line before the first conflict loses its break, so the word merge starts its own line, and the second
        // conflict is taken after the first one's text.
        var taken = resolved.Edit(0, 0, "a").Take(2, MergeSide.Current);
        string.Equals(taken.Result, "a\nz\nx\n", StringComparison.Ordinal).Test().BeTrue();
        // Back to pending, the first conflict shows its empty base, so the second one must start its own line again.
        var session = taken.Toggle(1);
        Statuses(session).Test().Be("Edited,Pending,Pending");
        string.Equals(session.Result, "a\nx\n", StringComparison.Ordinal).Test().BeTrue();
    }

    private static MergeModel WordMergeable() => new([
        Unchanged("a\n"),
        new MergeRegion(MergeRegionKind.Conflict, "one two\n", "ONE two\n", "one TWO\n")], MergeSourceMode.Exact);

    [Test]
    public void ResolveSimpleStartsAConflictAfterAnOpenLineOnItsOwnLine()
    {
        var session = MergeSession.Start(WordMergeable()).Edit(0, 0, "a").ResolveSimple();

        session.Regions[1].Status.Test().Be(MergeRegionStatus.AutoResolved);
        Visible(session.Result).Test().Be(Visible("a\nONE TWO\n"));
        session.Regions[1].Lead.Test().Be(1);
    }

    [Test]
    public void ToggleBackToPendingAfterAnOpenLineKeepsItsOwnLine()
    {
        var session = MergeSession.Start(WordMergeable()).ResolveSimple().Edit(0, 0, "a").Toggle(1);

        Visible(session.Result).Test().Be(Visible("a\none two\n"));
        session.Regions[1].Status.Test().Be(MergeRegionStatus.Pending);
        session.Regions[1].Lead.Test().Be(1);
    }

    [Test]
    public void AnUndecidedConflictAfterAnOpenLineStartsItsOwnLine()
    {
        var model = new MergeModel([
            Unchanged("first\n"),
            new MergeRegion(MergeRegionKind.Conflict, "", "c\n", "i\n"),
            new MergeRegion(MergeRegionKind.Conflict, "old\n", "mine\n", "theirs\n"),
            Unchanged("end\n")], MergeSourceMode.Exact);

        // A key typed into the empty conflict leaves its line open; the next conflict moves to its own line, undecided.
        var session = MergeSession.Start(model).Edit(1, 1, "c");

        Visible(session.Result).Test().Be(Visible("first\nc\nold\nend\n"));
        Statuses(session).Test().Be("Unchanged,Edited,Pending,Unchanged");
        session.Regions[2].Taken.Count.Test().Be(0);
        session.Regions[2].Discarded.Count.Test().Be(0);
        session.UnresolvedConflicts.Test().Be(1);
    }

    [Test]
    public void LineSpansGiveTheAddedBreakToTheLineItEnds()
    {
        var model = new MergeModel([
            Unchanged("a"),
            new MergeRegion(MergeRegionKind.Conflict, "", "x\n", "i\n")], MergeSourceMode.Exact);

        var session = MergeSession.Start(model).Take(1, MergeSide.Current);

        string.Join(",", session.LineSpans).Test().Be("(0, 2),(2, 2)");
        session.Spans[1].ToString().Test().Be("(1, 3)");

        // Empty regions between the open line and the conflict that ends it sit after the break, at a line start.
        var between = new MergeModel([
            Unchanged("a\n"),
            new MergeRegion(MergeRegionKind.Conflict, "", "c\n", "i\n"),
            new MergeRegion(MergeRegionKind.Conflict, "", "d\n", "j\n")], MergeSourceMode.Exact);
        var taken = MergeSession.Start(between).Edit(0, 0, "a").Take(2, MergeSide.Current);
        string.Join(",", taken.Spans).Test().Be("(0, 1),(1, 0),(1, 3)");
        string.Join(",", taken.LineSpans).Test().Be("(0, 2),(2, 0),(2, 2)");
        // Without an added break the line spans are the spans.
        string.Join(",", MergeSession.Start(between).LineSpans).Test().Be(string.Join(",", MergeSession.Start(between).Spans));
    }

    // A line, an added line from the current side, then a conflict: whether the change is applied decides whether the
    // line before the conflict is open.
    private static MergeModel ChangeBeforeConflict(string conflictBase) => new([
        Unchanged("a\n"),
        new MergeRegion(MergeRegionKind.Current, "", "z\n", ""),
        new MergeRegion(MergeRegionKind.Conflict, conflictBase, "x\n", "y\n")], MergeSourceMode.Exact);

    [Test]
    public void ReapplyingAChangeBeforeATakenConflictDropsTheBreakItNoLongerNeeds()
    {
        // With the change reverted and the line before it open, the taken conflict starts its own line.
        var taken = MergeSession.Start(ChangeBeforeConflict("")).Toggle(1).Edit(0, 0, "a").Take(2, MergeSide.Current);
        Visible(taken.Result).Test().Be(Visible("a\nx\n"));
        taken.Regions[2].Lead.Test().Be(1);

        // The change ends that line again, so the break goes rather than leaving a blank line.
        var reapplied = taken.Reapply(null);
        Visible(reapplied.Result).Test().Be(Visible("az\nx\n"));
        reapplied.Regions[2].Lead.Test().Be(0);
    }

    [Test]
    public void TogglingAChangeBackOnBeforeATakenConflictDropsTheBreakItNoLongerNeeds()
    {
        var taken = MergeSession.Start(ChangeBeforeConflict("")).Toggle(1).Edit(0, 0, "a").Take(2, MergeSide.Current);

        // The change ends the open line again, so the taken conflict's break goes rather than leaving a blank line.
        var applied = taken.Toggle(1);
        Visible(applied.Result).Test().Be(Visible("az\nx\n"));
        applied.Regions[2].Lead.Test().Be(0);
    }

    [Test]
    public void TogglingAChangeOffAfterAnOpenLineKeepsTheConflictAfterItOnItsOwnLine()
    {
        // Reverting the change leaves the line before the undecided conflict open, so the conflict starts its own line.
        var reverted = MergeSession.Start(ChangeBeforeConflict("old\n")).Edit(0, 0, "a").Toggle(1);
        Visible(reverted.Result).Test().Be(Visible("a\nold\n"));
        reverted.Regions[2].Status.Test().Be(MergeRegionStatus.Pending);
        reverted.Regions[2].Lead.Test().Be(1);
    }

    // A line, a conflict without rows, a conflict with a line, then a last line.
    private static MergeModel EmptyConflictBeforeAnother() => new([
        Unchanged("first\n"),
        new MergeRegion(MergeRegionKind.Conflict, "", "c\n", "i\n"),
        new MergeRegion(MergeRegionKind.Conflict, "old\n", "mine\n", "theirs\n"),
        Unchanged("end\n")], MergeSourceMode.Exact);

    // A line without a break, a conflict with its current side taken (so it leads with a break), then a last line.
    private static MergeSession TakenAfterAnOpenLine(string tail = "")
    {
        MergeRegion[] regions = tail.Length == 0
            ? [Unchanged("a"), new MergeRegion(MergeRegionKind.Conflict, "", "x\n", "i\n")]
            : [Unchanged("a"), new MergeRegion(MergeRegionKind.Conflict, "", "x\n", "i\n"), Unchanged(tail)];
        return MergeSession.Start(new MergeModel(regions, MergeSourceMode.Exact)).Take(1, MergeSide.Current);
    }

    private static bool LinesStartLines(MergeSession session) =>
        session.LineSpans.All(span => span.Start == 0 || session.Result[span.Start - 1] == '\n');

    [Test]
    public void TypingIntoAnEmptyConflictKeepsTheNextPendingConflict()
    {
        var start = MergeSession.Start(EmptyConflictBeforeAnother());

        var typed = start.Type([new(6, 0, "c")]);

        Visible(typed.Session.Result).Test().Be(Visible("first\nc\nold\nend\n"));
        Statuses(typed.Session).Test().Be("Unchanged,Edited,Pending,Unchanged");
        typed.Session.UnresolvedConflicts.Test().Be(1);
        typed.Session.Regions[2].Lead.Test().Be(1);
        typed.Session.Regions[2].Taken.Count.Test().Be(0);
        typed.Region.Test().Be(1);
        // Nothing to map changes nothing.
        start.Type([]).Session.Test().BeSameAs(start);
        start.Type([]).Region.Test().Be(-1);
    }

    [Test]
    public void TypingIntoAnEmptyConflictAfterAnOpenLineTypesAfterTheAddedBreak()
    {
        var model = new MergeModel([
            Unchanged("a\n"),
            new MergeRegion(MergeRegionKind.Conflict, "", "c\n", "i\n"),
            new MergeRegion(MergeRegionKind.Conflict, "old\n", "mine\n", "theirs\n")], MergeSourceMode.Exact);
        // "a\nold\n": the break after "a" is the one the session added before the pending conflict.
        var open = MergeSession.Start(model).Edit(0, 0, "a");

        var typed = open.Type([new(2, 0, "c")]);

        Visible(typed.Session.Result).Test().Be(Visible("a\nc\nold\n"));
        Statuses(typed.Session).Test().Be("Edited,Edited,Pending");
        typed.Session.Regions[1].Lead.Test().Be(1);
        typed.Session.Regions[2].Lead.Test().Be(1);
        LinesStartLines(typed.Session).Test().BeTrue();
        typed.Region.Test().Be(1);
    }

    [Test]
    public void TheNextKeyMovesTheAddedBreakIntoTheTypedLine()
    {
        var once = MergeSession.Start(EmptyConflictBeforeAnother()).Type([new(6, 0, "c")]).Session;

        var typed = once.Type([new(7, 0, "h")]);

        Visible(typed.Session.Result).Test().Be(Visible("first\nch\nold\nend\n"));
        Statuses(typed.Session).Test().Be("Unchanged,Edited,Pending,Unchanged");
        typed.Session.Regions[2].Lead.Test().Be(0);
        Visible(typed.Session.Regions[2].Text).Test().Be(Visible("old\n"));
        LinesStartLines(typed.Session).Test().BeTrue();
        typed.Region.Test().Be(1);
    }

    [Test]
    public void RemovingTheBreakBeforeAPendingConflictJoinsIt()
    {
        var model = new MergeModel([
            Unchanged("two\n"),
            new MergeRegion(MergeRegionKind.Conflict, "base\n", "current\n", "incoming\n"),
            Unchanged("end\n")], MergeSourceMode.Exact);

        // Regions are whole lines, so the line that loses its break takes the conflict's line with it.
        var typed = MergeSession.Start(model).Type([new(3, 1, "")]);

        Visible(typed.Session.Result).Test().Be(Visible("twobase\nend\n"));
        typed.Session.Regions.Count.Test().Be(2);
        typed.Session.Regions[0].Status.Test().Be(MergeRegionStatus.Edited);
        typed.Session.UnresolvedConflicts.Test().Be(0);
    }

    [Test]
    public void SeveralChangesMapAgainstTheSessionTheyStartedFrom()
    {
        // "a\nx\ntail\n": a key at the end of the open line and one at the start of the last line leave the conflict alone.
        var taken = TakenAfterAnOpenLine("tail\n");
        var around = taken.Type([new(1, 0, "Z"), new(4, 0, "T")]);
        Visible(around.Session.Result).Test().Be(Visible("aZ\nx\nTtail\n"));
        Statuses(around.Session).Test().Be("Edited,Pending,Edited");
        Visible(around.Session.Regions[1].Text).Test().Be(Visible("x\n"));
        around.Region.Test().Be(2);

        // "first\nc\nold\nend\n": the next key in the conflict typed into and a key in the last line, in one operation.
        var once = MergeSession.Start(EmptyConflictBeforeAnother()).Type([new(6, 0, "c")]).Session;
        var both = once.Type([new(7, 0, "h"), new(13, 0, "X")]);
        Visible(both.Session.Result).Test().Be(Visible("first\nch\nold\neXnd\n"));
        Statuses(both.Session).Test().Be("Unchanged,Edited,Pending,Edited");
        both.Session.Regions[2].Taken.Count.Test().Be(0);
        both.Session.UnresolvedConflicts.Test().Be(1);
        both.Region.Test().Be(3);
    }

    [Test]
    public void DeletingTheLineBeforeAPendingConflictLeavesItPending()
    {
        var model = new MergeModel([
            Unchanged("a\n"),
            Unchanged("b\n"),
            new MergeRegion(MergeRegionKind.Conflict, "old\n", "mine\n", "theirs\n")], MergeSourceMode.Exact);

        // The edit is left without text, so no line is open and the conflict after it is not taken in.
        var typed = MergeSession.Start(model).Type([new(2, 2, "")]);

        Visible(typed.Session.Result).Test().Be(Visible("a\nold\n"));
        Statuses(typed.Session).Test().Be("Unchanged,Edited,Pending");
        typed.Session.Regions[1].Text.Test().Be("");
        typed.Session.UnresolvedConflicts.Test().Be(1);
    }

    [Test]
    public void TypingIntoAnEmptyConflictAfterAnOpenCrLfLineTypesAfterTheWholeBreak()
    {
        var model = new MergeModel([
            Unchanged("a\r\n"),
            new MergeRegion(MergeRegionKind.Conflict, "", "c\r\n", "i\r\n"),
            new MergeRegion(MergeRegionKind.Conflict, "old\r\n", "mine\r\n", "theirs\r\n")], MergeSourceMode.Exact);
        // "a\r\nold\r\n": the CR LF after "a" is the break the session added before the pending conflict.
        var open = MergeSession.Start(model).Edit(0, 0, "a");
        open.Regions[2].Lead.Test().Be(2);

        var typed = open.Type([new(3, 0, "c")]);

        Visible(typed.Session.Result).Test().Be(Visible("a\r\nc\r\nold\r\n"));
        Statuses(typed.Session).Test().Be("Edited,Edited,Pending");
        Visible(typed.Session.Regions[1].Text).Test().Be(Visible("\r\nc"));
        typed.Session.Regions[1].Lead.Test().Be(2);
        typed.Session.Regions[2].Lead.Test().Be(2);
        LinesStartLines(typed.Session).Test().BeTrue();
    }

    [Test]
    public void TheNextKeyMovesAWholeCrLfBreakIntoTheTypedLine()
    {
        var model = new MergeModel([
            Unchanged("first\r\n"),
            new MergeRegion(MergeRegionKind.Conflict, "", "c\r\n", "i\r\n"),
            new MergeRegion(MergeRegionKind.Conflict, "old\r\n", "mine\r\n", "theirs\r\n"),
            Unchanged("end\r\n")], MergeSourceMode.Exact);
        var once = MergeSession.Start(model).Type([new(7, 0, "c")]).Session;
        Visible(once.Result).Test().Be(Visible("first\r\nc\r\nold\r\nend\r\n"));
        once.Regions[2].Lead.Test().Be(2);

        var typed = once.Type([new(8, 0, "h")]);

        Visible(typed.Session.Result).Test().Be(Visible("first\r\nch\r\nold\r\nend\r\n"));
        Statuses(typed.Session).Test().Be("Unchanged,Edited,Pending,Unchanged");
        Visible(typed.Session.Regions[1].Text).Test().Be(Visible("ch\r\n"));
        Visible(typed.Session.Regions[2].Text).Test().Be(Visible("old\r\n"));
        typed.Session.Regions[2].Lead.Test().Be(0);
        LinesStartLines(typed.Session).Test().BeTrue();
    }

    [Test]
    public void IndentingLinesAroundAnEmptyConflictLeavesItPending()
    {
        // Tab over both lines inserts at both line starts, one of them the empty conflict's place.
        var typed = MergeSession.Start(EmptyConflict()).Type([new(0, 0, "  "), new(2, 0, "  ")]);

        Visible(typed.Session.Result).Test().Be(Visible("  a\n  b\n"));
        Statuses(typed.Session).Test().Be("Edited,Pending,Edited");
        typed.Session.Regions[1].Text.Test().Be("");
        typed.Session.UnresolvedConflicts.Test().Be(1);
    }

    [Test]
    public void TypedTextBelongsToTheLineItIsTypedOn()
    {
        // "a\n", a change that removed a line, "bb\n", then "c" without a break.
        var start = MergeSession.Start(new MergeModel([
            Unchanged("a\n"),
            new MergeRegion(MergeRegionKind.Current, "gone\n", "", "gone\n"),
            Unchanged("bb\n"),
            Unchanged("c")], MergeSourceMode.Exact));
        start.Spans.Test().BeSequenceEqualTo([(0, 2), (2, 0), (2, 3), (5, 1)]);

        start.Type([new(0, 0, "Z")]).Region.Test().Be(0);
        // Text typed at the start of a line belongs to that line, not to an empty region before it.
        var lineStart = start.Type([new(2, 0, "Z")]);
        lineStart.Region.Test().Be(2);
        Visible(lineStart.Session.Regions[2].Text).Test().Be(Visible("Zbb\n"));
        lineStart.Session.Regions[1].Status.Test().Be(MergeRegionStatus.Applied);
        // A change across regions edits all of them, and one at the very end belongs to the last region with text.
        Statuses(start.Type([new(1, 2, "")]).Session).Test().Be("Edited,Unchanged");
        Statuses(start.Type([new(4, 2, "")]).Session).Test().Be("Unchanged,Applied,Edited");
        var end = start.Type([new(6, 0, "Z")]);
        end.Region.Test().Be(3);
        Visible(end.Session.Result).Test().Be(Visible("a\nbb\ncZ"));

        // An insertion alone at the place of a conflict without rows types into it; a removal there belongs to the line.
        var empty = MergeSession.Start(new MergeModel([
            Unchanged("a\n"),
            new MergeRegion(MergeRegionKind.Conflict, "", "c\n", "i\n"),
            Unchanged("bb\n")], MergeSourceMode.Exact));
        Statuses(empty.Type([new(2, 0, "Z\n")]).Session).Test().Be("Unchanged,Edited,Unchanged");
        empty.Type([new(2, 0, "Z\n")]).Region.Test().Be(1);
        Statuses(empty.Type([new(2, 1, "")]).Session).Test().Be("Unchanged,Pending,Edited");
        // At the very end, the same: alone it types into the conflict, among other changes it belongs to the last line.
        var trailing = MergeSession.Start(new MergeModel([
            Unchanged("a\n"),
            new MergeRegion(MergeRegionKind.Conflict, "", "c\n", "i\n")], MergeSourceMode.Exact));
        trailing.Type([new(2, 0, "Z\n")]).Region.Test().Be(1);
        var among = trailing.Type([new(0, 0, "Y"), new(2, 0, "Z")]);
        among.Region.Test().Be(0);
        Statuses(among.Session).Test().Be("Edited,Pending");
        Visible(among.Session.Result).Test().Be(Visible("Ya\nZ"));
    }

    [Test]
    public void EditingInsideAConflictAfterAnOpenLineLeavesTheLineAlone()
    {
        var typed = TakenAfterAnOpenLine().Type([new(3, 0, "y")]);

        Visible(typed.Session.Result).Test().Be(Visible("a\nxy\n"));
        typed.Session.Regions[0].Status.Test().Be(MergeRegionStatus.Unchanged);
        typed.Session.Regions[1].Status.Test().Be(MergeRegionStatus.Edited);
        typed.Session.Regions[1].Lead.Test().Be(1);
        typed.Region.Test().Be(1);
    }

    // A line, a conflict without rows, a conflict with a line, then a last line; the line typed into the conflict
    // without rows ends with the break the session added before the next conflict.
    private static MergeSession TypedBefore(MergeRegion next, string lineBreak, MergeRegion? last = null, Func<MergeSession, MergeSession>? before = null)
    {
        var model = new MergeModel([
            Unchanged("first" + lineBreak),
            new MergeRegion(MergeRegionKind.Conflict, "", "c" + lineBreak, "i" + lineBreak),
            next,
            last ?? Unchanged("end" + lineBreak)], MergeSourceMode.Exact);
        var start = (before ?? (session => session))(MergeSession.Start(model));
        var typed = start.Type([new(("first" + lineBreak).Length, 0, "c")]).Session;
        string.Equals(typed.Result, "first" + lineBreak + "c" + lineBreak + typed.Regions[2].Text[lineBreak.Length..] + typed.Regions[3].Text, StringComparison.Ordinal).Test().BeTrue();
        typed.Regions[2].Lead.Test().Be(lineBreak.Length);
        return typed;
    }

    [TestCase("\n")]
    [TestCase("\r\n")]
    public void TakingAnEmptySideOfTheConflictAfterATypedLineKeepsThatLineWhole(string lineBreak)
    {
        // The incoming side deleted the conflict's line.
        var typed = TypedBefore(new MergeRegion(MergeRegionKind.Conflict, "old" + lineBreak, "mine" + lineBreak, ""), lineBreak);

        var taken = typed.Take(2, MergeSide.Incoming);

        string.Equals(taken.Result, "first" + lineBreak + "c" + lineBreak + "end" + lineBreak, StringComparison.Ordinal).Test().BeTrue();
        Statuses(taken).Test().Be("Unchanged,Edited,Pending,Unchanged");
        LinesStartLines(taken).Test().BeTrue();
        // The conflict gets text again: it leads with the break again, and the line after it drops it.
        var retaken = taken.Take(2, MergeSide.Current);
        string.Equals(retaken.Result, "first" + lineBreak + "c" + lineBreak + "mine" + lineBreak + "end" + lineBreak, StringComparison.Ordinal).Test().BeTrue();
        retaken.Regions[2].Lead.Test().Be(lineBreak.Length);
        retaken.Regions[3].Lead.Test().Be(0);
        LinesStartLines(retaken).Test().BeTrue();
    }

    [TestCase("\n")]
    [TestCase("\r\n")]
    public void DiscardingTheOnlySideTakenOfTheConflictAfterATypedLineKeepsThatLineWhole(string lineBreak)
    {
        // Both sides added a line, so the base is empty: the current side is taken before typing.
        var typed = TypedBefore(new MergeRegion(MergeRegionKind.Conflict, "", "mine" + lineBreak, "theirs" + lineBreak), lineBreak,
            before: session => session.Take(2, MergeSide.Current));

        var discarded = typed.Discard(2, MergeSide.Current);

        string.Equals(discarded.Result, "first" + lineBreak + "c" + lineBreak + "end" + lineBreak, StringComparison.Ordinal).Test().BeTrue();
        Statuses(discarded).Test().Be("Unchanged,Edited,Pending,Unchanged");
        LinesStartLines(discarded).Test().BeTrue();
    }

    [TestCase("\n")]
    [TestCase("\r\n")]
    public void TogglingTheConflictAfterATypedLineBackToAnEmptyBaseKeepsThatLineWhole(string lineBreak)
    {
        // Only the incoming side added a line, so the word merge resolves the conflict.
        var typed = TypedBefore(new MergeRegion(MergeRegionKind.Conflict, "", "", "theirs" + lineBreak), lineBreak,
            before: session => session.ResolveSimple());
        typed.Regions[2].Status.Test().Be(MergeRegionStatus.AutoResolved);

        var toggled = typed.Toggle(2);

        string.Equals(toggled.Result, "first" + lineBreak + "c" + lineBreak + "end" + lineBreak, StringComparison.Ordinal).Test().BeTrue();
        Statuses(toggled).Test().Be("Unchanged,Edited,Pending,Unchanged");
        LinesStartLines(toggled).Test().BeTrue();
    }

    [TestCase("\n")]
    [TestCase("\r\n")]
    public void TheBreakEndingATypedLineStaysWhenTheChangeHoldingItIsToggled(string lineBreak)
    {
        var typed = TypedBefore(new MergeRegion(MergeRegionKind.Conflict, "old" + lineBreak, "mine" + lineBreak, ""), lineBreak,
            new MergeRegion(MergeRegionKind.Current, "end" + lineBreak, "END" + lineBreak, "end" + lineBreak));
        var taken = typed.Take(2, MergeSide.Incoming);

        var reverted = taken.Toggle(3);

        string.Equals(reverted.Result, "first" + lineBreak + "c" + lineBreak + "end" + lineBreak, StringComparison.Ordinal).Test().BeTrue();
        reverted.Regions[3].Status.Test().Be(MergeRegionStatus.Reverted);
        LinesStartLines(reverted).Test().BeTrue();
        var reapplied = reverted.Reapply(MergeSide.Current);
        string.Equals(reapplied.Result, "first" + lineBreak + "c" + lineBreak + "END" + lineBreak, StringComparison.Ordinal).Test().BeTrue();
        LinesStartLines(reapplied).Test().BeTrue();
    }
}
