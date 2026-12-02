using System.Diagnostics;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Treesi.Desktop.Launch;

/// <summary>The second instance's end of the channel: one bounded attempt to hand a request to the owner.</summary>
internal static class InstanceClient
{
    /// <summary>How long a missing channel is retried while an owner that holds the lock may still be starting.</summary>
    public static readonly TimeSpan StartupWindow = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan RetryStep = TimeSpan.FromMilliseconds(25);
    private static readonly byte[] Acknowledgement = "ok\n"u8.ToArray();

    /// <summary>Returns true only when the owner acknowledged the request within <paramref name="budget"/>.</summary>
    public static async Task<bool> TryForwardAsync(InstanceIdentity identity, LaunchRequest request, TimeSpan budget)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(request);
        using var timeout = new CancellationTokenSource(budget);
        Task<bool>? exchange = null;
        try
        {
            var frame = request.Serialize();
            if (frame.Length > LaunchRequest.MaximumFrameBytes) return false;
            exchange = ExchangeAsync(identity, frame, timeout.Token);
            // WaitAsync bounds the wait even if a platform call ignores cancellation.
            return await exchange.WaitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (Exception)
        {
            if (exchange is { IsCompleted: false })
                _ = exchange.ContinueWith(static abandoned => _ = abandoned.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            return false;
        }
    }

    private static async Task<bool> ExchangeAsync(InstanceIdentity identity, byte[] frame, CancellationToken token)
    {
        var connection = await ConnectAsync(identity, token).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            await connection.WriteAsync(frame, token).ConfigureAwait(false);
            await connection.FlushAsync(token).ConfigureAwait(false);
            var reply = new byte[Acknowledgement.Length];
            var length = 0;
            while (length < reply.Length)
            {
                var read = await connection.ReadAsync(reply.AsMemory(length), token).ConfigureAwait(false);
                if (read == 0) return false;
                length += read;
            }
            return reply.AsSpan().SequenceEqual(Acknowledgement);
        }
    }

    // The lock is held, but an owner that is still starting may not have created its channel yet (for example when
    // several folders are opened together). A missing channel is retried in short steps for StartupWindow only, so a
    // crashed or channel-less owner still leaves most of the budget unspent.
    private static async Task<Stream> ConnectAsync(InstanceIdentity identity, CancellationToken token)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            var connection = OperatingSystem.IsWindows()
                ? await TryConnectPipeAsync(identity, token).ConfigureAwait(false)
                : await TryConnectSocketAsync(identity, token).ConfigureAwait(false);
            if (connection is not null) return connection;
            if (clock.Elapsed >= StartupWindow) throw new IOException("No instance owner is listening.");
            await Task.Delay(RetryStep, token).ConfigureAwait(false);
        }
    }

    // Returns null when the channel does not exist yet.
    [SupportedOSPlatform("windows")]
    private static async Task<Stream?> TryConnectPipeAsync(InstanceIdentity identity, CancellationToken token)
    {
        // NamedPipeClientStream keeps polling a missing pipe until its timeout, so a missing channel is detected here.
        if (!NativeMethods.WaitNamedPipe(@"\\.\pipe\" + identity.ChannelName, 1) && Marshal.GetLastPInvokeError() == NativeMethods.ErrorFileNotFound)
            return null;
        // CurrentUserOnly also verifies that the server end belongs to the current user.
        var pipe = new NamedPipeClientStream(".", identity.ChannelName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await pipe.ConnectAsync(token).ConfigureAwait(false);
            AllowOwnerToTakeFocus(pipe);
            return pipe;
        }
        catch
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    // Lets the owner bring its own window to the front; it grants permission and sends no input.
    [SupportedOSPlatform("windows")]
    private static void AllowOwnerToTakeFocus(NamedPipeClientStream pipe)
    {
        try
        {
            if (NativeMethods.GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var processId))
                NativeMethods.AllowSetForegroundWindow(processId);
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException or ObjectDisposedException) { }
    }

    // Returns null when the socket is missing or refuses connections, as it does until the owner listens.
    private static async Task<Stream?> TryConnectSocketAsync(InstanceIdentity identity, CancellationToken token)
    {
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(identity.SocketPath), token).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch (SocketException)
        {
            socket.Dispose();
            return null;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
