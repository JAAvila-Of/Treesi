using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Treesi.Domain;

namespace Treesi.Git;

internal sealed record GitResult(int ExitCode, string Output)
{
    /// <summary>A substituted answer given as the bytes Git printed, which a run reads the way it reads Git's own output.</summary>
    internal byte[]? Bytes { get; private init; }

    internal static GitResult FromBytes(int exitCode, byte[] output) => new(exitCode, "") { Bytes = output };
}
internal sealed class GitNetworkOptions(string protocol, string? authorization)
{
    public string Protocol { get; } = protocol;
    public string? Authorization { get; } = authorization;
}

/// <param name="userBaseline">Optional configuration file standing in for global configuration; see <see cref="GitLineEndings"/>.</param>
internal sealed class GitProcess(string executable, TimeSpan timeout, string? userBaseline = null)
{
    /// <summary>Room for a full-context patch of the largest previewable file.</summary>
    internal const int OutputLimit = 2 * TextPreview.ByteLimit;
    public string? UserBaseline => userBaseline;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    /// <summary>Test seam: a non-null result replaces running Git with these arguments, as an older or failing Git would answer.</summary>
    internal Func<IReadOnlyList<string>, GitResult?>? Substitute { get; set; }

    /// <summary>Test seam: told the id of every Git process this runner starts, as soon as it has started.</summary>
    internal Action<int>? Started { get; set; }

    public async Task<GitResult> RunAsync(string directory, IEnumerable<string> arguments,
        CancellationToken cancellationToken, string? input = null, GitNetworkOptions? network = null)
    {
        if (Substitute is { } substitute)
        {
            var list = arguments.ToArray();
            if (substitute(list) is { } substituted) return substituted.Bytes is { } bytes ? new(substituted.ExitCode, Decode(bytes)) : substituted;
            arguments = list;
        }
        var (exitCode, output) = await RunProcessAsync(directory, arguments, cancellationToken, input, network).ConfigureAwait(false);
        return new(exitCode, Decode(output));
    }

    /// <summary>
    /// Runs Git and returns its standard output as the bytes Git printed, for output that names what Git accepts in any
    /// encoding, such as a branch.
    /// </summary>
    public async Task<(int ExitCode, byte[] Output)> RunBytesAsync(string directory, IEnumerable<string> arguments, CancellationToken cancellationToken)
    {
        if (Substitute is { } substitute)
        {
            var list = arguments.ToArray();
            if (substitute(list) is { } substituted) return (substituted.ExitCode, substituted.Bytes ?? Encoding.UTF8.GetBytes(substituted.Output));
            arguments = list;
        }
        return await RunProcessAsync(directory, arguments, cancellationToken, null, null).ConfigureAwait(false);
    }

    private async Task<(int ExitCode, byte[] Output)> RunProcessAsync(string directory, IEnumerable<string> arguments,
        CancellationToken cancellationToken, string? input, GitNetworkOptions? network)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        var start = CreateStart(directory, arguments, network);

        using var process = new Process { StartInfo = start };
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!process.Start()) throw new InspectionException("git_unavailable", "Git could not be started.");
            Started?.Invoke(process.Id);
            var output = ReadAsync(process.StandardOutput.BaseStream, OutputLimit, process, deadline.Token);
            var error = ReadAsync(process.StandardError.BaseStream, 64 * 1024, process, deadline.Token);
            await Task.WhenAll(output, error, WriteInputAsync(process, input, deadline.Token), process.WaitForExitAsync(deadline.Token)).ConfigureAwait(false);
            return (process.ExitCode, await output.ConfigureAwait(false));
        }
        catch (Win32Exception)
        {
            throw new InspectionException("git_unavailable", "Git was not found. Install Git and make it available on PATH.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new InspectionException("timeout", "Git exceeded the inspection time limit. No complete result is available.");
        }
        finally
        {
            try { if (process.Id > 0 && !process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
        }
    }

    /// <summary>Git's output as text; output that is not UTF-8 is refused.</summary>
    internal static string Decode(ReadOnlySpan<byte> output)
    {
        try { return StrictUtf8.GetString(output); }
        catch (DecoderFallbackException) { throw new InspectionException("unsupported_encoding", "Git returned data that is not valid UTF-8."); }
    }

    /// <summary>
    /// Runs Git and hands its standard output to <paramref name="consume"/> as it arrives, so a reader that needs only part
    /// of a large output never holds all of it. When the consumer returns before the output ends, Git is stopped and the
    /// result reports <c>Stopped</c> with an exit code of 0: Git's own exit code is discarded, because stopping it decides
    /// that code. A consumer that reads to the end gets Git's real exit code. A substituted run follows the same contract.
    /// </summary>
    public async Task<(int ExitCode, bool Stopped)> RunStreamingAsync(string directory, IEnumerable<string> arguments,
        Func<Stream, CancellationToken, Task> consume, CancellationToken cancellationToken, string? input = null)
    {
        if (Substitute is { } substitute)
        {
            var list = arguments.ToArray();
            if (substitute(list) is { } substituted)
            {
                using var stream = new OutputStream(new MemoryStream(substituted.Bytes ?? Encoding.UTF8.GetBytes(substituted.Output)));
                await consume(stream, cancellationToken).ConfigureAwait(false);
                return stream.Ended ? (substituted.ExitCode, false) : (0, true);
            }
            arguments = list;
        }
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        using var process = new Process { StartInfo = CreateStart(directory, arguments, null) };
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!process.Start()) throw new InspectionException("git_unavailable", "Git could not be started.");
            Started?.Invoke(process.Id);
            var error = ReadAsync(process.StandardError.BaseStream, 64 * 1024, process, deadline.Token);
            // stderr is only drained, never reported, and a consumer or input that fails leaves this method before it is
            // awaited; its own failure (too much text, Git stopped) must not surface later as an unobserved exception.
            _ = error.ContinueWith(static read => _ = read.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            // The input is small and Git reads it before answering, so writing it first cannot block on a full output pipe.
            await WriteInputAsync(process, input, deadline.Token).ConfigureAwait(false);
            var output = new OutputStream(process.StandardOutput.BaseStream);
            await consume(output, deadline.Token).ConfigureAwait(false);
            // Whether the reader stopped is decided by the output alone: on Linux and macOS its end can arrive before
            // Git's exit is seen, and asking whether Git has exited then would report a finished run as stopped.
            if (!output.Ended)
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                try { await error.ConfigureAwait(false); } catch (Exception failure) when (failure is IOException or InspectionException or OperationCanceledException) { }
                return (0, true);
            }
            await Task.WhenAll(error, process.WaitForExitAsync(deadline.Token)).ConfigureAwait(false);
            return (process.ExitCode, false);
        }
        catch (Win32Exception)
        {
            throw new InspectionException("git_unavailable", "Git was not found. Install Git and make it available on PATH.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new InspectionException("timeout", "Git exceeded the inspection time limit. No complete result is available.");
        }
        finally
        {
            try { if (process.Id > 0 && !process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
        }
    }

    /// <summary>Git's standard output as handed to a streaming reader, noting whether a read reached its end.</summary>
    private sealed class OutputStream(Stream inner) : Stream
    {
        public bool Ended { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => Note(inner.Read(buffer, offset, count), count);
        public override int Read(Span<byte> buffer) => Note(inner.Read(buffer), buffer.Length);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            Note(await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false), buffer.Length);
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        // An empty read asks for nothing, so its zero is not the end.
        private int Note(int read, int requested)
        {
            if (read == 0 && requested > 0) Ended = true;
            return read;
        }
    }

    private ProcessStartInfo CreateStart(string directory, IEnumerable<string> arguments, GitNetworkOptions? network)
    {
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = userBaseline ?? (OperatingSystem.IsWindows() ? "NUL" : "/dev/null");
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["GIT_NO_LAZY_FETCH"] = "1";
        start.Environment["GIT_ALLOW_PROTOCOL"] = network?.Protocol ?? "";
        if (network is not null)
        {
            start.Environment.Remove("SSH_ASKPASS");
            start.Environment["GIT_ASKPASS"] = "";
            if (network.Authorization is not null)
            {
                start.Environment["GIT_CONFIG_COUNT"] = "1";
                start.Environment["GIT_CONFIG_KEY_0"] = "http.extraHeader";
                start.Environment["GIT_CONFIG_VALUE_0"] = network.Authorization;
            }
        }
        start.Environment["GIT_PAGER"] = "";
        start.Environment["LC_ALL"] = "C";
        // Patches keep the context marker on blank lines, so every hunk line reads as context, change or marker.
        foreach (var arg in new[] { "--no-pager", "--no-optional-locks", "--literal-pathspecs",
                     "-c", "core.fsmonitor=false", "-c", "core.untrackedCache=false",
                     "-c", "core.quotePath=false", "-c", "color.ui=false", "-c", "diff.external=",
                     "-c", "diff.suppressBlankEmpty=false", "-c", "maintenance.auto=false", "-c", "gc.auto=0" }.Concat(arguments))
            start.ArgumentList.Add(arg);
        return start;
    }

    private static async Task WriteInputAsync(Process process, string? input, CancellationToken token)
    {
        using var stream = process.StandardInput.BaseStream;
        if (input is null) return;
        try { await stream.WriteAsync(Encoding.UTF8.GetBytes(input), token).ConfigureAwait(false); }
        catch (IOException) when (process.HasExited) { }
    }

    private static async Task<byte[]> ReadAsync(Stream stream, int limit, Process process, CancellationToken token)
    {
        using var output = new MemoryStream();
        var buffer = new byte[8192];
        while (await stream.ReadAsync(buffer, token).ConfigureAwait(false) is var count && count > 0)
        {
            if (output.Length + count > limit)
            {
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                throw new InspectionException("output_limit", "Inspection output exceeded the 16 MiB safety limit. Narrow the selection.");
            }
            output.Write(buffer, 0, count);
        }
        return output.ToArray();
    }
}
