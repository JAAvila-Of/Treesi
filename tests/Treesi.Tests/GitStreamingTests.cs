using System.Diagnostics;
using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Git;

namespace Treesi.Tests;

// The streaming contract every reader relies on: one that returns early has Git stopped and learns nothing of its exit,
// and one that reads to the end gets Git's real exit code.
[TestFixture]
public sealed class GitStreamingTests
{
    private static Task ReadOneByte(Stream stream, CancellationToken token) => stream.ReadAsync(new byte[1], token).AsTask();

    private static Task ReadToTheEnd(Stream stream, CancellationToken token) => stream.CopyToAsync(Stream.Null, token);

    [Test]
    public async Task AReaderThatReturnsEarlyStopsGit()
    {
        using var fixture = new GitFixture();
        var record = Path.Combine(fixture.Root, "producer.pid");
        // A shell under Git writes its process id, as Windows knows it where Git for Windows' shell tells it, then writes
        // output that never ends.
        var spew = "alias.spew=!f() { (cat /proc/$$/winpid 2>/dev/null || echo $$) > \"$1\"; while :; do echo 0123456789abcdef0123456789abcdef; done; }; f";
        var git = new GitProcess("git", TimeSpan.FromSeconds(15));

        var (exit, stopped) = await git.RunStreamingAsync(fixture.Root, ["-c", spew, "spew", record], ReadOneByte, CancellationToken.None);

        stopped.Test().BeTrue();
        exit.Test().Be(0);
        var id = int.Parse(File.ReadAllText(record).Trim(), System.Globalization.CultureInfo.InvariantCulture);
        Gone(id).Test().BeTrue();
    }

    [Test]
    public async Task AReaderThatReachesTheEndGetsGitsExitCode()
    {
        using var fixture = new GitFixture();
        var git = new GitProcess("git", TimeSpan.FromSeconds(15));

        var (exit, stopped) = await git.RunStreamingAsync(fixture.Root, ["cat-file", "-p", "HEAD:missing.txt"], ReadToTheEnd, CancellationToken.None);
        stopped.Test().BeFalse();
        exit.Test().Be(128);

        (exit, stopped) = await git.RunStreamingAsync(fixture.Root, ["cat-file", "-p", "HEAD:sample.txt"], ReadToTheEnd, CancellationToken.None);
        stopped.Test().BeFalse();
        exit.Test().Be(0);
    }

    [Test]
    public async Task ASubstitutedRunFollowsTheSameContract()
    {
        var git = new GitProcess("git", TimeSpan.FromSeconds(15)) { Substitute = _ => new GitResult(3, new string('x', 64 * 1024)) };

        var (exit, stopped) = await git.RunStreamingAsync(Path.GetTempPath(), ["log"], ReadOneByte, CancellationToken.None);
        stopped.Test().BeTrue();
        exit.Test().Be(0);

        (exit, stopped) = await git.RunStreamingAsync(Path.GetTempPath(), ["log"], ReadToTheEnd, CancellationToken.None);
        stopped.Test().BeFalse();
        exit.Test().Be(3);
    }

    // Stopping is not instant, so the process gets a bounded moment to finish dying.
    private static bool Gone(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            return process.WaitForExit(5000);
        }
        catch (ArgumentException) { return true; }
    }
}
