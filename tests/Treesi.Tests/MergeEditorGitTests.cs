using System.Text;
using System.Text.Json;
using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Application;
using Treesi.Cli;
using Treesi.Domain;
using Treesi.Git;

namespace Treesi.Tests;

[TestFixture]
public sealed class MergeEditorGitTests
{
    private const string OrdersBase =
        "namespace Playground.Orders\n{\n    public sealed class OrderService\n    {\n" +
        "        private readonly decimal _taxRate = 0.21m;\n\n" +
        "        public decimal Total(IReadOnlyList<decimal> lines)\n        {\n            var sum = 0m;\n" +
        "            foreach (var line in lines)\n            {\n                if (line > 0)\n                {\n" +
        "                    sum += line;\n                }\n            }\n" +
        "            return sum * (1 + _taxRate);\n        }\n\n" +
        "        public string Describe(int id) => $\"Order {id}\";\n    }\n}\n";

    private static readonly string OrdersIncoming = OrdersBase
        .Replace("_taxRate = 0.21m;\n", "_taxRate = 0.21m;\n        private readonly decimal _discount = 0.10m;\n", StringComparison.Ordinal)
        .Replace("sum += line;", "sum += line * (1 - _discount);", StringComparison.Ordinal)
        .Replace("return sum * (1 + _taxRate);", "return Math.Round(sum * (1 + _taxRate), 2, MidpointRounding.AwayFromZero);", StringComparison.Ordinal)
        .Replace("$\"Order {id}\"", "$\"Order {id} (discount {_discount:P0} applied to every positive line)\"", StringComparison.Ordinal);

    private static readonly string OrdersCurrent = OrdersBase
        .Replace("_taxRate = 0.21m;", "_taxRate = 0.19m;", StringComparison.Ordinal)
        .Replace("if (line > 0)", "if (line >= 0)", StringComparison.Ordinal)
        .Replace("return sum * (1 + _taxRate);", "return decimal.Round(sum * (1 + _taxRate), 2);", StringComparison.Ordinal)
        .Replace("$\"Order {id}\"", "$\"Order #{id:D6} - totals include tax at the regional rate\"", StringComparison.Ordinal);

    private const string IncomingSubject = "feat: apply discounts to order totals";

    [Test]
    public async Task ReadsAnExactModelForATerminalMerge()
    {
        using var fixture = Playground();
        var git = new GitInspector();
        var target = await Target(git, fixture);
        var conflict = await new RepositoryMergeService(git).ReadConflictModelAsync(target, "Orders.cs");

        conflict.Test().NotBeNull();
        // The fingerprint alone, as a live refresh reads it, matches the model's.
        (await new RepositoryMergeService(git).ReadConflictFingerprintAsync(target, "Orders.cs")).Test().Be(conflict!.Fingerprint);
        (await new RepositoryMergeService(git).ReadConflictFingerprintAsync(target, "Missing.cs")).Test().BeNull();
        conflict!.Path.Test().Be("Orders.cs");
        conflict.Operation.Test().Be(RepositoryOperationKind.Merge);
        conflict.Model.Mode.Test().Be(MergeSourceMode.Exact);
        conflict.Model.ConflictCount.Test().Be(3);
        conflict.Current.Label.Test().Be("main");
        conflict.Current.Reference.Test().Be("refs/heads/main");
        conflict.Current.CommitId.Test().Be(fixture.Git("rev-parse", "main").Trim());
        conflict.Current.Subject.Test().Be("fix: use the regional tax rate");
        conflict.Incoming.Label.Test().Be("topic");
        conflict.Incoming.CommitId.Test().Be(fixture.Git("rev-parse", "topic").Trim());
        conflict.Incoming.Subject.Test().Be(IncomingSubject);
        conflict.Incoming.Author.Test().Be("Treesi Test");
        conflict.Incoming.AuthoredAt.Test().NotBeNullOrEmpty();
        conflict.Fingerprint.OperationHead.Test().Be(conflict.Incoming.CommitId);

        // The read-only reader shares the implementation without the write gate.
        IRepositoryReader reader = git;
        var readOnly = await reader.ReadConflictModelAsync(fixture.Root, "Orders.cs", CancellationToken.None);
        readOnly!.Model.Mode.Test().Be(MergeSourceMode.Exact);
        readOnly.Fingerprint.Test().Be(conflict.Fingerprint);
    }

    [TestCase("merge", null)]
    [TestCase("diff3", null)]
    [TestCase("zdiff3", null)]
    [TestCase(null, 11)]
    [TestCase("diff3", 9)]
    public async Task ReadsExactModelsInTheRepositoryConflictStyleAndMarkerSize(string? style, int? markerSize)
    {
        using var fixture = Merge(f => f.Write("Orders.cs", OrdersBase), f => f.Write("Orders.cs", OrdersIncoming),
            f => f.Write("Orders.cs", OrdersCurrent), f =>
            {
                if (style is not null) f.Git("config", "merge.conflictStyle", style);
                if (markerSize is { } size) f.Write(".gitattributes", "*.cs conflict-marker-size=" + size + "\n");
            });
        if (markerSize is { } width)
            File.ReadAllText(Path.Combine(fixture.Root, "Orders.cs")).Contains("\n" + new string('<', width) + " ", StringComparison.Ordinal).Test().BeTrue();
        var git = new GitInspector();

        var conflict = await new RepositoryMergeService(git).ReadConflictModelAsync(await Target(git, fixture), "Orders.cs");

        conflict!.Model.Mode.Test().Be(MergeSourceMode.Exact);
        conflict.Model.ConflictCount.Test().Be(3);
    }

    // The style came from outside the repository config (user-level config or `git -c`), which Treesi cannot see.
    [TestCase("zdiff3")]
    [TestCase("diff3")]
    public async Task GlobalZdiff3MergeStillReadsExact(string style)
    {
        using var fixture = Merge(f => f.Write("Orders.cs", OrdersBase), f => f.Write("Orders.cs", OrdersIncoming),
            f => f.Write("Orders.cs", OrdersCurrent), mergeStyle: style);
        fixture.GitAllowingFailure("config", "--get", "merge.conflictStyle").Test().Be("");
        File.ReadAllText(Path.Combine(fixture.Root, "Orders.cs")).Contains("\n||||||| ", StringComparison.Ordinal).Test().BeTrue();
        var git = new GitInspector();

        var conflict = await new RepositoryMergeService(git).ReadConflictModelAsync(await Target(git, fixture), "Orders.cs");

        conflict!.Model.Mode.Test().Be(MergeSourceMode.Exact);
        conflict.Model.ConflictCount.Test().Be(3);
    }

    [Test]
    public async Task ReaderDefaultsReportAnUnsupportedConflictModel()
    {
        IRepositoryReader reader = new NoConflictModels();
        await Reject(() => reader.ReadConflictModelAsync("/repo", "file.txt", CancellationToken.None), "unsupported_conflict");
    }

    [Test]
    public async Task MarkdownUnderlinesSurviveTheRoundTrip()
    {
        const string readme = "Title\n=======\n\nIntro line.\n\nOwner: platform team.\n";
        using var fixture = Merge(
            f => f.Write("README.md", readme),
            f => f.Write("README.md", readme.Replace("platform", "pricing", StringComparison.Ordinal)),
            f => f.Write("README.md", readme.Replace("platform", "billing", StringComparison.Ordinal)));
        var git = new GitInspector();
        var merge = new RepositoryMergeService(git);
        var target = await Target(git, fixture);
        var conflict = await merge.ReadConflictModelAsync(target, "README.md");

        conflict!.Model.Mode.Test().Be(MergeSourceMode.Exact);
        conflict.Model.ConflictCount.Test().Be(1);
        conflict.Model.Regions.Any(region => region.Kind == MergeRegionKind.Unchanged &&
            region.Base.StartsWith("Title\n=======\n", StringComparison.Ordinal)).Test().BeTrue();

        var result = TakeEveryConflict(conflict.Model, MergeSide.Incoming);
        await merge.ApplyAsync(target, conflict, result);
        Equal(File.ReadAllText(Path.Combine(fixture.Root, "README.md")), "Title\n=======\n\nIntro line.\n\nOwner: pricing team.\n").Test().BeTrue();
    }

    [Test]
    public async Task ConflictCommandReportsRegions()
    {
        using var fixture = Playground();
        using var output = new StringWriter();

        var exit = await CommandLine.RunAsync(["conflict", fixture.Root, "Orders.cs"], output, new InspectionService(new GitInspector()));

        exit.Test().Be(0);
        using var document = JsonDocument.Parse(output.ToString());
        var root = document.RootElement;
        root.GetProperty("contentTrust").GetString().Test().Be("untrusted");
        root.GetProperty("ok").GetBoolean().Test().BeTrue();
        var data = root.GetProperty("data");
        data.GetProperty("path").GetString().Test().Be("Orders.cs");
        data.GetProperty("operation").GetString().Test().Be("merge");
        data.GetProperty("mode").GetString().Test().Be("exact");
        data.GetProperty("current").GetProperty("label").GetString().Test().Be("main");
        data.GetProperty("incoming").GetProperty("subject").GetString().Test().Be(IncomingSubject);
        data.TryGetProperty("fingerprint", out _).Test().BeFalse();
        var regions = data.GetProperty("regions").EnumerateArray().ToArray();
        regions.Count(region => region.GetProperty("kind").GetString() == "conflict").Test().Be(3);
        regions.All(region => region.TryGetProperty("base", out _) && region.TryGetProperty("current", out _) && region.TryGetProperty("incoming", out _)).Test().BeTrue();
    }

    [Test]
    public async Task ConflictCommandRejectsCleanFiles()
    {
        using var fixture = Playground();
        fixture.Write("Clean.txt", "nothing to merge\n");
        using var output = new StringWriter();

        var exit = await CommandLine.RunAsync(["conflict", fixture.Root, "Clean.txt"], output, new InspectionService(new GitInspector()));

        exit.Test().Be(1);
        using var document = JsonDocument.Parse(output.ToString());
        document.RootElement.GetProperty("ok").GetBoolean().Test().BeFalse();
        document.RootElement.GetProperty("error").GetProperty("code").GetString().Test().Be("unsupported_conflict");
    }

    [Test]
    public async Task CapabilitiesListTheConflictCommand()
    {
        using var output = new StringWriter();
        await CommandLine.RunAsync(["capabilities"], output, new InspectionService(new GitInspector()));
        using var document = JsonDocument.Parse(output.ToString());
        document.RootElement.GetProperty("data").GetProperty("commands").EnumerateArray().Select(item => item.GetString()).Contains("conflict").Test().BeTrue();
    }

    [Test]
    public async Task ApplyWritesTheResultAndStagesIt()
    {
        using var fixture = Playground();
        var git = new GitInspector();
        var merge = new RepositoryMergeService(git);
        var target = await Target(git, fixture);
        var conflict = await merge.ReadConflictModelAsync(target, "Orders.cs");
        var result = TakeEveryConflict(conflict!.Model, MergeSide.Current);

        await merge.ApplyAsync(target, conflict, result);

        fixture.Git("ls-files", "-u", "--", "Orders.cs").Test().Be("");
        Equal(File.ReadAllText(Path.Combine(fixture.Root, "Orders.cs")), result).Test().BeTrue();
        Equal(fixture.Git("cat-file", "-p", ":0:Orders.cs"), result).Test().BeTrue();
        result.Contains("_discount = 0.10m", StringComparison.Ordinal).Test().BeFalse();
        result.Contains("line * (1 - _discount)", StringComparison.Ordinal).Test().BeTrue();
    }

    [Test]
    public async Task ApplyKeepsWorkingFileLineEndings()
    {
        using var fixture = Playground(crlf: true);
        File.ReadAllText(Path.Combine(fixture.Root, "Orders.cs")).Contains("\r\n", StringComparison.Ordinal).Test().BeTrue();
        var git = new GitInspector();
        var merge = new RepositoryMergeService(git);
        var target = await Target(git, fixture);
        var conflict = await merge.ReadConflictModelAsync(target, "Orders.cs");
        conflict!.Model.Mode.Test().Be(MergeSourceMode.Exact);
        var result = TakeEveryConflict(conflict.Model, MergeSide.Incoming);
        result.Contains('\r').Test().BeFalse();

        await merge.ApplyAsync(target, conflict, result);

        Equal(File.ReadAllText(Path.Combine(fixture.Root, "Orders.cs")), result.Replace("\n", "\r\n", StringComparison.Ordinal)).Test().BeTrue();
        Equal(fixture.Git("cat-file", "-p", ":0:Orders.cs"), result).Test().BeTrue();
    }

    [Test]
    public async Task ApplyKeepsAByteOrderMark()
    {
        var bom = "﻿";
        using var fixture = Merge(
            f => WriteBytes(f, "notes.txt", bom + "one\ntwo\nthree\n"),
            f => WriteBytes(f, "notes.txt", bom + "one\nTWO\nthree\n"),
            f => WriteBytes(f, "notes.txt", bom + "one\n2\nthree\n"));
        var git = new GitInspector();
        var merge = new RepositoryMergeService(git);
        var target = await Target(git, fixture);
        var conflict = await merge.ReadConflictModelAsync(target, "notes.txt");
        conflict!.Model.Mode.Test().Be(MergeSourceMode.Exact);

        await merge.ApplyAsync(target, conflict, "one\nTWO\nthree\n");

        var bytes = File.ReadAllBytes(Path.Combine(fixture.Root, "notes.txt"));
        Equal(Convert.ToHexString(bytes), Convert.ToHexString([0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("one\nTWO\nthree\n")])).Test().BeTrue();
    }

    [Test]
    public async Task ApplyRefusesWhenTheFileChangedOutside()
    {
        using var fixture = Playground();
        var git = new GitInspector();
        var merge = new RepositoryMergeService(git);
        var target = await Target(git, fixture);
        var conflict = await merge.ReadConflictModelAsync(target, "Orders.cs");
        var changed = File.ReadAllText(Path.Combine(fixture.Root, "Orders.cs")) + "// edited elsewhere\n";
        fixture.Write("Orders.cs", changed);

        await Reject(() => merge.ApplyAsync(target, conflict!, TakeEveryConflict(conflict!.Model, MergeSide.Current)), "conflict_changed");

        Equal(File.ReadAllText(Path.Combine(fixture.Root, "Orders.cs")), changed).Test().BeTrue();
        fixture.Git("ls-files", "-u", "--", "Orders.cs").Test().NotBe("");
    }

    [Test]
    public async Task ApplyRefusesMarkers()
    {
        using var fixture = Playground();
        var git = new GitInspector();
        var merge = new RepositoryMergeService(git);
        var target = await Target(git, fixture);
        var conflict = await merge.ReadConflictModelAsync(target, "Orders.cs");
        var before = File.ReadAllText(Path.Combine(fixture.Root, "Orders.cs"));

        await Reject(() => merge.ApplyAsync(target, conflict!, "keep\n<<<<<<< HEAD\nmine\n=======\ntheirs\n>>>>>>> topic\n"), "invalid_resolution");
        await Reject(() => merge.ApplyAsync(target, conflict!, "keep\n>>>>>>>\n"), "invalid_resolution");

        Equal(File.ReadAllText(Path.Combine(fixture.Root, "Orders.cs")), before).Test().BeTrue();
    }

    [Test]
    public async Task ApplyAllowsMarkerLikeLinesThatTheFileAlreadyHas()
    {
        var recorder = new ApplyRecorder();
        var merge = new RepositoryMergeService(recorder);
        var target = new RepositoryWriteTarget(Path.GetFullPath("repo"), "refs/heads/main", new string('a', 40));
        const string banner = "<<<<<<< not a conflict, a banner\n";
        var model = new MergeModel([new MergeRegion(MergeRegionKind.Unchanged, banner, banner, banner),
            new MergeRegion(MergeRegionKind.Conflict, "a\n", "b\n", "c\n")], MergeSourceMode.Exact);
        var info = new MergeSideInfo("main", "refs/heads/main", new string('a', 40), "subject", "author", "2026-01-01T00:00:00Z");
        var conflict = new ConflictModel("file.txt", RepositoryOperationKind.Merge, model, info, info, new("head", "index", "working"));

        await merge.ApplyAsync(target, conflict, banner + "b\n");
        await Reject(() => merge.ApplyAsync(target, conflict, banner + ">>>>>>> theirs\n"), "invalid_resolution");
        await Reject(() => merge.ApplyAsync(target, conflict, "<<<<<<<<<< wide\r\n"), "invalid_resolution");

        recorder.Results.Count.Test().Be(1);
        Equal(recorder.Results[0], banner + "b\n").Test().BeTrue();
    }

    [Test]
    public async Task ApplyRefusesMarkersOfABrokenBlockInAMarkersOnlyModel()
    {
        using var fixture = Playground();
        var path = Path.Combine(fixture.Root, "Orders.cs");
        var working = File.ReadAllText(path);
        var separator = working.IndexOf("\n=======\n", StringComparison.Ordinal) + 1;
        var broken = working.Remove(separator, "=======\n".Length);
        fixture.Write("Orders.cs", broken);
        var git = new GitInspector();
        var merge = new RepositoryMergeService(git);
        var target = await Target(git, fixture);
        var conflict = await merge.ReadConflictModelAsync(target, "Orders.cs");
        conflict!.Model.Mode.Test().Be(MergeSourceMode.MarkersOnly);
        var result = TakeEveryConflict(conflict.Model, MergeSide.Current);
        result.Contains("<<<<<<< HEAD\n", StringComparison.Ordinal).Test().BeTrue();

        await Reject(() => merge.ApplyAsync(target, conflict, result), "invalid_resolution");

        Equal(File.ReadAllText(path), broken).Test().BeTrue();
        fixture.Git("ls-files", "-u", "--", "Orders.cs").Test().NotBe("");
    }

    [Test]
    public async Task ApplyThroughThePortRefusesMarkers()
    {
        using var fixture = Playground();
        var git = new GitInspector();
        var target = await Target(git, fixture);
        var conflict = await git.ReadConflictModelAsync(target, "Orders.cs", CancellationToken.None);
        var before = File.ReadAllText(Path.Combine(fixture.Root, "Orders.cs"));

        await Reject(() => git.ApplyResolutionAsync(target, conflict!, "keep\n<<<<<<< HEAD\nmine\n", CancellationToken.None), "invalid_resolution");
        await Reject(() => git.ApplyResolutionAsync(target, conflict!, "keep\n>>>>>>>>>>\n", CancellationToken.None), "invalid_resolution");

        Equal(File.ReadAllText(Path.Combine(fixture.Root, "Orders.cs")), before).Test().BeTrue();
    }

    [Test]
    public async Task ApplyKeepsMarkerLikeLinesThatAVersionHas()
    {
        const string banner = ">>>>>>> generated banner\n";
        using var fixture = Merge(
            f => f.Write("banner.txt", banner + "one\ntwo\n"),
            f => f.Write("banner.txt", banner + "one\nincoming\n"),
            f => f.Write("banner.txt", banner + "one\ncurrent\n"));
        var git = new GitInspector();
        var target = await Target(git, fixture);
        var conflict = await git.ReadConflictModelAsync(target, "banner.txt", CancellationToken.None);

        await git.ApplyResolutionAsync(target, conflict!, banner + "one\nboth\n", CancellationToken.None);

        Equal(fixture.Git("cat-file", "-p", ":0:banner.txt"), banner + "one\nboth\n").Test().BeTrue();
    }

    [TestCase(true, true, true, "100755")]
    [TestCase(false, false, true, "100755")]
    [TestCase(true, true, false, "100644")]
    [TestCase(false, true, false, "100755")]
    public async Task ApplyStagesTheMergedFileMode(bool baseExecutable, bool currentExecutable, bool incomingExecutable, string expected)
    {
        using var fixture = Merge(
            f => WriteTool(f, "a\nb\nc\n", baseExecutable),
            f => WriteTool(f, "a\nincoming\nc\n", incomingExecutable),
            f => WriteTool(f, "a\ncurrent\nc\n", currentExecutable));
        fixture.Git("ls-files", "-s", "--", "tool.sh").Contains(" 3\t", StringComparison.Ordinal).Test().BeTrue();
        var git = new GitInspector();
        var merge = new RepositoryMergeService(git);
        var target = await Target(git, fixture);
        var conflict = await merge.ReadConflictModelAsync(target, "tool.sh");

        await merge.ApplyAsync(target, conflict!, "a\nresolved\nc\n");

        var staged = fixture.Git("ls-files", "-s", "--", "tool.sh").Trim();
        staged.StartsWith(expected + " ", StringComparison.Ordinal).Test().BeTrue();
        staged.EndsWith(" 0\ttool.sh", StringComparison.Ordinal).Test().BeTrue();
        Equal(fixture.Git("cat-file", "-p", ":0:tool.sh"), "a\nresolved\nc\n").Test().BeTrue();
    }

    [TestCase(false)]
    [TestCase(true)]
    public void WorkingBlobIdsMatchGit(bool sha256)
    {
        using var fixture = new GitFixture(sha256);
        byte[] bytes = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("one\r\ntwo\n")];
        WriteBytes(fixture, "id.txt", bytes);
        var expected = fixture.Git("hash-object", "--no-filters", "--", "id.txt").Trim();

        GitInspector.BlobId(bytes, expected.Length).Test().Be(expected);
    }

    [Test]
    public async Task GitFailuresWhileRebuildingTheMergeFallBackToMarkersOnly()
    {
        using var fixture = Playground();
        var diffTimesOut = new GitInspector(arguments => arguments.Contains("-U0") ? throw new InspectionException("timeout", "Simulated timeout.") : null);
        var styleTooLarge = new GitInspector(arguments => arguments.Contains("merge.conflictStyle") && arguments.Contains("--get")
            ? throw new InspectionException("output_limit", "Simulated limit.") : null);

        foreach (var git in new[] { diffTimesOut, styleTooLarge })
        {
            var conflict = await new RepositoryMergeService(git).ReadConflictModelAsync(await Target(git, fixture), "Orders.cs");
            conflict!.Model.Mode.Test().Be(MergeSourceMode.MarkersOnly);
            conflict.Model.ConflictCount.Test().Be(2);
        }
    }

    [Test]
    public async Task VersionsGitCannotReadLeaveTheFileUnsupported()
    {
        using var fixture = Playground();
        var tooLarge = new GitInspector(arguments => arguments.Contains("cat-file") ? throw new InspectionException("output_limit", "Simulated limit.") : null);
        var failing = new GitInspector(arguments => arguments.Contains("cat-file") ? new GitResult(128, "") : null);
        var cancelled = new GitInspector(arguments => arguments.Contains("cat-file") ? throw new OperationCanceledException() : null);

        foreach (var git in new[] { tooLarge, failing })
            (await new RepositoryMergeService(git).ReadConflictModelAsync(await Target(git, fixture), "Orders.cs")).Test().BeNull();
        var target = await Target(cancelled, fixture);
        await new Func<Task>(() => new RepositoryMergeService(cancelled).ReadConflictModelAsync(target, "Orders.cs"))
            .Test().ThrowAsync<OperationCanceledException>();
    }

    [Test]
    public async Task ReadsTheThreeVersionsInOneGitProcess()
    {
        using var fixture = Playground();
        var calls = new List<string[]>();
        var git = new GitInspector(arguments => { lock (calls) calls.Add([.. arguments]); return null; });
        var target = await Target(git, fixture);
        lock (calls) calls.Clear();

        var conflict = await git.ReadConflictModelAsync(target, "Orders.cs", CancellationToken.None);

        conflict!.Model.ConflictCount.Test().Be(3);
        lock (calls)
        {
            calls.Count(call => call.Contains("cat-file")).Test().Be(1);
            calls.Single(call => call.Contains("cat-file")).Contains("--batch").Test().BeTrue();
            calls.Any(call => call.Contains("hash-object") && call.Contains("-t")).Test().BeFalse();
        }
    }

    [Test]
    public async Task TalliesMatchTheEditorCount()
    {
        using var fixture = Playground();
        var git = new GitInspector();
        var merge = new RepositoryMergeService(git);
        var target = await Target(git, fixture);

        var tally = (await merge.CountConflictsAsync(target, ["Orders.cs"])).Single();

        tally.Path.Test().Be("Orders.cs");
        tally.Conflicts.Test().Be(3);
        (tally.Fingerprint == await merge.ReadConflictFingerprintAsync(target, "Orders.cs")).Test().BeTrue();
    }

    [Test]
    public async Task TalliesReuseUnchangedFiles()
    {
        using var fixture = Playground();
        var calls = new List<string[]>();
        var git = new GitInspector(arguments => { lock (calls) calls.Add([.. arguments]); return null; });
        var merge = new RepositoryMergeService(git);
        var target = await Target(git, fixture);
        var first = (await merge.CountConflictsAsync(target, ["Orders.cs"])).Single();
        lock (calls) calls.Clear();

        var second = (await merge.CountConflictsAsync(target, ["Orders.cs"])).Single();

        (second == first).Test().BeTrue();
        lock (calls)
        {
            calls.Any(call => call.Contains("merge-file")).Test().BeFalse();
            calls.Any(call => call.Contains("cat-file")).Test().BeFalse();
        }
    }

    [Test]
    public async Task TalliesReuseUnsupportedFiles()
    {
        using var fixture = Merge(
            f => { WriteBytes(f, "binary.dat", [0x61, 0x00, 0x62, 0x0A]); f.Write("text.txt", "one\ntwo\nthree\n"); },
            f => { WriteBytes(f, "binary.dat", [0x61, 0x00, 0x69, 0x0A]); f.Write("text.txt", "one\nincoming\nthree\n"); },
            f => { WriteBytes(f, "binary.dat", [0x61, 0x00, 0x63, 0x0A]); f.Write("text.txt", "one\ncurrent\nthree\n"); });
        var calls = new List<string[]>();
        var git = new GitInspector(arguments => { lock (calls) calls.Add([.. arguments]); return null; });
        var merge = new RepositoryMergeService(git);
        var target = await Target(git, fixture);
        (await merge.CountConflictsAsync(target, ["binary.dat", "text.txt"])).Select(tally => tally.Path).Test().BeEquivalentTo(new[] { "text.txt" });
        lock (calls) calls.Clear();

        var tallies = await merge.CountConflictsAsync(target, ["binary.dat", "text.txt"]);

        tallies.Select(tally => tally.Path).Test().BeEquivalentTo(new[] { "text.txt" });
        lock (calls)
        {
            calls.Any(call => call.Contains("cat-file")).Test().BeFalse();
            calls.Any(call => call.Contains("merge-file")).Test().BeFalse();
        }
    }

    [Test]
    public async Task TalliesRetryVersionsGitCouldNotRead()
    {
        using var fixture = Playground();
        var failing = true;
        var git = new GitInspector(arguments => failing && arguments.Contains("cat-file") ? new GitResult(128, "") : null);
        var merge = new RepositoryMergeService(git);
        var target = await Target(git, fixture);

        (await merge.CountConflictsAsync(target, ["Orders.cs"])).Test().BeEmpty();
        failing = false;

        (await merge.CountConflictsAsync(target, ["Orders.cs"])).Single().Conflicts.Test().Be(3);
    }

    [Platform(Include = "Win")]
    [Test]
    public async Task TalliesRetryAWorkingFileHeldOpen()
    {
        using var fixture = Playground();
        var git = new GitInspector();
        var merge = new RepositoryMergeService(git);
        var target = await Target(git, fixture);

        using (new FileStream(Path.Combine(fixture.Root, "Orders.cs"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            (await merge.CountConflictsAsync(target, ["Orders.cs"])).Test().BeEmpty();

        (await merge.CountConflictsAsync(target, ["Orders.cs"])).Single().Conflicts.Test().Be(3);
    }

    [Test]
    public async Task TalliesLeaveOutOnlyTheFileThatFails()
    {
        using var fixture = Merge(
            f => { f.Write("Bad.txt", "one\ntwo\n"); f.Write("Good.txt", "one\ntwo\n"); },
            f => { f.Write("Bad.txt", "one\nincoming\n"); f.Write("Good.txt", "one\nincoming\n"); },
            f => { f.Write("Bad.txt", "one\ncurrent\n"); f.Write("Good.txt", "one\ncurrent\n"); });
        var failing = true;
        var git = new GitInspector(arguments => failing && arguments.Contains("check-attr") && arguments.Contains("Bad.txt")
            ? throw new InspectionException("git_failed", "Simulated failure.") : null);
        var merge = new RepositoryMergeService(git);
        var target = await Target(git, fixture);

        var tallies = await merge.CountConflictsAsync(target, ["Bad.txt", "Good.txt"]);

        tallies.Select(tally => tally.Path).Test().BeEquivalentTo(new[] { "Good.txt" });
        failing = false;
        (await merge.CountConflictsAsync(target, ["Bad.txt", "Good.txt"])).Select(tally => tally.Path).Test().BeEquivalentTo(new[] { "Bad.txt", "Good.txt" });
        var cancelled = new GitInspector(arguments => arguments.Contains("check-attr") && arguments.Contains("Bad.txt") ? throw new OperationCanceledException() : null);
        var cancelledTarget = await Target(cancelled, fixture);
        await new Func<Task>(() => new RepositoryMergeService(cancelled).CountConflictsAsync(cancelledTarget, ["Bad.txt", "Good.txt"]))
            .Test().ThrowAsync<OperationCanceledException>();
    }

    [Test]
    public async Task TalliesKeepOnlyCountsOfTheBytesTheFingerprintNames()
    {
        using var fixture = Playground();
        var path = Path.Combine(fixture.Root, "Orders.cs");
        var original = File.ReadAllBytes(path);
        var originalId = fixture.Git("hash-object", "--no-filters", "--", "Orders.cs").Trim();
        // The file is hashed as it was, then changes before its text is read for the model.
        var hashedBeforeTheChange = false;
        var git = new GitInspector(arguments => hashedBeforeTheChange && arguments.Contains("--stdin-paths") ? new GitResult(0, originalId + "\n") : null);
        var merge = new RepositoryMergeService(git);
        var target = await Target(git, fixture);
        var working = File.ReadAllText(path);
        var open = working.IndexOf("<<<<<<< ", StringComparison.Ordinal);
        var close = working.IndexOf('\n', working.IndexOf(">>>>>>> ", open, StringComparison.Ordinal)) + 1;
        fixture.Write("Orders.cs", working[..open] + "        private readonly decimal _taxRate = 0.19m;\n" + working[close..]);
        hashedBeforeTheChange = true;
        (await merge.CountConflictsAsync(target, ["Orders.cs"])).Single().Conflicts.Test().NotBe(3);

        // The file goes back to what was hashed: its count is the one of those bytes, not the one read in between.
        hashedBeforeTheChange = false;
        File.WriteAllBytes(path, original);

        (await merge.CountConflictsAsync(target, ["Orders.cs"])).Single().Conflicts.Test().Be(3);
    }

    [Test]
    public async Task AnOversizeReadIsNotCachedUnderAStaleFingerprint()
    {
        using var fixture = Playground();
        var path = Path.Combine(fixture.Root, "Orders.cs");
        var original = File.ReadAllBytes(path);
        var originalId = fixture.Git("hash-object", "--no-filters", "--", "Orders.cs").Trim();
        // The file is hashed as it was, then grows past what the editor opens before it is read for the model.
        var hashedBeforeTheChange = false;
        var git = new GitInspector(arguments => hashedBeforeTheChange && arguments.Contains("--stdin-paths") ? new GitResult(0, originalId + "\n") : null);
        var merge = new RepositoryMergeService(git);
        var target = await Target(git, fixture);
        var grown = new byte[GitProcess.OutputLimit + 1];
        Array.Fill(grown, (byte)'x');
        File.WriteAllBytes(path, grown);
        hashedBeforeTheChange = true;
        (await merge.CountConflictsAsync(target, ["Orders.cs"])).Test().BeEmpty();

        // The file goes back to what was hashed: the size it had in between says nothing about those bytes.
        hashedBeforeTheChange = false;
        File.WriteAllBytes(path, original);

        (await merge.CountConflictsAsync(target, ["Orders.cs"])).Single().Conflicts.Test().Be(3);
    }

    [Test]
    public async Task TalliesLeaveOutOnlyASubmoduleConflict()
    {
        // Both branches move a submodule's pointer, which conflicts like a file but whose path is a directory.
        static void Pointer(GitFixture f, char digit)
        {
            Directory.CreateDirectory(Path.Combine(f.Root, "sub"));
            f.Git("update-index", "--add", "--cacheinfo", "160000," + new string(digit, 40) + ",sub");
        }
        using var fixture = Merge(
            f => { Pointer(f, '1'); f.Write("text.txt", "one\ntwo\n"); },
            f => { Pointer(f, '2'); f.Write("text.txt", "one\nincoming\n"); },
            f => { Pointer(f, '3'); f.Write("text.txt", "one\ncurrent\n"); });
        Directory.CreateDirectory(Path.Combine(fixture.Root, "sub"));
        fixture.Git("ls-files", "-u", "--", "sub").Contains("160000", StringComparison.Ordinal).Test().BeTrue();
        var git = new GitInspector();
        var target = await Target(git, fixture);

        var tallies = await new RepositoryMergeService(git).CountConflictsAsync(target, ["sub", "text.txt"]);

        tallies.Select(tally => tally.Path).Test().BeEquivalentTo(new[] { "text.txt" });
        tallies.Single().Conflicts.Test().Be(1);
    }

    [Test]
    public async Task TalliesFollowOutsideEdits()
    {
        using var fixture = Playground();
        var git = new GitInspector();
        var merge = new RepositoryMergeService(git);
        var target = await Target(git, fixture);
        (await merge.CountConflictsAsync(target, ["Orders.cs"])).Single().Conflicts.Test().Be(3);
        var path = Path.Combine(fixture.Root, "Orders.cs");
        var working = File.ReadAllText(path);
        var open = working.IndexOf("<<<<<<< ", StringComparison.Ordinal);
        var close = working.IndexOf('\n', working.IndexOf(">>>>>>> ", open, StringComparison.Ordinal)) + 1;
        fixture.Write("Orders.cs", working[..open] + "        private readonly decimal _taxRate = 0.19m;\n" + working[close..]);

        var tally = (await merge.CountConflictsAsync(target, ["Orders.cs"])).Single();

        var model = await merge.ReadConflictModelAsync(target, "Orders.cs");
        tally.Conflicts.Test().Be(model!.Model.ConflictCount);
        tally.Conflicts.Test().NotBe(3);
        (tally.Fingerprint == model.Fingerprint).Test().BeTrue();
    }

    [Test]
    public async Task TalliesSkipUnsupportedFiles()
    {
        using var fixture = Merge(
            f =>
            {
                f.Write("gone.txt", "one\ntwo\n");
                WriteBytes(f, "binary.dat", [0x61, 0x00, 0x62, 0x0A]);
                f.Write("text.txt", "one\ntwo\nthree\n");
            },
            f =>
            {
                f.Git("rm", "-q", "--", "gone.txt");
                WriteBytes(f, "binary.dat", [0x61, 0x00, 0x69, 0x0A]);
                f.Write("text.txt", "one\nincoming\nthree\n");
            },
            f =>
            {
                f.Write("gone.txt", "one\nchanged\n");
                WriteBytes(f, "binary.dat", [0x61, 0x00, 0x63, 0x0A]);
                f.Write("text.txt", "one\ncurrent\nthree\n");
            });
        var git = new GitInspector();
        var target = await Target(git, fixture);
        fixture.Git("ls-files", "-u", "--", "gone.txt").Test().NotBeNullOrEmpty();

        var tallies = await new RepositoryMergeService(git).CountConflictsAsync(target, ["gone.txt", "binary.dat", "text.txt"]);

        tallies.Select(tally => tally.Path).Test().BeEquivalentTo(new[] { "text.txt" });
        tallies.Single().Conflicts.Test().Be(1);
    }

    [Test]
    public async Task TalliesUseThreeGitProcessesForUnchangedFiles()
    {
        string[] names = ["One.txt", "Two.txt", "Three.txt", "Four.txt", "Five.txt"];
        using var fixture = Merge(
            f => { foreach (var name in names) f.Write(name, "one\ntwo\nthree\n"); },
            f => { foreach (var name in names) f.Write(name, "one\nincoming\nthree\n"); },
            f => { foreach (var name in names) f.Write(name, "one\ncurrent\nthree\n"); });
        var calls = new List<string[]>();
        var git = new GitInspector(arguments => { lock (calls) calls.Add([.. arguments]); return null; });
        var merge = new RepositoryMergeService(git);
        var target = await Target(git, fixture);
        (await merge.CountConflictsAsync(target, names)).Count.Test().Be(5);
        lock (calls) calls.Clear();

        var tallies = await merge.CountConflictsAsync(target, names);

        tallies.Select(tally => tally.Path).Test().BeEquivalentTo(names);
        tallies.All(tally => tally.Conflicts == 1).Test().BeTrue();
        lock (calls)
        {
            calls.Count(call => call.Contains("ls-files")).Test().Be(1);
            calls.Count(call => call.Contains("hash-object")).Test().Be(1);
            calls.Any(call => call.Contains("merge-file") || call.Contains("cat-file") || call.Contains("diff")).Test().BeFalse();
            (calls.Count <= 5).Test().BeTrue();
        }
    }

    [Test]
    public async Task TallyFingerprintsReadPatternLikeNamesLiterally()
    {
        // Every Git call takes its paths literally, so a name that looks like a pattern matches only itself and needs no
        // read of its own.
        using var fixture = Merge(
            f => { f.Write("o[r]ders.txt", "one\ntwo\n"); f.Write("orders.txt", "one\ntwo\n"); },
            f => { f.Write("o[r]ders.txt", "one\nincoming\n"); f.Write("orders.txt", "one\nincoming\n"); },
            f => { f.Write("o[r]ders.txt", "one\ncurrent\n"); f.Write("orders.txt", "one\ncurrent\n"); });
        var calls = new List<string[]>();
        var git = new GitInspector(arguments => { lock (calls) calls.Add([.. arguments]); return null; });
        var merge = new RepositoryMergeService(git);
        var target = await Target(git, fixture);
        lock (calls) calls.Clear();

        var tallies = await merge.CountConflictsAsync(target, ["o[r]ders.txt", "orders.txt"]);

        tallies.Count.Test().Be(2);
        lock (calls) calls.Count(call => call.Contains("ls-files")).Test().Be(1);
        foreach (var tally in tallies)
            (tally.Fingerprint == await merge.ReadConflictFingerprintAsync(target, tally.Path)).Test().BeTrue();
    }

    [Test]
    public async Task TallyRequestsAreBounded()
    {
        using var fixture = Playground();
        var git = new GitInspector();
        var merge = new RepositoryMergeService(git);
        var target = await Target(git, fixture);

        await Reject(() => merge.CountConflictsAsync(target, [.. Enumerable.Repeat("Orders.cs", 2001)]), "invalid_path");
        await Reject(() => merge.CountConflictsAsync(target, ["Orders.cs", " "]), "invalid_path", "A path is required.");
        await Reject(() => merge.CountConflictsAsync(target, ["../Orders.cs"]), "invalid_path");
        (await merge.CountConflictsAsync(target, [.. Enumerable.Repeat("Orders.cs", 2000)])).Count.Test().Be(1);
    }

    [Test]
    public async Task BothAddedCountsExactlyOneConflict()
    {
        using var fixture = Merge(f => f.Write("Keep.txt", "keep\n"), f => f.Write("New.cs", "incoming\nshared\n"),
            f => f.Write("New.cs", "current\nshared\n"));
        var git = new GitInspector();
        var target = await Target(git, fixture);

        var conflict = await git.ReadConflictModelAsync(target, "New.cs", CancellationToken.None);

        conflict!.Model.Mode.Test().Be(MergeSourceMode.Exact);
        conflict.Model.ConflictCount.Test().Be(1);
        (await new RepositoryMergeService(git).CountConflictsAsync(target, ["New.cs"])).Single().Conflicts.Test().Be(1);
    }

    [Platform(Include = "Win")]
    [Test]
    public async Task LockedWorkingFileFallsBackToTheComparison()
    {
        using var fixture = Playground();
        var git = new GitInspector();
        var target = await Target(git, fixture);

        using (new FileStream(Path.Combine(fixture.Root, "Orders.cs"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            (await git.ReadConflictModelAsync(target, "Orders.cs", CancellationToken.None)).Test().BeNull();

        (await git.ReadConflictModelAsync(target, "Orders.cs", CancellationToken.None))!.Model.Mode.Test().Be(MergeSourceMode.Exact);
    }

    [Platform(Include = "Win")]
    [Test]
    public async Task ALockedWorkingFileHasAnUnreadableFingerprint()
    {
        using var fixture = Playground();
        var git = new GitInspector();
        var merge = new RepositoryMergeService(git);
        var target = await Target(git, fixture);
        var fingerprint = await merge.ReadConflictFingerprintAsync(target, "Orders.cs");

        // Held open by another program, the file says nothing about its conflict this time; the read itself does not fail.
        using (new FileStream(Path.Combine(fixture.Root, "Orders.cs"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            (await merge.ReadConflictFingerprintAsync(target, "Orders.cs")).Test().Be(ConflictFingerprint.Unreadable);

        (await merge.ReadConflictFingerprintAsync(target, "Orders.cs")).Test().Be(fingerprint);
        (fingerprint == ConflictFingerprint.Unreadable).Test().BeFalse();
    }

    [Test]
    public async Task BatchReadRejectsAMissingObject()
    {
        using var fixture = new GitFixture();
        var git = new GitInspector();
        var missing = new string('1', 40);

        await NoGitLeftAfter(git, () => Reject(() => git.ReadBlobsAsync(fixture.Root, [missing], CancellationToken.None), "git_failed"));
    }

    [Test]
    public async Task BatchReadRejectsANonBlob()
    {
        using var fixture = new GitFixture();
        var git = new GitInspector();
        var blob = fixture.Git("rev-parse", "HEAD:sample.txt").Trim();
        var tree = fixture.Git("rev-parse", "HEAD^{tree}").Trim();

        // The blob before it is read in full; the tree after it fails the read.
        await NoGitLeftAfter(git, () => Reject(() => git.ReadBlobsAsync(fixture.Root, [blob, tree], CancellationToken.None), "git_failed"));
    }

    [Test]
    public async Task BatchReadRejectsAnOversizeObject()
    {
        using var fixture = new GitFixture();
        var large = new byte[GitProcess.OutputLimit + 1];
        Array.Fill(large, (byte)'x');
        File.WriteAllBytes(Path.Combine(fixture.Root, "large.txt"), large);
        var id = fixture.Git("hash-object", "-w", "--no-filters", "--", "large.txt").Trim();
        var git = new GitInspector();

        // Git is still writing the object when its header is refused, so it has to be stopped.
        await NoGitLeftAfter(git, () => Reject(() => git.ReadBlobsAsync(fixture.Root, [id], CancellationToken.None), "output_limit"));
    }

    [Test]
    public async Task BatchReadRejectsATruncatedStream()
    {
        using var fixture = new GitFixture();
        var id = fixture.Git("rev-parse", "HEAD:sample.txt").Trim();
        var git = new GitInspector(arguments => arguments.Contains("cat-file") ? new GitResult(0, id + " blob 100\nfirst\n") : null);

        await Reject(() => git.ReadBlobsAsync(fixture.Root, [id], CancellationToken.None), "git_failed");
    }

    // The Git processes the inspector started while the action ran have all ended once it returns, give or take a moment
    // for a stopped one to finish dying. Each is held from the moment it starts, so its id cannot pass to another process;
    // one that ended before it could be held is already gone. Other Git processes on the machine are not looked at.
    private static async Task NoGitLeftAfter(GitInspector git, Func<Task> action)
    {
        var started = new System.Collections.Concurrent.ConcurrentQueue<System.Diagnostics.Process?>();
        git.ProcessStarted = id =>
        {
            try { started.Enqueue(System.Diagnostics.Process.GetProcessById(id)); }
            catch (ArgumentException) { started.Enqueue(null); }
        };
        try { await action(); }
        finally { git.ProcessStarted = null; }
        // The read itself ran Git; otherwise there would be nothing to check.
        started.IsEmpty.Test().BeFalse();
        foreach (var process in started)
        {
            if (process is null) continue;
            using (process) process.WaitForExit(5000).Test().BeTrue();
        }
    }

    [Test]
    public async Task EditedWorkingFileReadsAsMarkersOnly()
    {
        using var fixture = Playground();
        var path = Path.Combine(fixture.Root, "Orders.cs");
        var working = File.ReadAllText(path);
        var open = working.IndexOf("<<<<<<< ", StringComparison.Ordinal);
        var close = working.IndexOf('\n', working.IndexOf(">>>>>>> ", open, StringComparison.Ordinal)) + 1;
        fixture.Write("Orders.cs", working[..open] + "        private readonly decimal _taxRate = 0.19m;\n" + working[close..]);
        var git = new GitInspector();

        var conflict = await new RepositoryMergeService(git).ReadConflictModelAsync(await Target(git, fixture), "Orders.cs");

        // Git's merge style joins the last two of the three conflicts into one block, so one block remains.
        conflict!.Model.Mode.Test().Be(MergeSourceMode.MarkersOnly);
        conflict.Model.ConflictCount.Test().Be(1);
        conflict.Model.Regions.Single(region => region.Kind == MergeRegionKind.Conflict).Current
            .StartsWith("            return decimal.Round", StringComparison.Ordinal).Test().BeTrue();
    }

    [Test]
    public async Task UnsupportedFilesReturnNull()
    {
        using var fixture = Merge(
            f =>
            {
                f.Write("gone.txt", "one\ntwo\n");
                WriteBytes(f, "latin.txt", [0x63, 0x61, 0x66, 0xE9, 0x0A, 0x62, 0x0A]);
                WriteBytes(f, "binary.dat", [0x61, 0x00, 0x62, 0x0A]);
            },
            f =>
            {
                f.Git("rm", "-q", "--", "gone.txt");
                WriteBytes(f, "latin.txt", [0x63, 0x61, 0x66, 0xE9, 0x0A, 0x69, 0x0A]);
                WriteBytes(f, "binary.dat", [0x61, 0x00, 0x69, 0x0A]);
            },
            f =>
            {
                f.Write("gone.txt", "one\nchanged\n");
                WriteBytes(f, "latin.txt", [0x63, 0x61, 0x66, 0xE9, 0x0A, 0x63, 0x0A]);
                WriteBytes(f, "binary.dat", [0x61, 0x00, 0x63, 0x0A]);
            });
        var git = new GitInspector();
        var merge = new RepositoryMergeService(git);
        var target = await Target(git, fixture);
        fixture.Git("ls-files", "-u").Contains("latin.txt", StringComparison.Ordinal).Test().BeTrue();

        (await merge.ReadConflictModelAsync(target, "gone.txt")).Test().BeNull();
        (await merge.ReadConflictModelAsync(target, "latin.txt")).Test().BeNull();
        (await merge.ReadConflictModelAsync(target, "binary.dat")).Test().BeNull();
    }

    [Test]
    public async Task AddedOnBothSidesReadsAgainstAnEmptyBase()
    {
        using var fixture = Merge(
            _ => { },
            f => f.Write("added.txt", "shared\nincoming\n"),
            f => f.Write("added.txt", "shared\ncurrent\n"));
        var git = new GitInspector();
        var conflict = await new RepositoryMergeService(git).ReadConflictModelAsync(await Target(git, fixture), "added.txt");

        conflict!.Model.Mode.Test().Be(MergeSourceMode.Exact);
        conflict.Model.ConflictCount.Test().Be(1);
        conflict.Model.Regions.All(region => region.Base.Length == 0).Test().BeTrue();
    }

    [Test]
    public async Task OldGitFallsBackToMarkersOnly()
    {
        using var fixture = Playground();
        var git = new GitInspector(arguments => arguments.Contains("merge-file") ? new GitResult(129, "") : null);

        var conflict = await new RepositoryMergeService(git).ReadConflictModelAsync(await Target(git, fixture), "Orders.cs");

        // The working file's blocks, as Git's merge style wrote them (the last two conflicts share one block).
        conflict!.Model.Mode.Test().Be(MergeSourceMode.MarkersOnly);
        conflict.Model.ConflictCount.Test().Be(2);
    }

    [Test]
    public async Task ResolvingASideStillChecksTheFingerprint()
    {
        using var fixture = Playground();
        var git = new GitInspector();
        var merge = new RepositoryMergeService(git);
        var target = await Target(git, fixture);
        var review = await merge.ReadConflictAsync(target, "Orders.cs", DiffOptions.Default);
        review.Fingerprint.OperationHead.Test().Be(fixture.Git("rev-parse", "topic").Trim());

        await Reject(() => merge.ResolveAsync(target, review with { Fingerprint = review.Fingerprint with { Working = "stale" } }, ConflictSide.Current), "conflict_changed");
        await merge.ResolveAsync(target, review, ConflictSide.Incoming);

        fixture.Git("ls-files", "-u", "--", "Orders.cs").Test().Be("");
        Equal(File.ReadAllText(Path.Combine(fixture.Root, "Orders.cs")), OrdersIncoming).Test().BeTrue();
    }

    [TestCase("rebase", RepositoryOperationKind.Rebase, "REBASE_HEAD", "rebase-merge")]
    [TestCase("cherry-pick", RepositoryOperationKind.CherryPick, "CHERRY_PICK_HEAD", "CHERRY_PICK_HEAD")]
    [TestCase("revert", RepositoryOperationKind.Revert, "REVERT_HEAD", "REVERT_HEAD")]
    public async Task ReadsAndAppliesDuringOperation(string operation, RepositoryOperationKind kind, string head, string marker)
    {
        using var fixture = Operation(operation);
        var git = new GitInspector();
        var merge = new RepositoryMergeService(git);
        var target = await Target(git, fixture);
        var incoming = fixture.Git("rev-parse", head).Trim();

        var conflict = await merge.ReadConflictModelAsync(target, "Orders.cs");

        conflict.Test().NotBeNull();
        conflict!.Operation.Test().Be(kind);
        conflict.Model.Mode.Test().Be(MergeSourceMode.Exact);
        conflict.Fingerprint.OperationHead.Test().Be(incoming);
        conflict.Incoming.CommitId.Test().Be(incoming);
        switch (operation)
        {
            case "cherry-pick":
                conflict.Current.Label.Test().Be("main");
                conflict.Current.CommitId.Test().Be(fixture.Git("rev-parse", "HEAD").Trim());
                conflict.Incoming.Subject.Test().Be(IncomingSubject);
                break;
            case "revert":
                conflict.Current.Label.Test().Be("main");
                conflict.Incoming.Label.Test().Be("Revert of " + incoming[..7]);
                conflict.Incoming.Reference.Test().BeNull();
                break;
        }

        await merge.ApplyAsync(target, conflict, TakeEveryConflict(conflict.Model, MergeSide.Current));

        fixture.Git("ls-files", "-u").Test().Be("");
        Path.Exists(Path.Combine(fixture.Git("rev-parse", "--absolute-git-dir").Trim(), marker)).Test().BeTrue();
    }

    [Test]
    public async Task RebaseLabelsAndResolutionOnlyWrites()
    {
        using var fixture = Operation("rebase");
        var git = new GitInspector();
        var target = await Target(git, fixture);
        target.Branch.Test().BeNull();
        var merge = new RepositoryMergeService(git);

        var conflict = await merge.ReadConflictModelAsync(target, "Orders.cs");

        conflict!.Current.CommitId.Test().Be(fixture.Git("rev-parse", "main").Trim());
        conflict.Current.Label.Test().Be("main");
        conflict.Incoming.CommitId.Test().Be(fixture.Git("rev-parse", "REBASE_HEAD").Trim());
        conflict.Incoming.CommitId.Test().Be(fixture.Git("rev-parse", "topic").Trim());
        conflict.Incoming.Label.Test().Be("topic");
        conflict.Incoming.Reference.Test().Be("topic");
        conflict.Incoming.Subject.Test().Be(IncomingSubject);

        // Writes other than resolving a conflict still wait for the operation to end.
        fixture.Write("notes.txt", "unrelated\n");
        await Reject(() => new RepositoryWriteService(git, git).SaveStashAsync(target, "work in progress"), "operation_in_progress");

        var result = TakeEveryConflict(conflict.Model, MergeSide.Incoming);
        await merge.ApplyAsync(target, conflict, result);

        fixture.Git("ls-files", "-u").Test().Be("");
        Equal(File.ReadAllText(Path.Combine(fixture.Root, "Orders.cs")), result).Test().BeTrue();
        Equal(fixture.Git("cat-file", "-p", ":0:Orders.cs"), result).Test().BeTrue();
        Directory.Exists(Path.Combine(fixture.Git("rev-parse", "--absolute-git-dir").Trim(), "rebase-merge")).Test().BeTrue();
    }

    [Test]
    public async Task RebaseCurrentDescribesHeadWhenALaterCommitConflicts()
    {
        // topic's first commit replays cleanly, so the second one conflicts on top of it rather than on the onto commit.
        using var fixture = Merge(f => f.Write("Orders.cs", OrdersBase), f =>
            {
                f.Write("notes.txt", "replayed first\n");
                Commit(f, "docs: add notes");
                f.Write("Orders.cs", OrdersIncoming);
            },
            f => f.Write("Orders.cs", OrdersCurrent), start: false);
        fixture.Git("switch", "-q", "topic");
        fixture.GitAllowingFailure("-c", "core.hooksPath=", "-c", "core.editor=true", "rebase", "main");
        var head = fixture.Git("rev-parse", "HEAD").Trim();
        var onto = fixture.Git("rev-parse", "main").Trim();
        head.Test().NotBe(onto);
        fixture.Git("rev-parse", "HEAD~1").Trim().Test().Be(onto);
        var git = new GitInspector();

        var conflict = await new RepositoryMergeService(git).ReadConflictModelAsync(await Target(git, fixture), "Orders.cs");

        conflict!.Operation.Test().Be(RepositoryOperationKind.Rebase);
        conflict.Current.CommitId.Test().Be(head);
        conflict.Current.Subject.Test().Be("docs: add notes");
        conflict.Current.Label.Test().Be("main");
        conflict.Current.Reference.Test().BeNull();
        conflict.Incoming.CommitId.Test().Be(fixture.Git("rev-parse", "REBASE_HEAD").Trim());
        conflict.Incoming.Subject.Test().Be(IncomingSubject);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ServiceTakesASideDuringACherryPick(bool detached)
    {
        using var fixture = Merge(f => f.Write("Orders.cs", OrdersBase), f => f.Write("Orders.cs", OrdersIncoming),
            f => f.Write("Orders.cs", OrdersCurrent), start: false);
        if (detached) fixture.Git("switch", "-q", "--detach", "main");
        fixture.GitAllowingFailure("-c", "core.hooksPath=", "-c", "core.editor=true", "cherry-pick", "topic");
        var git = new GitInspector();
        var merge = new RepositoryMergeService(git);
        var target = await Target(git, fixture);
        target.Branch.Test().Be(detached ? null : "refs/heads/main");
        var conflict = await merge.ReadConflictModelAsync(target, "Orders.cs");
        conflict!.Operation.Test().Be(RepositoryOperationKind.CherryPick);

        await Reject(() => merge.ResolveAsync(target, "Orders.cs", conflict.Fingerprint with { Working = "stale" }, ConflictSide.Incoming), "conflict_changed");
        await merge.ResolveAsync(target, "Orders.cs", conflict.Fingerprint, ConflictSide.Incoming);

        fixture.Git("ls-files", "-u").Test().Be("");
        Equal(File.ReadAllText(Path.Combine(fixture.Root, "Orders.cs")), OrdersIncoming).Test().BeTrue();
        Path.Exists(Path.Combine(fixture.Git("rev-parse", "--absolute-git-dir").Trim(), "CHERRY_PICK_HEAD")).Test().BeTrue();
    }

    [Test]
    public async Task RebaseWithoutAnOperationHeadIsUnsupported()
    {
        // An am-based rebase may stop without REBASE_HEAD; with nothing to fingerprint the file is left to other clients.
        using var fixture = Operation("rebase");
        File.Delete(Path.Combine(fixture.Git("rev-parse", "--absolute-git-dir").Trim(), "REBASE_HEAD"));
        var git = new GitInspector();

        var conflict = await new RepositoryMergeService(git).ReadConflictModelAsync(await Target(git, fixture), "Orders.cs");

        conflict.Test().BeNull();
    }

    [Test]
    public async Task AcceptCurrentWorksDuringCherryPick()
    {
        using var fixture = Operation("cherry-pick");
        var git = new GitInspector();
        var target = await Target(git, fixture);
        var conflict = await new RepositoryMergeService(git).ReadConflictModelAsync(target, "Orders.cs");

        await git.ResolveConflictAsync(target, "Orders.cs", conflict!.Fingerprint, ConflictSide.Current, CancellationToken.None);

        fixture.Git("ls-files", "-u").Test().Be("");
        Equal(File.ReadAllText(Path.Combine(fixture.Root, "Orders.cs")), OrdersCurrent).Test().BeTrue();
        Path.Exists(Path.Combine(fixture.Git("rev-parse", "--absolute-git-dir").Trim(), "CHERRY_PICK_HEAD")).Test().BeTrue();
    }

    [TestCase("Merge branch 'topic'\n\n# Conflicts:\n#\tOrders.cs\n", true)]
    [TestCase("; Conflicts:", true)]
    [TestCase("Merge branch 'topic'\n", null)]
    [TestCase("Conflicts:\n", null)]
    [TestCase("a Conflicts:\n", null)]
    [TestCase(null, null)]
    public void ConflictsHintIsReadWithAnyCommentString(string? message, bool? expected) =>
        OperationMessages.HadConflicts(message).Test().Be(expected);

    [TestCase("topic", true)]
    [TestCase("feature/\u00FC", true)]
    [TestCase("fe\u202Eature", false)]
    [TestCase("a\u200Bb", false)]
    [TestCase("a\u2028b", false)]
    [TestCase("a\uFFFDb", false)]
    [TestCase("a\uD800b", false)]
    [TestCase("a\tb", false)]
    [TestCase("a\u0085b", false)]
    [TestCase("a\u007Fb", false)]
    public void OnlyDisplaySafeNamesAreShown(string name, bool expected) => OperationMessages.IsDisplaySafe(name).Test().Be(expected);

    [Test]
    public Task CherryPickConflictIsRememberedAcrossSessions() => ConflictIsRememberedAcrossSessions("cherry-pick", RepositoryOperationKind.CherryPick);

    [Test]
    public Task RebaseConflictIsRememberedAcrossSessions() => ConflictIsRememberedAcrossSessions("rebase", RepositoryOperationKind.Rebase);

    private static async Task ConflictIsRememberedAcrossSessions(string operation, RepositoryOperationKind kind)
    {
        using var fixture = Operation(operation);
        // Resolved outside Treesi; a new inspector stands for a new session that never saw the conflict.
        fixture.Git("add", "--", "Orders.cs");

        var state = (await new GitInspector().InspectAsync(fixture.Root)).Operation;

        state.Kind.Test().Be(kind);
        state.ConflictCount.Test().Be(0);
        state.HadConflicts.Test().Be(true);
    }

    [Test]
    public async Task MergeLabelsWithFormatCharactersFallBackToTheShortId()
    {
        using var fixture = Playground();
        var path = Path.Combine(fixture.Git("rev-parse", "--absolute-git-dir").Trim(), "MERGE_MSG");
        var message = File.ReadAllBytes(path);
        var rest = message[Array.IndexOf(message, (byte)'\n')..];
        var shortId = fixture.Git("rev-parse", "--short", "topic").Trim();
        byte[][] names = [Encoding.UTF8.GetBytes("to\u202Epic"), [(byte)'t', (byte)'o', 0xC3, 0x28, (byte)'p', (byte)'i', (byte)'c']];
        foreach (var name in names)
        {
            File.WriteAllBytes(path, [.. "Merge branch '"u8, .. name, .. "'"u8, .. rest]);
            // A new inspector each time, so no side details are kept from the previous read.
            var git = new GitInspector();

            var conflict = await new RepositoryMergeService(git).ReadConflictModelAsync(await Target(git, fixture), "Orders.cs");

            conflict!.Incoming.Label.Test().Be(shortId);
            conflict.Incoming.Reference.Test().BeNull();
        }
    }

    [Test]
    public async Task ReftableCherryPickIsDetected()
    {
        using var fixture = Merge(f => f.Write("Orders.cs", OrdersBase), f => f.Write("Orders.cs", OrdersIncoming),
            f => f.Write("Orders.cs", OrdersCurrent), start: false, refFormat: "reftable");
        fixture.GitAllowingFailure("-c", "core.hooksPath=", "-c", "core.editor=true", "cherry-pick", "topic");
        // The pick's head lives in the ref store rather than in a file beside the index.
        var gitDirectory = fixture.Git("rev-parse", "--absolute-git-dir").Trim();
        Directory.Exists(Path.Combine(gitDirectory, "reftable")).Test().BeTrue();
        File.Exists(Path.Combine(gitDirectory, "CHERRY_PICK_HEAD")).Test().BeFalse();
        var git = new GitInspector();

        (await git.InspectAsync(fixture.Root)).Operation.Kind.Test().Be(RepositoryOperationKind.CherryPick);
        var target = await Target(git, fixture);
        var conflict = await new RepositoryMergeService(git).ReadConflictModelAsync(target, "Orders.cs");
        conflict.Test().NotBeNull();
        conflict!.Operation.Test().Be(RepositoryOperationKind.CherryPick);
        conflict.Fingerprint.OperationHead.Test().Be(fixture.Git("rev-parse", "CHERRY_PICK_HEAD").Trim());

        fixture.Write("notes.txt", "unrelated\n");
        await Reject(() => new RepositoryWriteService(git, git).SaveStashAsync(target, "work in progress"), "operation_in_progress");
    }

    [Test]
    public async Task ReftableBranchesNamedLikeOperationHeadsAreNotOperations()
    {
        using var fixture = new GitFixture(refFormat: "reftable");
        // Ordinary refs that only share a name with an operation head: Git's name lookup would find them.
        fixture.Git("branch", "CHERRY_PICK_HEAD");
        fixture.Git("branch", "REVERT_HEAD");
        fixture.Git("tag", "REBASE_HEAD");
        var git = new GitInspector();

        (await git.InspectAsync(fixture.Root)).Operation.Kind.Test().Be(RepositoryOperationKind.None);
        (await git.ReadOperationAsync(fixture.Root)).Kind.Test().Be(RepositoryOperationKind.None);
        fixture.Write("sample.txt", "first\nchanged\nlast\n");
        await new RepositoryWriteService(git, git).SaveStashAsync(await Target(git, fixture), "work in progress");
        fixture.Git("stash", "list").Test().Contain("work in progress");
    }

    [Test]
    public async Task ReftableRebaseHeadIsReadOnlyFromItsOwnRef()
    {
        using var fixture = Merge(f => f.Write("Orders.cs", OrdersBase), f => f.Write("Orders.cs", OrdersIncoming),
            f => f.Write("Orders.cs", OrdersCurrent), start: false, refFormat: "reftable");
        fixture.Git("switch", "-q", "topic");
        fixture.GitAllowingFailure("-c", "core.hooksPath=", "-c", "core.editor=true", "rebase", "main");
        // As an am-based rebase may stop: no REBASE_HEAD, but a tag of that name that must not stand in for it.
        fixture.Git("update-ref", "-d", "REBASE_HEAD");
        fixture.Git("tag", "REBASE_HEAD", "main");
        var git = new GitInspector();

        var conflict = await new RepositoryMergeService(git).ReadConflictModelAsync(await Target(git, fixture), "Orders.cs");

        conflict.Test().BeNull();
    }

    [Test]
    public async Task ReftableRevertIsDetected()
    {
        using var fixture = new GitFixture(refFormat: "reftable");
        fixture.Write("Orders.cs", OrdersBase);
        Commit(fixture, "chore: create the base");
        fixture.Write("Orders.cs", OrdersIncoming);
        Commit(fixture, IncomingSubject);
        fixture.Write("Orders.cs", OrdersIncoming.Replace("_discount = 0.10m", "_discount = 0.15m", StringComparison.Ordinal));
        Commit(fixture, "fix: raise the discount");
        fixture.GitAllowingFailure("-c", "core.hooksPath=", "-c", "core.editor=true", "revert", "--no-edit", "HEAD~1");
        var gitDirectory = fixture.Git("rev-parse", "--absolute-git-dir").Trim();
        File.Exists(Path.Combine(gitDirectory, "REVERT_HEAD")).Test().BeFalse();
        var calls = new List<string[]>();
        var git = new GitInspector(arguments => { lock (calls) calls.Add([.. arguments]); return null; });

        (await git.InspectAsync(fixture.Root)).Operation.Kind.Test().Be(RepositoryOperationKind.Revert);
        var target = await Target(git, fixture);
        lock (calls) calls.Clear();
        var fingerprint = await new RepositoryMergeService(git).ReadConflictFingerprintAsync(target, "Orders.cs");

        fingerprint!.OperationHead.Test().Be(fixture.Git("rev-parse", "REVERT_HEAD").Trim());
        // The kind asks about both operation heads each time it is read; the revert's commit is then read with one call.
        lock (calls)
        {
            calls.Count(call => call.Contains("show-ref") && call.Contains("--hash")).Test().Be(1);
            calls.Count(call => call.Contains("show-ref") && call.Contains("--quiet") && call.Contains("REVERT_HEAD"))
                .Test().Be(calls.Count(call => call.Contains("show-ref") && call.Contains("--quiet") && call.Contains("CHERRY_PICK_HEAD")));
        }
        fixture.Write("notes.txt", "unrelated\n");
        await Reject(() => new RepositoryWriteService(git, git).SaveStashAsync(target, "work in progress"), "operation_in_progress");
    }

    [Test]
    public async Task MergeMessageBeyond64KiBFallsBackToSession()
    {
        using var fixture = Playground();
        var path = Path.Combine(fixture.Git("rev-parse", "--absolute-git-dir").Trim(), "MERGE_MSG");
        fixture.Git("add", "--", "Orders.cs");
        var filler = string.Concat(Enumerable.Repeat("# a long note that pushes the hint further away\n", 1500));

        // Within the part that is read, the message still tells that the merge stopped on conflicts.
        File.WriteAllText(path, "Merge branch 'topic'\n\n# Conflicts:\n#\tOrders.cs\n" + filler);
        (await new GitInspector().InspectAsync(fixture.Root)).Operation.HadConflicts.Test().Be(true);

        // Past it, the message cannot tell, so the session's own memory decides.
        File.WriteAllText(path, "Merge branch 'topic'\n\n" + filler + "# Conflicts:\n#\tOrders.cs\n");
        (filler.Length > 64 * 1024).Test().BeTrue();
        (await new GitInspector().InspectAsync(fixture.Root)).Operation.HadConflicts.Test().BeNull();
    }

    [Test]
    public async Task MergeMessageLinkIsRefused()
    {
        using var fixture = Playground();
        var gitDirectory = fixture.Git("rev-parse", "--absolute-git-dir").Trim();
        var path = Path.Combine(gitDirectory, "MERGE_MSG");
        var elsewhere = Path.Combine(fixture.Root, "message.txt");
        File.Copy(path, elsewhere);
        File.Delete(path);
        try { File.CreateSymbolicLink(path, elsewhere); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Assert.Ignore("Symbolic links are unavailable here."); }
        var git = new GitInspector();

        // Neither the label nor the conflicts hint is read through the link.
        var conflict = await new RepositoryMergeService(git).ReadConflictModelAsync(await Target(git, fixture), "Orders.cs");
        conflict!.Incoming.Label.Test().Be(fixture.Git("rev-parse", "--short", "topic").Trim());
        conflict.Incoming.Reference.Test().BeNull();
        fixture.Git("add", "--", "Orders.cs");
        (await git.InspectAsync(fixture.Root)).Operation.HadConflicts.Test().BeNull();
    }

    [Test]
    public async Task MergeHeadLinkIsRefused()
    {
        using var fixture = Playground();
        LinkOperationFile(fixture, "MERGE_HEAD");
        var git = new GitInspector();

        // The head is not read through the link, even though the commit it names is the right one.
        await Reject(async () => await new RepositoryMergeService(git).ReadConflictModelAsync(await Target(git, fixture), "Orders.cs"), "unsupported_merge");
    }

    [TestCase("cherry-pick", "CHERRY_PICK_HEAD")]
    [TestCase("revert", "REVERT_HEAD")]
    public async Task PickHeadLinkIsRefused(string operation, string head)
    {
        using var fixture = Operation(operation);
        LinkOperationFile(fixture, head);
        var git = new GitInspector();

        // Without a head it may read, the pick names no incoming commit, so its conflict is not opened.
        (await new RepositoryMergeService(git).ReadConflictModelAsync(await Target(git, fixture), "Orders.cs")).Test().BeNull();
    }

    // Replaces a file in the Git directory with a link to a copy of it in the working tree.
    private static void LinkOperationFile(GitFixture fixture, string name)
    {
        var path = Path.Combine(fixture.Git("rev-parse", "--absolute-git-dir").Trim(), name);
        var elsewhere = Path.Combine(fixture.Root, name + ".txt");
        File.Copy(path, elsewhere);
        File.Delete(path);
        try { File.CreateSymbolicLink(path, elsewhere); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Assert.Ignore("Symbolic links are unavailable here."); }
    }

    [Test]
    public async Task MergeMessageCutMidCharacterIsDisplaySafe()
    {
        using var fixture = Playground();
        var path = Path.Combine(fixture.Git("rev-parse", "--absolute-git-dir").Trim(), "MERGE_MSG");
        // Only the first 1,024 bytes of the line are read, and the last of them is the first byte of a two-byte character.
        var prefix = "Merge branch '";
        var name = new string('a', 1023 - prefix.Length) + "éé'";
        var bytes = Encoding.UTF8.GetBytes(prefix + name + "\n\n# Conflicts:\n#\tOrders.cs\n");
        (bytes[1023] == 0xC3).Test().BeTrue();
        File.WriteAllBytes(path, bytes);
        var git = new GitInspector();

        var conflict = await new RepositoryMergeService(git).ReadConflictModelAsync(await Target(git, fixture), "Orders.cs");

        conflict!.Incoming.Label.Test().Be(fixture.Git("rev-parse", "--short", "topic").Trim());
        OperationMessages.IsDisplaySafe(conflict.Incoming.Label).Test().BeTrue();
        conflict.Incoming.Reference.Test().BeNull();
    }

    [Test]
    public async Task CurrentBranchWithFormatCharactersFallsBackToTheShortId()
    {
        using var fixture = Merge(f => f.Write("Orders.cs", OrdersBase), f => f.Write("Orders.cs", OrdersIncoming),
            f => f.Write("Orders.cs", OrdersCurrent), start: false);
        fixture.Git("branch", "-m", "main", "ma‮in");
        fixture.GitAllowingFailure("-c", "core.hooksPath=", "merge", "topic");
        var git = new GitInspector();

        var conflict = await new RepositoryMergeService(git).ReadConflictModelAsync(await Target(git, fixture), "Orders.cs");

        conflict!.Current.Label.Test().Be(fixture.Git("rev-parse", "--short", "HEAD").Trim());
        conflict.Current.Reference.Test().BeNull();
    }

    [Test]
    public async Task CurrentBranchThatIsNotUtf8FallsBackToTheShortId()
    {
        using var fixture = Playground();
        // Only the branch name the label is read from comes back as bytes that are not UTF-8. The write scope's own check of
        // the branch runs first and is left alone.
        var reads = -1;
        var git = new GitInspector(arguments => arguments.Contains("symbolic-ref") && reads >= 0 && Interlocked.Increment(ref reads) > 1
            ? GitResult.FromBytes(0, [.. "refs/heads/ma"u8, 0xFF, .. "in\n"u8]) : null);
        var target = await Target(git, fixture);
        reads = 0;

        var conflict = await new RepositoryMergeService(git).ReadConflictModelAsync(target, "Orders.cs");

        reads.Test().Be(2);
        conflict!.Current.Label.Test().Be(fixture.Git("rev-parse", "--short", "HEAD").Trim());
        conflict.Current.Reference.Test().BeNull();
        conflict.Model.ConflictCount.Test().Be(3);
    }

    [Test]
    public async Task ANonUtf8BranchCanOpenAConflict()
    {
        using var fixture = Playground();
        var git = new GitInspector(NonUtf8Branch(fixture, () => LatinBranch));
        var target = await Target(git, fixture);

        var conflict = await new RepositoryMergeService(git).ReadConflictModelAsync(target, "Orders.cs");

        // The worktree keeps its branch: it does not read as detached, which a branch check would tell apart.
        target.Branch.Test().NotBeNull();
        conflict!.Model.ConflictCount.Test().Be(3);
        conflict.Current.Label.Test().Be(fixture.Git("rev-parse", "--short", "HEAD").Trim());
        conflict.Current.Reference.Test().BeNull();
    }

    [Test]
    public async Task ANonUtf8BranchCanBeCounted()
    {
        using var fixture = Playground();
        var git = new GitInspector(NonUtf8Branch(fixture, () => LatinBranch));
        var target = await Target(git, fixture);

        var tallies = await new RepositoryMergeService(git).CountConflictsAsync(target, ["Orders.cs"]);

        tallies.Single().Conflicts.Test().Be(3);
    }

    [Test]
    public async Task ANonUtf8BranchAllowsApply()
    {
        using var fixture = Playground();
        var git = new GitInspector(NonUtf8Branch(fixture, () => LatinBranch));
        var target = await Target(git, fixture);
        var conflict = await git.ReadConflictModelAsync(target, "Orders.cs", CancellationToken.None);

        await git.ApplyResolutionAsync(target, conflict!, OrdersCurrent, CancellationToken.None);

        Equal(File.ReadAllText(Path.Combine(fixture.Root, "Orders.cs")), OrdersCurrent).Test().BeTrue();
        Equal(fixture.Git("cat-file", "-p", ":0:Orders.cs"), OrdersCurrent).Test().BeTrue();
    }

    [Test]
    public async Task ANonUtf8BranchIsRefusedBeforeTracking()
    {
        using var fixture = new GitFixture();
        using var server = new GitFixture();
        var address = Path.Combine(server.Root, "upstream.git").Replace('\\', '/');
        server.Git("init", "--bare", "--initial-branch=main", address);
        fixture.Git("remote", "add", "origin", address);
        fixture.Git("push", "-q", address, "main");
        // Newer Git versions record the pushed ref under refs/remotes/origin, so compare instead of expecting none.
        var remoteRefsBefore = fixture.Git("for-each-ref", "refs/remotes/");
        var calls = new List<string>();
        var branch = NonUtf8Branch(fixture, () => LatinBranch);
        var git = new GitInspector(allowLocalSyncForTests: true, arguments => { lock (calls) calls.Add(string.Join(' ', arguments)); return branch(arguments); });
        var target = await Target(git, fixture);
        var remote = (await git.ReadRemotesAsync(target, CancellationToken.None)).Remotes.Single();
        remote.CanTrack.Test().BeTrue();

        // Git cannot set an upstream for a name it was not given, so nothing is fetched for it either.
        await Reject(() => git.TrackBranchAsync(target, remote, "main", null, CancellationToken.None), "tracking_unavailable");
        calls.Any(call => call.Contains("fetch", StringComparison.Ordinal)).Test().BeFalse();
        fixture.Git("for-each-ref", "refs/remotes/").Test().Be(remoteRefsBefore);
    }

    [Test]
    public async Task AMovedHeadStillRefusesTheWrite()
    {
        using var fixture = Playground();
        var name = LatinBranch;
        var git = new GitInspector(NonUtf8Branch(fixture, () => name));
        var target = await Target(git, fixture);
        var conflict = await git.ReadConflictModelAsync(target, "Orders.cs", CancellationToken.None);
        var before = fixture.Git("ls-files", "-s", "--", "Orders.cs");

        // HEAD moves to another branch at the same commit whose name differs only in a byte that is not UTF-8, so the two
        // names read the same once decoded with replacement characters.
        name = [.. "refs/heads/ma"u8, 0xFE, .. "in"u8];

        await Reject(() => git.ApplyResolutionAsync(target, conflict!, OrdersCurrent, CancellationToken.None), "repository_changed");
        await Reject(() => new RepositoryMergeService(git).CountConflictsAsync(target, ["Orders.cs"]), "repository_changed");
        Equal(File.ReadAllText(Path.Combine(fixture.Root, "Orders.cs")), OrdersCurrent).Test().BeFalse();
        fixture.Git("ls-files", "-s", "--", "Orders.cs").Test().Be(before);
    }

    [TestCase(null)]
    [TestCase("reftable")]
    public async Task MergeWritesStillWaitForAnotherOperationsHead(string? refFormat)
    {
        using var fixture = Merge(f => f.Write("Orders.cs", OrdersBase), f => f.Write("Orders.cs", OrdersIncoming),
            f => f.Write("Orders.cs", OrdersCurrent), refFormat: refFormat);
        // A cherry-pick's head beside the merge's: Treesi's merge flow may ignore MERGE_HEAD, never the other one.
        fixture.Git("update-ref", "CHERRY_PICK_HEAD", "topic");
        var git = new GitInspector();
        var target = await Target(git, fixture);

        await Reject(() => git.ReadMergeAsync(target, CancellationToken.None), "operation_in_progress");
    }

    // The playground's commits, stopped in a conflict by a terminal rebase of topic onto main, a cherry-pick of topic onto
    // main, or a revert of the incoming change after a later commit edited the same lines.
    private static GitFixture Operation(string operation)
    {
        if (operation != "revert")
        {
            var fixture = Merge(f => f.Write("Orders.cs", OrdersBase), f => f.Write("Orders.cs", OrdersIncoming),
                f => f.Write("Orders.cs", OrdersCurrent), f => { }, mergeStyle: null, start: false);
            if (operation == "rebase")
            {
                fixture.Git("switch", "-q", "topic");
                fixture.GitAllowingFailure("-c", "core.hooksPath=", "-c", "core.editor=true", "rebase", "main");
            }
            else fixture.GitAllowingFailure("-c", "core.hooksPath=", "-c", "core.editor=true", "cherry-pick", "topic");
            fixture.Git("ls-files", "-u", "--", "Orders.cs").Test().NotBeNullOrEmpty();
            return fixture;
        }

        var reverting = new GitFixture();
        reverting.Write("Orders.cs", OrdersBase);
        Commit(reverting, "chore: create the base");
        reverting.Write("Orders.cs", OrdersIncoming);
        Commit(reverting, IncomingSubject);
        reverting.Write("Orders.cs", OrdersIncoming
            .Replace("_discount = 0.10m", "_discount = 0.15m", StringComparison.Ordinal)
            .Replace("sum += line * (1 - _discount);", "sum += line * (1 - _discount) - 0.01m;", StringComparison.Ordinal));
        Commit(reverting, "fix: raise the discount");
        reverting.GitAllowingFailure("-c", "core.hooksPath=", "-c", "core.editor=true", "revert", "--no-edit", "HEAD~1");
        reverting.Git("ls-files", "-u", "--", "Orders.cs").Test().NotBeNullOrEmpty();
        return reverting;
    }

    private static GitFixture Playground(bool crlf = false)
    {
        string Text(string text) => crlf ? text.Replace("\n", "\r\n", StringComparison.Ordinal) : text;
        return Merge(f => f.Write("Orders.cs", Text(OrdersBase)), f => f.Write("Orders.cs", Text(OrdersIncoming)),
            f => f.Write("Orders.cs", Text(OrdersCurrent)), crlf ? f => f.Git("config", "core.autocrlf", "true") : null);
    }

    // A base commit on main, the incoming commit on topic and the current commit on main, then a terminal `git merge topic`.
    private static GitFixture Merge(Action<GitFixture> baseFiles, Action<GitFixture> incoming, Action<GitFixture> current,
        Action<GitFixture>? configure = null, string? mergeStyle = null, bool start = true, string? refFormat = null)
    {
        var fixture = new GitFixture(refFormat: refFormat);
        configure?.Invoke(fixture);
        baseFiles(fixture);
        Commit(fixture, "chore: create the base");
        fixture.Git("switch", "-q", "-c", "topic");
        incoming(fixture);
        Commit(fixture, IncomingSubject);
        fixture.Git("switch", "-q", "main");
        current(fixture);
        Commit(fixture, "fix: use the regional tax rate");
        if (!start) return fixture;
        if (mergeStyle is null) fixture.GitAllowingFailure("-c", "core.hooksPath=", "merge", "topic");
        else fixture.GitAllowingFailure("-c", "core.hooksPath=", "-c", "merge.conflictStyle=" + mergeStyle, "merge", "topic");
        return fixture;
    }

    private static void Commit(GitFixture fixture, string message)
    {
        fixture.Git("add", "-A");
        fixture.Git("-c", "commit.gpgSign=false", "-c", "core.hooksPath=", "commit", "-q", "--allow-empty", "-m", message);
    }

    // Records the executable bit in the index whatever core.filemode is, and on the file system where it exists.
    private static void WriteTool(GitFixture fixture, string text, bool executable)
    {
        fixture.Write("tool.sh", text);
        var path = Path.Combine(fixture.Root, "tool.sh");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, executable ? File.GetUnixFileMode(path) | UnixFileMode.UserExecute : File.GetUnixFileMode(path) & ~UnixFileMode.UserExecute);
        fixture.Git("add", executable ? "--chmod=+x" : "--chmod=-x", "--", "tool.sh");
    }

    private static void WriteBytes(GitFixture fixture, string name, byte[] bytes) => File.WriteAllBytes(Path.Combine(fixture.Root, name), bytes);

    private static void WriteBytes(GitFixture fixture, string name, string text) => WriteBytes(fixture, name, Encoding.UTF8.GetBytes(text));

    private static string TakeEveryConflict(MergeModel model, MergeSide side)
    {
        var session = MergeSession.Start(model);
        for (var index = 0; index < model.Regions.Count; index++)
            if (model.Regions[index].Kind == MergeRegionKind.Conflict)
                session = session.Take(index, side).Discard(index, side == MergeSide.Current ? MergeSide.Incoming : MergeSide.Current);
        session.IsComplete.Test().BeTrue();
        return session.Result;
    }

    // Newline-exact: FluentOperations' string equality ignores line-break style.
    private static bool Equal(string actual, string expected) => string.Equals(actual, expected, StringComparison.Ordinal);

    private static async Task<RepositoryWriteTarget> Target(GitInspector git, GitFixture fixture)
    {
        var worktree = (await git.CatalogAsync(fixture.Root)).Targets.Single(item => item.WorktreeRoot is not null);
        return new(worktree.WorktreeRoot!, worktree.Branch, worktree.CommitId);
    }

    // A branch name in Latin-1 (`maÿin`), as Git keeps a name created where names are not UTF-8.
    private static readonly byte[] LatinBranch = [.. "refs/heads/ma"u8, 0xFF, .. "in"u8];

    // Windows cannot create a branch whose name is not UTF-8, so every read that names the checked-out branch `main` answers
    // with Git's real output, the name swapped for these bytes.
    private static Func<IReadOnlyList<string>, GitResult?> NonUtf8Branch(GitFixture fixture, Func<byte[]> name) => arguments =>
    {
        if (!arguments.Contains("symbolic-ref") && !arguments.Contains("--symbolic-full-name") && !arguments.Contains("worktree") &&
            !arguments.Contains("for-each-ref")) return null;
        var output = Encoding.UTF8.GetBytes(fixture.Git([.. arguments]));
        var main = "refs/heads/main"u8.ToArray();
        var swapped = new List<byte>(output.Length);
        for (var index = 0; index < output.Length;)
        {
            if (output.AsSpan(index).StartsWith(main)) { swapped.AddRange(name()); index += main.Length; }
            else swapped.Add(output[index++]);
        }
        return GitResult.FromBytes(0, [.. swapped]);
    };

    private static async Task Reject(Func<Task> action, string code, string? message = null)
    {
        InspectionException? actual = null;
        try { await action(); }
        catch (InspectionException exception) { actual = exception; }
        actual?.Code.Test().Be(code);
        actual.Test().NotBeNull();
        if (message is not null) actual!.Message.Test().Be(message);
    }

    private sealed class NoConflictModels : IRepositoryReader
    {
        public Task<RepositorySnapshot> InspectAsync(string path, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<FileDiff> DiffAsync(string repository, string path, Comparison comparison, CancellationToken cancellationToken = default, DiffOptions? options = null) =>
            throw new NotSupportedException();
    }

    private sealed class ApplyRecorder : IRepositoryMerge
    {
        public List<string> Results { get; } = [];
        public Task ApplyResolutionAsync(RepositoryWriteTarget target, ConflictModel model, string result, CancellationToken token)
        {
            Results.Add(result);
            return Task.CompletedTask;
        }

        public Task<MergeDraft?> ReadMergeAsync(RepositoryWriteTarget target, CancellationToken token) => throw new NotSupportedException();
        public Task StartMergeAsync(RepositoryWriteTarget target, MergeSource source, CancellationToken token) => throw new NotSupportedException();
        public Task<ConflictReview> ReadConflictAsync(RepositoryWriteTarget target, string path, DiffOptions options, CancellationToken token) => throw new NotSupportedException();
        public Task<ConflictModel?> ReadConflictModelAsync(RepositoryWriteTarget target, string path, CancellationToken token) => throw new NotSupportedException();
        public Task ResolveConflictAsync(RepositoryWriteTarget target, string path, ConflictFingerprint fingerprint, ConflictSide side, CancellationToken token) => throw new NotSupportedException();
        public Task CommitMergeAsync(RepositoryWriteTarget target, MergeDraft draft, CancellationToken token) => throw new NotSupportedException();
        public Task AbortMergeAsync(RepositoryWriteTarget target, MergeDraft draft, CancellationToken token) => throw new NotSupportedException();
    }
}
