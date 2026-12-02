using Avalonia.Input;
using JAAvila.FluentOperations;
using NUnit.Framework;

namespace Treesi.Desktop.Tests;

[TestFixture]
public sealed class SearchEverywhereLogicTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 24, 12, 0, 0, TimeSpan.Zero);
    private static DateTimeOffset At(int milliseconds) => Start.AddMilliseconds(milliseconds);

    [Test]
    public void TwoQuickShiftTapsOpenTheSearch()
    {
        var gesture = new ShiftShiftGesture();
        gesture.KeyDown(Key.LeftShift, At(0)); gesture.KeyUp(Key.LeftShift, At(60)).Test().BeFalse();
        gesture.KeyDown(Key.RightShift, At(200)); gesture.KeyUp(Key.RightShift, At(260)).Test().BeTrue();
        // A third tap starts a new pair instead of opening again.
        gesture.KeyDown(Key.LeftShift, At(320)); gesture.KeyUp(Key.LeftShift, At(360)).Test().BeFalse();
    }

    [Test]
    public void SlowTapsHeldShiftAndShiftUsedForTypingDoNotOpen()
    {
        var slow = new ShiftShiftGesture();
        slow.KeyDown(Key.LeftShift, At(0)); slow.KeyUp(Key.LeftShift, At(50));
        slow.KeyDown(Key.LeftShift, At(600)); slow.KeyUp(Key.LeftShift, At(650)).Test().BeFalse();

        var held = new ShiftShiftGesture();
        held.KeyDown(Key.LeftShift, At(0)); held.KeyUp(Key.LeftShift, At(50));
        held.KeyDown(Key.LeftShift, At(100)); held.KeyDown(Key.LeftShift, At(400)); held.KeyUp(Key.LeftShift, At(700)).Test().BeFalse();

        var typing = new ShiftShiftGesture();
        typing.KeyDown(Key.LeftShift, At(0)); typing.KeyDown(Key.A, At(20)); typing.KeyUp(Key.LeftShift, At(60));
        typing.KeyDown(Key.LeftShift, At(120)); typing.KeyUp(Key.LeftShift, At(160)).Test().BeFalse();

        var between = new ShiftShiftGesture();
        between.KeyDown(Key.LeftShift, At(0)); between.KeyUp(Key.LeftShift, At(40));
        between.KeyDown(Key.B, At(80));
        between.KeyDown(Key.LeftShift, At(120)); between.KeyUp(Key.LeftShift, At(160)).Test().BeFalse();
    }

    [TestCase("mwg", "MainWindow.Graph.cs")]
    [TestCase("graph", "MainWindow.Graph.cs")]
    [TestCase("MWGraph", "MainWindow.Graph.cs")]
    [TestCase("ren2037", "REN20370146994.cs")]
    public void LettersMatchInOrderAnywhere(string query, string candidate) => FuzzyMatcher.Match(query, candidate).Test().NotBeNull();

    [TestCase("xyz", "MainWindow.Graph.cs")]
    [TestCase("gm", "MainWindow.Graph.cs")]
    public void LettersOutOfOrderOrMissingDoNotMatch(string query, string candidate) => FuzzyMatcher.Match(query, candidate).Test().BeNull();

    [Test]
    public void WordStartsAndRunsScoreAboveScatteredLetters()
    {
        var starts = FuzzyMatcher.Match("mwg", "MainWindow.Graph.cs")!;
        var scattered = FuzzyMatcher.Match("mwg", "summwaregx.cs")!;
        (starts.Score > scattered.Score).Test().BeTrue();
        var run = FuzzyMatcher.Match("graph", "Graph.cs")!;
        var spread = FuzzyMatcher.Match("graph", "GreatRaphael.cs")!;
        (run.Score > spread.Score).Test().BeTrue();
        // The matched letters are reported so the row can highlight them.
        starts.Positions.SequenceEqual([0, 4, 11]).Test().BeTrue();
    }

    [Test]
    public void SeveralTermsMustAllMatch()
    {
        FuzzyMatcher.Match("report accion", "Reports/Accionista/REN.cs").Test().NotBeNull();
        FuzzyMatcher.Match("report zeta", "Reports/Accionista/REN.cs").Test().BeNull();
    }

    [TestCase("/f main", SearchCategory.Files, "main")]
    [TestCase("/c fix", SearchCategory.Commits, "fix")]
    [TestCase("/b feature", SearchCategory.References, "feature")]
    [TestCase("/x report", SearchCategory.Changes, "report")]
    [TestCase("/t total =", SearchCategory.Text, "total =")]
    [TestCase("plain text", null, "plain text")]
    [TestCase("/f", SearchCategory.Files, "")]
    public void PrefixesChooseACategory(string input, SearchCategory? category, string text)
    {
        var parsed = SearchPrefix.Parse(input);
        parsed.Category.Test().Be(category);
        parsed.Text.Test().Be(text);
        parsed.ShowsHelp.Test().BeFalse();
    }

    [TestCase("/")]
    [TestCase("/?")]
    public void ASlashAloneShowsThePrefixes(string input) => SearchPrefix.Parse(input).ShowsHelp.Test().BeTrue();
}
