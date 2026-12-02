using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Application;

namespace Treesi.Tests;

[TestFixture]
public sealed class WorkingTreeActivityTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "activity-root");

    private static WorkingTreeActivityLog Observed(string? root = null)
    {
        var log = new WorkingTreeActivityLog();
        log.BeginObserving(root ?? Root, T0);
        return log;
    }

    [Test]
    public void ExternalWritesInsideTheWindowAreSummarizedWithTheirLatestPaths()
    {
        var log = Observed();
        log.Record(Root, ["a.txt"], false, T0.AddSeconds(10));
        log.Record(Root, ["b.txt"], false, T0.AddSeconds(20));
        log.Record(Root, ["a.txt"], false, T0.AddSeconds(30));
        log.Record(Root, ["c.txt"], false, T0.AddSeconds(40));
        log.Record(Root, ["d.txt"], false, T0.AddSeconds(50));

        var summary = log.Summarize(Root, T0.AddSeconds(60));

        summary.FileCount.Test().Be(4);
        summary.LastAt.Test().Be(T0.AddSeconds(50));
        summary.SamplePaths.SequenceEqual(["d.txt", "c.txt", "a.txt"]).Test().BeTrue();
        summary.MetadataChanged.Test().BeFalse();
        summary.ObservedFor.Test().Be(TimeSpan.FromSeconds(60));
    }

    [Test]
    public void WritesOlderThanFiveMinutesAreForgotten()
    {
        var log = Observed();
        log.Record(Root, ["a.txt"], false, T0.AddSeconds(1));

        var summary = log.Summarize(Root, T0.AddMinutes(5).AddSeconds(2));

        summary.FileCount.Test().Be(0);
        summary.LastAt.Test().BeNull();
        summary.SamplePaths.Count.Test().Be(0);
        summary.ObservedFor.Test().Be(TimeSpan.FromMinutes(5));
    }

    [Test]
    public void OwnWritesAndTheirTwoSecondTailAreNotExternal()
    {
        var log = Observed();
        log.BeginOwnWrite(Root);
        log.Record(Root, ["x"], false, T0.AddSeconds(1));
        log.EndOwnWrite(Root, T0.AddSeconds(3));
        log.Record(Root, ["y"], false, T0.AddSeconds(4));
        log.Record(Root, ["z"], false, T0.AddSeconds(6));

        var summary = log.Summarize(Root, T0.AddSeconds(10));

        summary.FileCount.Test().Be(1);
        summary.SamplePaths.SequenceEqual(["z"]).Test().BeTrue();
    }

    [Test]
    public void MetadataChangesAreFlaggedWithoutCountingFiles()
    {
        var log = Observed();
        log.Record(Root, [], true, T0.AddSeconds(5));

        var summary = log.Summarize(Root, T0.AddSeconds(10));

        summary.FileCount.Test().Be(0);
        summary.MetadataChanged.Test().BeTrue();
        summary.LastAt.Test().Be(T0.AddSeconds(5));
    }

    [Test]
    public void ScopedSummaryKeepsOnlyThatFileAndGitMetadata()
    {
        var log = Observed();
        log.Record(Root, ["a"], false, T0.AddSeconds(1));
        log.Record(Root, ["b"], false, T0.AddSeconds(2));
        log.Record(Root, [], true, T0.AddSeconds(3));

        var scoped = log.Summarize(Root, T0.AddSeconds(10), "a");

        scoped.FileCount.Test().Be(1);
        scoped.SamplePaths.SequenceEqual(["a"]).Test().BeTrue();
        scoped.MetadataChanged.Test().BeTrue();

        var other = Observed();
        other.Record(Root, ["b"], false, T0.AddSeconds(1));
        var untouched = other.Summarize(Root, T0.AddSeconds(10), "a");
        untouched.FileCount.Test().Be(0);
        untouched.MetadataChanged.Test().BeFalse();
    }

    [Test]
    public void ActivityIsTrackedPerFolderAndClearedWhenObservationStops()
    {
        var second = Path.Combine(Path.GetTempPath(), "activity-other");
        var log = Observed();
        log.BeginObserving(second, T0);
        log.Record(Root, ["a"], false, T0.AddSeconds(1));
        log.Record(second, ["b"], false, T0.AddSeconds(2));

        log.Summarize(Root, T0.AddSeconds(10)).SamplePaths.SequenceEqual(["a"]).Test().BeTrue();
        log.Summarize(second, T0.AddSeconds(10)).SamplePaths.SequenceEqual(["b"]).Test().BeTrue();

        log.StopObserving();
        log.Record(Root, ["c"], false, T0.AddSeconds(11));
        var cleared = log.Summarize(Root, T0.AddSeconds(12));
        cleared.FileCount.Test().Be(0);
        cleared.ObservedFor.Test().Be(TimeSpan.Zero);
    }

    [Test]
    public void PausingForARefreshKeepsHistoryAndObservationTime()
    {
        var log = Observed();
        log.Record(Root, ["a"], false, T0.AddSeconds(10));
        log.PauseObserving(T0.AddSeconds(20));
        log.Record(Root, ["ignored"], false, T0.AddSeconds(20.5));
        log.BeginObserving(Root, T0.AddSeconds(21));

        var summary = log.Summarize(Root, T0.AddSeconds(30));

        summary.SamplePaths.SequenceEqual(["a"]).Test().BeTrue();
        summary.ObservedFor.Test().Be(TimeSpan.FromSeconds(30));
    }

    [Test]
    public void ResumingAfterALongPauseRestartsObservationButKeepsRecentFiles()
    {
        var log = Observed();
        log.Record(Root, ["a"], false, T0.AddSeconds(10));
        log.PauseObserving(T0.AddSeconds(20));
        log.BeginObserving(Root, T0.AddSeconds(60));

        var summary = log.Summarize(Root, T0.AddSeconds(70));

        summary.SamplePaths.SequenceEqual(["a"]).Test().BeTrue();
        summary.ObservedFor.Test().Be(TimeSpan.FromSeconds(10));
    }

    [Test]
    public void FolderNamesFollowPlatformCasing()
    {
        var upper = Root.ToUpperInvariant();
        var log = Observed(upper);
        log.Record(upper, ["a"], false, T0.AddSeconds(1));

        var summary = log.Summarize(Root.ToLowerInvariant(), T0.AddSeconds(10));

        summary.FileCount.Test().Be(OperatingSystem.IsWindows() ? 1 : 0);
    }
}
