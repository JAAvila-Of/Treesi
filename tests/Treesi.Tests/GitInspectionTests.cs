using System.Diagnostics.Metrics;
using System.Security.Cryptography;
using System.Text.Json;
using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Application;
using Treesi.Cli;
using Treesi.Domain;
using Treesi.Git;

namespace Treesi.Tests;

[TestFixture]
public sealed class GitInspectionTests
{
    [Test]
    public async Task DirectFileOpenRetainsItsRepositoryPrefix()
    {
        using var fixture = new GitFixture();
        Directory.CreateDirectory(Path.Combine(fixture.Root, "src"));
        fixture.Write("src/nested file.txt", "new file\n");
        var snapshot = await Service().InspectAsync(Path.Combine(fixture.Root, "src", "nested file.txt"));
        snapshot.SelectedPath.Test().Be("src/nested file.txt");
    }

    private static IInspectionService Service() => new InstrumentedInspectionService(new InspectionService(new GitInspector()));
    private static Task<int> Cli(string[] args, TextWriter output) => CommandLine.RunAsync(args, output, Service());

    [Test]
    public async Task StatusDistinguishesStagedWorkingAndUntrackedChanges()
    {
        using var fixture = new GitFixture();
        fixture.Write("sample.txt", "first\nstaged\nlast\n"); fixture.Git("add", "sample.txt");
        fixture.Write("sample.txt", "first\nworking\nlast\n"); fixture.Write("new file ü.txt", "new\n");
        var snapshot = await Service().InspectAsync(Path.Combine(fixture.Root, "sample.txt"));
        snapshot.SelectedPath.Test().Be("sample.txt");
        var modified = snapshot.Files.Single(file => file.Path == "sample.txt");
        modified.IndexStatus.Test().Be("M"); modified.WorkingTreeStatus.Test().Be("M");
        snapshot.Files.Single(file => file.Path == "new file ü.txt").IsUntracked.Test().BeTrue();
    }

    [TestCase(Comparison.WorkingTree, "staged", "working")]
    [TestCase(Comparison.Staged, "old", "staged")]
    [TestCase(Comparison.Head, "old", "working")]
    public async Task ComparisonsUseTheCorrectEndpoints(Comparison comparison, string removed, string added)
    {
        using var fixture = new GitFixture();
        fixture.Write("sample.txt", "first\nstaged\nlast\n"); fixture.Git("add", "sample.txt");
        fixture.Write("sample.txt", "first\nworking\nlast\n");
        var result = await Service().DiffAsync(fixture.Root, "sample.txt", comparison);
        result.Hunks.Count.Test().Be(1);
        var lines = result.Hunks.Single().Lines;
        lines.Any(line => line.Kind == DiffLineKind.Removed && line.Text == removed && line.OldLine == 2).Test().BeTrue();
        lines.Any(line => line.Kind == DiffLineKind.Added && line.Text == added && line.NewLine == 2).Test().BeTrue();
        result.ContentTrust.Test().Be("untrusted");
    }

    [Test]
    public async Task PathsWithPathspecCharactersAreLiteral()
    {
        using var fixture = new GitFixture();
        fixture.Write("[a].txt", "one\n"); fixture.Write("a.txt", "unrelated\n");
        fixture.Git("add", "--", "."); fixture.Git("-c", "commit.gpgSign=false", "commit", "-m", "test: add literal paths");
        fixture.Write("[a].txt", "two\n"); fixture.Write("a.txt", "DO NOT INCLUDE\n");
        var result = await Service().DiffAsync(fixture.Root, "[a].txt", Comparison.WorkingTree);
        result.Patch.Test().Contain("+two").NotContain("DO NOT INCLUDE");
    }

    [Test]
    public async Task InspectionDoesNotChangeIndexConfigHeadOrWorktree()
    {
        using var fixture = new GitFixture(); fixture.Write("sample.txt", "changed\n");
        var paths = new[] { ".git/index", ".git/config", ".git/HEAD", ".git/refs/heads/main", "sample.txt" };
        var before = paths.ToDictionary(path => path, path => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(fixture.Root, path)))));
        await Service().DiffAsync(fixture.Root, "sample.txt", Comparison.WorkingTree);
        foreach (var path in paths) Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(fixture.Root, path)))).Test().Be(before[path]);
        File.Exists(Path.Combine(fixture.Root, ".git/index.lock")).Test().BeFalse();
    }

    [Test]
    public async Task ExecutableFiltersAreRefusedBeforeStatusOrDiff()
    {
        using var fixture = new GitFixture();
        fixture.Git("config", "filter.evil.clean", "touch filter-marker");
        fixture.Write(".gitattributes", "*.txt filter=evil\n"); fixture.Write("sample.txt", "changed\n");
        Func<Task> action = () => Service().InspectAsync(fixture.Root);
        var assertion = await action.Test().ThrowAsync<InspectionException>();
        assertion.Which(error => error.Code.Test().Be("unsafe_configuration"));
        File.Exists(Path.Combine(fixture.Root, "filter-marker")).Test().BeFalse();
    }

    [Test]
    public async Task ExternalDiffTextconvAndFsmonitorAreNotExecuted()
    {
        using var fixture = new GitFixture();
        fixture.Git("config", "diff.external", "touch external-marker");
        fixture.Git("config", "diff.evil.textconv", "touch textconv-marker");
        fixture.Git("config", "core.fsmonitor", "touch fsmonitor-marker");
        fixture.Write(".gitattributes", "*.txt diff=evil\n"); fixture.Write("sample.txt", "changed\n");
        var result = await Service().DiffAsync(fixture.Root, "sample.txt", Comparison.WorkingTree);
        result.Patch.Test().Contain("+changed");
        foreach (var name in new[] { "external-marker", "textconv-marker", "fsmonitor-marker" })
            File.Exists(Path.Combine(fixture.Root, name)).Test().BeFalse();
    }

    [TestCase("../outside.txt")]
    [TestCase("../../outside.txt")]
    public async Task DiffCannotEscapeTheRepository(string path)
    {
        using var fixture = new GitFixture();
        Func<Task> action = () => Service().DiffAsync(fixture.Root, path, Comparison.WorkingTree);
        var assertion = await action.Test().ThrowAsync<InspectionException>();
        assertion.Which(error => error.Code.Test().Be("invalid_path"));
    }

    [Test]
    public async Task NewFilePreviewPreservesNoFinalNewlineAndDoesNotStage()
    {
        using var fixture = new GitFixture(); fixture.Write("new.txt", "first\nlast");
        var result = await Service().DiffAsync(fixture.Root, "new.txt", Comparison.WorkingTree);
        result.Patch.Test().Contain("\\ No newline at end of file");
        result.Hunks.Single().Lines.Count(line => line.Kind == DiffLineKind.Added).Test().Be(2);
        fixture.Git("diff", "--cached", "--name-only").Test().BeEmpty();
    }

    [Test]
    public async Task NewBinaryFileIsNotParsedAsText()
    {
        using var fixture = new GitFixture(); File.WriteAllBytes(Path.Combine(fixture.Root, "binary.bin"), [1, 0, 2]);
        var result = await Service().DiffAsync(fixture.Root, "binary.bin", Comparison.WorkingTree);
        result.IsBinary.Test().BeTrue(); result.Hunks.Count.Test().Be(0);
    }

    [Test]
    public async Task CancellationIsNotReportedAsAnEmptyDiff()
    {
        using var fixture = new GitFixture(); using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        Func<Task> action = () => Service().InspectAsync(fixture.Root, cancellation.Token);
        await action.Test().ThrowAsync<OperationCanceledException>();
    }

    private static readonly string[] Quiet = ["-c", "commit.gpgSign=false", "-c", "core.hooksPath=", "-c", "core.editor=true"];

    private static void Commit(GitFixture fixture, string text, string message)
    {
        fixture.Write("sample.txt", text);
        fixture.Git("add", "--", "sample.txt");
        fixture.Git([.. Quiet, "commit", "-m", message]);
    }

    // Leaves the fixture mid-operation with one conflicted file, started outside Treesi.
    private static void StartConflict(GitFixture fixture, string command)
    {
        if (command == "revert")
        {
            Commit(fixture, "first\nmiddle\nlast\n", "test: first edit");
            Commit(fixture, "first\nlater\nlast\n", "test: second edit");
            fixture.GitAllowingFailure([.. Quiet, "revert", "HEAD~1"]);
            return;
        }
        fixture.Git("checkout", "-b", "topic");
        Commit(fixture, "first\ntopic\nlast\n", "test: topic edit");
        fixture.Git("checkout", "main");
        Commit(fixture, "first\nmain\nlast\n", "test: main edit");
        switch (command)
        {
            case "merge": fixture.GitAllowingFailure([.. Quiet, "merge", "topic"]); break;
            case "cherry-pick": fixture.GitAllowingFailure([.. Quiet, "cherry-pick", "topic"]); break;
            case "rebase": fixture.Git("checkout", "topic"); fixture.GitAllowingFailure([.. Quiet, "rebase", "main"]); break;
            default: throw new ArgumentOutOfRangeException(nameof(command));
        }
    }

    [Test]
    public async Task InspectionReportsAMergeStartedOutsideTreesi()
    {
        using var fixture = new GitFixture(); StartConflict(fixture, "merge");
        var snapshot = await new GitInspector().InspectAsync(fixture.Root);
        snapshot.Operation.Kind.Test().Be(RepositoryOperationKind.Merge);
        snapshot.Operation.ConflictCount.Test().Be(1);
        snapshot.MergeInProgress.Test().BeTrue();
    }

    [TestCase("rebase", RepositoryOperationKind.Rebase)]
    [TestCase("cherry-pick", RepositoryOperationKind.CherryPick)]
    [TestCase("revert", RepositoryOperationKind.Revert)]
    public async Task InspectionNamesTheOperationInProgress(string command, RepositoryOperationKind kind)
    {
        using var fixture = new GitFixture(); StartConflict(fixture, command);
        var snapshot = await new GitInspector().InspectAsync(fixture.Root);
        snapshot.Operation.Kind.Test().Be(kind);
        snapshot.Operation.ConflictCount.Test().Be(1);
        snapshot.MergeInProgress.Test().BeFalse();
    }

    [TestCase("rebase", "git rebase --continue")]
    [TestCase("cherry-pick", "git cherry-pick --continue")]
    [TestCase("revert", "git revert --continue")]
    [TestCase("merge", null)]
    public async Task EveryOperationReadNamesTheProvidersContinueCommand(string command, string? expected)
    {
        using var fixture = new GitFixture(); StartConflict(fixture, command);
        var git = new GitInspector();
        // The inspection, the index-only operation check and the Recent changes snapshot agree; a merge completes in Treesi.
        (await git.InspectAsync(fixture.Root)).Operation.ContinueCommand.Test().Be(expected);
        (await git.ReadOperationAsync(fixture.Root)).ContinueCommand.Test().Be(expected);
        var target = (await git.CatalogAsync(fixture.Root)).Targets.First(item => item.WorktreeRoot is not null && item.GitDirectory is not null);
        (await git.ChangesAsync(target, null, null)).Operation.ContinueCommand.Test().Be(expected);
    }

    [TestCase("rebase")]
    [TestCase("cherry-pick")]
    [TestCase("revert")]
    [TestCase("merge")]
    public async Task EveryOperationReadRemembersThatItStoppedOnConflicts(string command)
    {
        using var fixture = new GitFixture(); StartConflict(fixture, command);
        // Resolved outside Treesi: the operation's own state still says it stopped on conflicts.
        fixture.Git("add", "--", "sample.txt");
        var git = new GitInspector();
        (await git.InspectAsync(fixture.Root)).Operation.HadConflicts.Test().Be(true);
        (await git.ReadOperationAsync(fixture.Root)).HadConflicts.Test().Be(true);
        var target = (await git.CatalogAsync(fixture.Root)).Targets.First(item => item.WorktreeRoot is not null && item.GitDirectory is not null);
        (await git.ChangesAsync(target, null, null)).Operation.HadConflicts.Test().Be(true);
    }

    [Test]
    public async Task NoOperationHasNoContinueCommand()
    {
        using var fixture = new GitFixture();
        (await new GitInspector().ReadOperationAsync(fixture.Root)).ContinueCommand.Test().BeNull();
        (await new GitInspector().InspectAsync(fixture.Root)).Operation.ContinueCommand.Test().BeNull();
        // Without an operation there is nothing to remember, even if an old message file is left behind.
        File.WriteAllText(Path.Combine(fixture.Root, ".git", "MERGE_MSG"), "Old\n\n# Conflicts:\n#\tsample.txt\n");
        (await new GitInspector().InspectAsync(fixture.Root)).Operation.HadConflicts.Test().BeNull();
    }

    [Test]
    public async Task StashConflictHasCountButNoOperation()
    {
        using var fixture = new GitFixture();
        fixture.Write("sample.txt", "first\nstashed\nlast\n");
        fixture.Git("stash", "push");
        Commit(fixture, "first\ncommitted\nlast\n", "test: diverge from stash");
        fixture.GitAllowingFailure("stash", "apply");
        var operation = (await new GitInspector().InspectAsync(fixture.Root)).Operation;
        operation.Kind.Test().Be(RepositoryOperationKind.None);
        operation.ConflictCount.Test().Be(1);
        operation.NeedsAttention.Test().BeTrue();
    }

    [Test]
    public async Task ReadOperationMatchesInspectionWithoutReadingStatus()
    {
        var git = new GitInspector();
        using (var clean = new GitFixture()) (await git.ReadOperationAsync(clean.Root)).Test().Be(RepositoryOperationState.None);
        using var fixture = new GitFixture(); StartConflict(fixture, "merge");
        (await git.ReadOperationAsync(fixture.Root)).Test().Be((await git.InspectAsync(fixture.Root)).Operation);
    }

    [Test]
    public async Task ReadOperationNeverRunsConfiguredFilters()
    {
        using var fixture = new GitFixture(); fixture.Write("other.txt", "other\n");
        fixture.Git("add", "--", "other.txt"); fixture.Git([.. Quiet, "commit", "-m", "test: add other file"]);
        StartConflict(fixture, "merge");
        var marker = Path.Combine(fixture.Root, "filter-ran.marker");
        fixture.Git("config", "filter.probe.clean", "echo ran > filter-ran.marker; cat");
        fixture.Write(".gitattributes", "*.txt filter=probe\n");
        // Rewriting the file makes it stat-dirty, which would make a worktree diff re-run the clean filter.
        fixture.Write("other.txt", "other\n");
        File.SetLastWriteTimeUtc(Path.Combine(fixture.Root, "other.txt"), DateTime.UtcNow.AddMinutes(5));
        var operation = await new GitInspector().ReadOperationAsync(fixture.Root);
        File.Exists(marker).Test().BeFalse();
        operation.Test().Be(new RepositoryOperationState(RepositoryOperationKind.Merge, 1) { HadConflicts = true });
    }

    [Test]
    public async Task ReadOperationCountsConflictsOutsideTheGivenSubdirectory()
    {
        using var fixture = new GitFixture(); StartConflict(fixture, "merge");
        var subdirectory = Path.Combine(fixture.Root, "nested"); Directory.CreateDirectory(subdirectory);
        (await new GitInspector().ReadOperationAsync(subdirectory)).Test().Be(new RepositoryOperationState(RepositoryOperationKind.Merge, 1) { HadConflicts = true });
    }

    [Test]
    public async Task InspectJsonIncludesOperation()
    {
        using var fixture = new GitFixture(); StartConflict(fixture, "merge"); using var output = new StringWriter();
        (await Cli(["inspect", fixture.Root], output)).Test().Be(0);
        using var json = JsonDocument.Parse(output.ToString());
        var operation = json.RootElement.GetProperty("data").GetProperty("operation");
        operation.GetProperty("kind").GetString().Test().Be("merge");
        operation.GetProperty("conflictCount").GetInt32().Test().Be(1);
        // A merge completes in Treesi, so there is no command to continue it.
        operation.GetProperty("continueCommand").ValueKind.Test().Be(JsonValueKind.Null);
    }

    [Test]
    public async Task InspectJsonNamesTheContinueCommand()
    {
        using var fixture = new GitFixture(); StartConflict(fixture, "rebase"); using var output = new StringWriter();
        (await Cli(["inspect", fixture.Root], output)).Test().Be(0);
        using var json = JsonDocument.Parse(output.ToString());
        var operation = json.RootElement.GetProperty("data").GetProperty("operation");
        operation.GetProperty("kind").GetString().Test().Be("rebase");
        operation.GetProperty("continueCommand").GetString().Test().Be("git rebase --continue");
    }

    [Test]
    public async Task InspectJsonRemembersStoppedConflicts()
    {
        using var fixture = new GitFixture(); StartConflict(fixture, "cherry-pick"); using var output = new StringWriter();
        (await Cli(["inspect", fixture.Root], output)).Test().Be(0);
        using var json = JsonDocument.Parse(output.ToString());
        var operation = json.RootElement.GetProperty("data").GetProperty("operation");
        operation.GetProperty("kind").GetString().Test().Be("cherryPick");
        operation.GetProperty("hadConflicts").GetBoolean().Test().BeTrue();
    }

    [Test]
    public async Task CliReturnsVersionedStructuredDiff()
    {
        using var fixture = new GitFixture(); fixture.Write("sample.txt", "new\n"); using var output = new StringWriter();
        (await Cli(["diff", fixture.Root, "sample.txt"], output)).Test().Be(0);
        using var json = JsonDocument.Parse(output.ToString()); var root = json.RootElement;
        root.GetProperty("schemaVersion").GetString().Test().Be("1"); root.GetProperty("ok").GetBoolean().Test().BeTrue();
        root.GetProperty("data").GetProperty("contentTrust").GetString().Test().Be("untrusted");
        root.GetProperty("data").GetProperty("hunks").GetArrayLength().Test().BePositive();
        root.GetProperty("error").ValueKind.Test().Be(JsonValueKind.Null);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task CliUsageErrorsAreMachineReadable(bool invalidComparison)
    {
        string[] arguments = invalidComparison ? ["diff", ".", "a", "--comparison", "typo"] : ["unknown"];
        using var output = new StringWriter(); (await Cli(arguments, output)).Test().Be(2);
        using var json = JsonDocument.Parse(output.ToString());
        json.RootElement.GetProperty("ok").GetBoolean().Test().BeFalse();
        json.RootElement.GetProperty("error").GetProperty("code").GetString().Test().Be("usage");
    }

    [Test]
    public async Task CapabilitiesDoNotNeedARepository()
    {
        using var output = new StringWriter(); (await Cli(["capabilities"], output)).Test().Be(0);
        using var json = JsonDocument.Parse(output.ToString());
        json.RootElement.GetProperty("data").GetProperty("readOnly").GetBoolean().Test().BeTrue();
    }

    [Test]
    public async Task CapabilitiesDeclareOperationDetection()
    {
        using var output = new StringWriter(); (await Cli(["capabilities"], output)).Test().Be(0);
        using var json = JsonDocument.Parse(output.ToString());
        var operations = json.RootElement.GetProperty("data").GetProperty("operations");
        operations.GetProperty("available").GetBoolean().Test().BeTrue();
        string.Join("|", operations.GetProperty("commands").EnumerateArray().Select(item => item.GetString())).Test().Be("inspect");
        // The same values the inspect serializer writes to operation.kind.
        string.Join("|", operations.GetProperty("kinds").EnumerateArray().Select(item => item.GetString())).Test().Be("none|merge|rebase|cherryPick|revert");
        operations.GetProperty("conflictCount").GetBoolean().Test().BeTrue();
        operations.GetProperty("continueCommand").GetBoolean().Test().BeTrue();
        operations.GetProperty("hadConflicts").GetBoolean().Test().BeTrue();
    }

    [Test]
    public async Task MetricsExposeNoRepositoryPathsOrContents()
    {
        using var fixture = new GitFixture(); var measurements = new List<KeyValuePair<string, object?>[]>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) => { if (instrument.Meter.Name == InspectionTelemetry.Name) meterListener.EnableMeasurementEvents(instrument); };
        listener.SetMeasurementEventCallback<double>((_, _, tags, _) => measurements.Add(tags.ToArray())); listener.Start();
        await Service().InspectAsync(fixture.Root);
        measurements.Count.Test().BePositive();
        foreach (var tag in measurements.SelectMany(item => item)) (tag.Key is "operation" or "outcome").Test().BeTrue();
    }

    [Test]
    public void RenameRecordsKeepOriginalPathsAndEmbeddedNewlines()
    {
        var files = StatusParser.Parse("2 R. N... 100644 100644 100644 abc def R100 new name\n.txt\0old name.txt\0");
        files.Count.Test().Be(1); files.Single().Path.Test().Be("new name\n.txt"); files.Single().OriginalPath.Test().Be("old name.txt");
    }

    [Test]
    public async Task MissingFilesAreNotReportedAsUnchanged()
    {
        using var fixture = new GitFixture();
        Func<Task> action = () => Service().DiffAsync(fixture.Root, "missing.txt", Comparison.WorkingTree);
        var assertion = await action.Test().ThrowAsync<InspectionException>();
        assertion.Which(error => error.Code.Test().Be("path_not_found"));
    }

    [Test]
    public async Task HeadComparisonRefusesUnbornRepositoriesEvenForNewFiles()
    {
        using var fixture = new GitFixture(); fixture.Git("update-ref", "-d", "refs/heads/main");
        fixture.Git("read-tree", "--empty");
        Func<Task> action = () => Service().DiffAsync(fixture.Root, "sample.txt", Comparison.Head);
        var assertion = await action.Test().ThrowAsync<InspectionException>();
        assertion.Which(error => error.Code.Test().Be("unborn_head"));
    }

    [Test]
    public async Task EmptyNewFilesHaveNoInventedHunks()
    {
        using var fixture = new GitFixture(); fixture.Write("empty.txt", "");
        var result = await Service().DiffAsync(fixture.Root, "empty.txt", Comparison.WorkingTree);
        result.IsBinary.Test().BeFalse(); result.Hunks.Count.Test().Be(0);
    }

    [Test]
    public async Task TrackedBinaryFilesAreIdentified()
    {
        using var fixture = new GitFixture();
        File.WriteAllBytes(Path.Combine(fixture.Root, "binary.bin"), [0, 1, 2]);
        fixture.Git("add", "binary.bin");
        File.WriteAllBytes(Path.Combine(fixture.Root, "binary.bin"), [0, 3, 4]);
        var result = await Service().DiffAsync(fixture.Root, "binary.bin", Comparison.WorkingTree);
        result.IsBinary.Test().BeTrue(); result.Hunks.Count.Test().Be(0);
    }

    [Test]
    public async Task InvalidUtf8FailsWithoutReplacingBytes()
    {
        using var fixture = new GitFixture(); File.WriteAllBytes(Path.Combine(fixture.Root, "invalid.txt"), [0xFF, 0xFE, 0x61]);
        Func<Task> action = () => Service().DiffAsync(fixture.Root, "invalid.txt", Comparison.WorkingTree);
        var assertion = await action.Test().ThrowAsync<InspectionException>();
        assertion.Which(error => error.Code.Test().Be("unsupported_encoding"));
    }
}
