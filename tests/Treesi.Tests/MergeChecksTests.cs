using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Domain;

namespace Treesi.Tests;

[TestFixture]
public sealed class MergeChecksTests
{
    // The playground's Orders.cs: the incoming side introduces _discount in the tax-rate conflict (its declaration), in
    // the change to the loop and in the Describe conflict.
    private static readonly MergeModel Orders = new(
    [
        Unchanged("namespace Playground.Orders\n{\n    public sealed class OrderService\n    {\n"),
        new MergeRegion(MergeRegionKind.Conflict, "        private readonly decimal _taxRate = 0.21m;\n", "        private readonly decimal _taxRate = 0.19m;\n",
            "        private readonly decimal _taxRate = 0.21m;\n        private readonly decimal _discount = 0.10m;\n"),
        Unchanged("\n        public decimal Total(IReadOnlyList<decimal> lines)\n        {\n            var sum = 0m;\n            foreach (var line in lines)\n            {\n"),
        new MergeRegion(MergeRegionKind.Incoming, "                sum += line;\n", "                sum += line;\n", "                sum += line * (1 - _discount);\n"),
        Unchanged("            }\n            return sum;\n        }\n\n"),
        new MergeRegion(MergeRegionKind.Conflict, "        public string Describe(int id) => $\"Order {id}\";\n",
            "        public string Describe(int id) => $\"Order #{id:D6}\";\n", "        public string Describe(int id) => $\"Order {id} ({_discount:P0} off)\";\n"),
        Unchanged("    }\n}\n")
    ], MergeSourceMode.Exact);

    private const int TaxRate = 1;
    private const int Loop = 3;
    private const int Describe = 5;

    [Test]
    public void UndecidedConflictsDoNotWarnYet()
    {
        // The loop already uses _discount, but the conflicts that declare it are still to be decided.
        MergeChecks.Check(MergeSession.Start(Orders), "src/Orders.cs").Test().BeEmpty();
    }

    [Test]
    public void KeepingAUseWithoutItsDeclarationWarnsOnTheUse()
    {
        var session = MergeSession.Start(Orders)
            .Take(TaxRate, MergeSide.Current).Discard(TaxRate, MergeSide.Incoming)
            .Take(Describe, MergeSide.Current).Discard(Describe, MergeSide.Incoming);
        var warning = MergeChecks.Check(session, "src/Orders.cs").Single();
        warning.Kind.Test().Be(MergeWarningKind.MissingCounterpart);
        warning.Region.Test().Be(Loop);
        warning.Names.Test().BeSequenceEqualTo(["_discount"]);
        warning.Side.Test().Be(MergeSide.Incoming);
        warning.RelatedRegion.Test().Be(TaxRate);
    }

    [Test]
    public void KeepingTheDeclarationWithoutItsUseWarnsOnTheDeclaration()
    {
        var session = MergeSession.Start(Orders)
            .Take(TaxRate, MergeSide.Incoming).Discard(TaxRate, MergeSide.Current)
            .Discard(Loop, MergeSide.Incoming);
        session.Regions[Loop].Status.Test().Be(MergeRegionStatus.Reverted);
        var warning = MergeChecks.Check(session, "src/Orders.cs").Single();
        warning.Region.Test().Be(TaxRate);
        warning.RelatedRegion.Test().Be(Loop);
    }

    [Test]
    public void TakingEverythingFromOneSideHasNoWarnings()
    {
        var session = MergeSession.Start(Orders)
            .Take(TaxRate, MergeSide.Incoming).Discard(TaxRate, MergeSide.Current)
            .Take(Describe, MergeSide.Incoming).Discard(Describe, MergeSide.Current);
        MergeChecks.Check(session, "src/Orders.cs").Test().BeEmpty();
    }

    [Test]
    public void ANameTheBaseOnlyMentionsInACommentIsStillNew()
    {
        // The playground's S20: a comment above the conflict already names the field incoming goes on to declare.
        var model = new MergeModel(
        [
            Unchanged("class Engine\n{\n    // Incoming declares _surcharge here and uses it below.\n"),
            new MergeRegion(MergeRegionKind.Conflict, "    const decimal Handling = 2.50m;\n", "    const decimal Handling = 3.00m;\n",
                "    const decimal Handling = 2.50m;\n    readonly decimal _surcharge = 0.05m;\n"),
            Unchanged("    /* _surcharge */\n"),
            new MergeRegion(MergeRegionKind.Incoming, "    decimal With(decimal total) => total + Handling;\n", "    decimal With(decimal total) => total + Handling;\n",
                "    decimal With(decimal total) => total * (1 + _surcharge) + Handling;\n"),
            Unchanged("}\n")
        ], MergeSourceMode.Exact);
        var session = MergeSession.Start(model).Take(1, MergeSide.Current).Discard(1, MergeSide.Incoming);
        var warning = MergeChecks.Check(session, "src/Billing/Engine.cs").Single();
        warning.Region.Test().Be(3);
        warning.Names.Test().BeSequenceEqualTo(["_surcharge"]);
        warning.RelatedRegion.Test().Be(1);
    }

    [Test]
    public void ANameABlockOnlyMentionsInACommentIsNotAUse()
    {
        var model = new MergeModel(
        [
            new MergeRegion(MergeRegionKind.Conflict, "    int a;\n", "    int b;\n", "    int a;\n    int _limit;\n"),
            Unchanged("\n"),
            new MergeRegion(MergeRegionKind.Incoming, "    // Base.\n", "    // Base.\n", "    // Bounded by _limit.\n")
        ], MergeSourceMode.Exact);
        var session = MergeSession.Start(model).Take(0, MergeSide.Current).Discard(0, MergeSide.Incoming);
        MergeChecks.Check(session, "Limits.cs").Test().BeEmpty();
    }

    [Test]
    public void DependenciesAreOnlyCheckedInCode()
    {
        var session = MergeSession.Start(Orders)
            .Take(TaxRate, MergeSide.Current).Discard(TaxRate, MergeSide.Incoming)
            .Take(Describe, MergeSide.Current).Discard(Describe, MergeSide.Incoming);
        // The same text as prose: a new word in two paragraphs is not a declaration and its use.
        MergeChecks.Check(session, "docs/Orders.md").Test().BeEmpty();
    }

    [Test]
    public void AnUnbalancedResultIsFlaggedWhereItsBracketsDoNotMatch()
    {
        var model = new MergeModel(
        [
            Unchanged("void Run()\n{\n"),
            new MergeRegion(MergeRegionKind.Conflict, "    Work();\n", "    if (ready) { Work(); }\n", "    Work(\"{\"); // {\n"),
            Unchanged("}\n")
        ], MergeSourceMode.Exact);
        var start = MergeSession.Start(model);
        // Strings and comments do not count: every version balances its brackets.
        MergeChecks.Check(start.Take(1, MergeSide.Incoming).Discard(1, MergeSide.Current), "Run.cs").Test().BeEmpty();
        var edited = start.Edit(1, 1, "    if (ready) {\n    Work();\n");
        var warning = MergeChecks.Check(edited, "Run.cs").Single();
        warning.Kind.Test().Be(MergeWarningKind.UnbalancedBrackets);
        warning.Region.Test().Be(1);
        warning.Names.Test().BeSequenceEqualTo(["{", "}"]);
        warning.Count.Test().Be(1);
    }

    [Test]
    public void AFileAlreadyUnbalancedInItsVersionsIsNotFlagged()
    {
        var model = new MergeModel(
        [
            Unchanged("{\n"),
            new MergeRegion(MergeRegionKind.Conflict, "a\n", "b\n", "c\n")
        ], MergeSourceMode.Exact);
        MergeChecks.Check(MergeSession.Start(model).Edit(1, 1, "{ b\n"), "Broken.cs")
            .Where(warning => warning.Kind == MergeWarningKind.UnbalancedBrackets).Test().BeEmpty();
    }

    [Test]
    public void InvalidJsonIsFlaggedOnTheRegionWithTheError()
    {
        var model = new MergeModel(
        [
            Unchanged("{\n  \"service\": {\n"),
            new MergeRegion(MergeRegionKind.Conflict, "    \"retries\": 3\n", "    \"retries\": 4\n", "    \"retries\": 5\n"),
            Unchanged("  }\n}\n")
        ], MergeSourceMode.Exact);
        var start = MergeSession.Start(model);
        MergeChecks.Check(start.Take(1, MergeSide.Current).Discard(1, MergeSide.Incoming), "config/settings.json").Test().BeEmpty();
        // Both values one after the other leave a missing comma.
        var both = start.Take(1, MergeSide.Current).Take(1, MergeSide.Incoming);
        var warning = MergeChecks.Check(both, "config/settings.json").Single(warning => warning.Kind == MergeWarningKind.InvalidStructure);
        warning.Region.Test().Be(1);
        warning.Names[0].Test().Be("JSON");
    }

    [Test]
    public void JsonWithAByteOrderMarkIsStillChecked()
    {
        var model = new MergeModel(
        [
            Unchanged("﻿{\n  \"service\": {\n"),
            new MergeRegion(MergeRegionKind.Conflict, "    \"retries\": 3\n", "    \"retries\": 4\n", "    \"retries\": 5\n"),
            Unchanged("  }\n}\n")
        ], MergeSourceMode.Exact);
        var both = MergeSession.Start(model).Take(1, MergeSide.Current).Take(1, MergeSide.Incoming);
        MergeChecks.Check(both, "appsettings.json").Any(warning => warning.Kind == MergeWarningKind.InvalidStructure).Test().BeTrue();
    }

    [Test]
    public void InvalidXmlIsFlaggedWithoutReadingADocumentType()
    {
        var model = new MergeModel(
        [
            Unchanged("<Project>\n  <PropertyGroup>\n"),
            new MergeRegion(MergeRegionKind.Conflict, "    <Version>1</Version>\n", "    <Version>2</Version>\n", "    <Version>3</Version>\n"),
            Unchanged("  </PropertyGroup>\n</Project>\n")
        ], MergeSourceMode.Exact);
        var edited = MergeSession.Start(model).Edit(1, 1, "    <Version>2\n");
        var warning = MergeChecks.Check(edited, "App.csproj").Single(warning => warning.Kind == MergeWarningKind.InvalidStructure);
        warning.Names[0].Test().Be("XML");
        // A document type is refused rather than processed, so a result that gains one is reported, never expanded.
        var withDocumentType = MergeSession.Start(model).Edit(0, 0, "<!DOCTYPE x [<!ENTITY e \"boom\">]>\n<Project>\n  <PropertyGroup>\n");
        MergeChecks.Check(withDocumentType, "App.csproj").Any(warning => warning.Kind == MergeWarningKind.InvalidStructure).Test().BeTrue();
    }

    [Test]
    public void TakingBothSidesFlagsTheLinesTheyShare()
    {
        var model = new MergeModel(
        [
            new MergeRegion(MergeRegionKind.Conflict, "using System;\n", "using System;\nusing System.Linq;\n", "using System;\nusing System.Text;\n"),
            Unchanged("\nclass A { }\n")
        ], MergeSourceMode.Exact);
        var both = MergeSession.Start(model).Take(0, MergeSide.Current).Take(0, MergeSide.Incoming);
        var warning = MergeChecks.Check(both, "A.cs").Single(warning => warning.Kind == MergeWarningKind.DuplicateLines);
        warning.Names.Test().BeSequenceEqualTo(["using System;"]);
        MergeChecks.Check(MergeSession.Start(model).Take(0, MergeSide.Current).Discard(0, MergeSide.Incoming), "A.cs").Test().BeEmpty();
    }

    [Test]
    public void TakingBothAddedMethodsDoesNotFlagTheirCommonLines()
    {
        // Each side added a test at the same place; both carry an attribute and a return line, which is how code looks.
        var model = new MergeModel(
        [
            Unchanged("class Tests\n{\n"),
            new MergeRegion(MergeRegionKind.Conflict, "",
                "    [Test]\n    public bool First()\n    {\n        return true;\n    }\n",
                "    [Test]\n    public bool Second()\n    {\n        return true;\n    }\n"),
            Unchanged("}\n")
        ], MergeSourceMode.Exact);
        var both = MergeSession.Start(model).Take(1, MergeSide.Current).Take(1, MergeSide.Incoming);
        MergeChecks.Check(both, "Tests.cs").Test().BeEmpty();
    }

    [Test]
    public void AMarkerLeftByHandIsFlaggedUnlessAVersionHasIt()
    {
        var model = new MergeModel(
        [
            Unchanged("first\n"),
            new MergeRegion(MergeRegionKind.Conflict, "a\n", "b\n", "c\n"),
            Unchanged("last\n")
        ], MergeSourceMode.Exact);
        var edited = MergeSession.Start(model).Edit(1, 1, "<<<<<<< mine\nb\n=======\nc\n>>>>>>> theirs\n");
        var warning = MergeChecks.Check(edited, "notes.txt").Single();
        warning.Kind.Test().Be(MergeWarningKind.LeftoverMarker);
        warning.Names.Test().BeSequenceEqualTo(["<<<<<<< mine", "=======", ">>>>>>> theirs"]);

        // A file that documents markers carries them in its versions already.
        var documented = new MergeModel(
        [
            Unchanged("Example:\n=======\n"),
            new MergeRegion(MergeRegionKind.Conflict, "a\n", "b\n", "c\n")
        ], MergeSourceMode.Exact);
        MergeChecks.Check(MergeSession.Start(documented).Edit(1, 1, "=======\n"), "notes.txt").Test().BeEmpty();
    }

    [Test]
    public void AVeryLargeResultIsNotChecked()
    {
        var large = new string('x', MergeChecks.CharacterLimit) + "\n";
        var model = new MergeModel([new MergeRegion(MergeRegionKind.Conflict, "a\n", large, "<<<<<<< c\n")], MergeSourceMode.Exact);
        MergeChecks.Check(MergeSession.Start(model).Take(0, MergeSide.Current).Take(0, MergeSide.Incoming), "big.txt").Test().BeEmpty();
    }

    private static MergeRegion Unchanged(string text) => new(MergeRegionKind.Unchanged, text, text, text);
}
