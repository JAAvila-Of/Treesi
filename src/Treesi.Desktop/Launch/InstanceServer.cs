using System.IO.Pipes;
using System.Net.Sockets;

namespace Treesi.Desktop.Launch;

/// <summary>
/// The owner's end of the local, per-user instance channel. Every frame is untrusted: it is read with a size cap
/// and a deadline on a background task, parsed strictly, and only ever handed on as a <see cref="LaunchRequest"/>.
/// </summary>
internal sealed class InstanceServer : IDisposable
{
    public static readonly TimeSpan ReadDeadline = TimeSpan.FromSeconds(1);
    // Explorer starts one process per selected folder, up to 15, before the window can take any of them.
    public const int MaximumPending = 16;
    private const int MaximumPipeInstances = 4;
    private const int SocketBacklog = 16;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(50);
    private static readonly byte[] Acknowledgement = "ok\n"u8.ToArray();

    private readonly object gate = new();
    private readonly Queue<LaunchRequest> pending = new();
    private readonly CancellationTokenSource stopping = new();
    private readonly string? socketPath;
    private Func<LaunchHandoff, Task>? deliver;
    private Task accepting = Task.CompletedTask;
    private bool disposed;

    private InstanceServer(string? socketPath) => this.socketPath = socketPath;

    /// <exception cref="IOException">The channel name or socket is unavailable, for example because another process holds it.</exception>
    public static InstanceServer Start(InstanceIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);
        if (OperatingSystem.IsWindows())
        {
            var first = CreatePipe(identity.ChannelName, first: true);
            var server = new InstanceServer(null);
            server.accepting = Task.Run(() => server.AcceptPipesAsync(identity.ChannelName, first, server.stopping.Token));
            return server;
        }

        var listener = Bind(identity.SocketPath);
        var unixServer = new InstanceServer(identity.SocketPath);
        unixServer.accepting = Task.Run(() => unixServer.AcceptSocketsAsync(listener, unixServer.stopping.Token));
        return unixServer;
    }

    /// <summary>Starts delivery: requests that arrived earlier are handed on first, in arrival order.</summary>
    /// <remarks>
    /// The callback runs on a background thread under the channel's lock, so it must only queue work, for example on the
    /// UI dispatcher. Its task completes once the receiver has called <see cref="LaunchHandoff.TryTake"/> or declined.
    /// A request is acknowledged only if the receiver took it before the read deadline; otherwise it is withdrawn and the
    /// client opens its own window. Requests queued before this call were already acknowledged.
    /// </remarks>
    public void Attach(Func<LaunchHandoff, Task> deliver)
    {
        ArgumentNullException.ThrowIfNull(deliver);
        lock (gate)
        {
            if (this.deliver is not null) throw new InvalidOperationException("A delivery target is already attached.");
            while (pending.TryDequeue(out var request)) _ = deliver(new LaunchHandoff(request));
            this.deliver = deliver;
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
        }
        stopping.Cancel();
        try { accepting.Wait(TimeSpan.FromSeconds(5)); }
        catch (AggregateException) { }
        stopping.Dispose();
        if (socketPath is not null)
        {
            try { File.Delete(socketPath); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static NamedPipeServerStream CreatePipe(string name, bool first)
    {
        var options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | (first ? PipeOptions.FirstPipeInstance : PipeOptions.None);
        try
        {
            return new NamedPipeServerStream(name, PipeDirection.InOut, MaximumPipeInstances, PipeTransmissionMode.Byte, options);
        }
        catch (UnauthorizedAccessException error)
        {
            // Creating the first instance of a name that already exists is refused as access denied.
            throw new IOException("The instance channel is held by another process.", error);
        }
    }

    private static Socket Bind(string path)
    {
        // Only the lock holder starts the server, so a socket file left at this path belongs to a crashed owner.
        File.Delete(path);
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            socket.Bind(new UnixDomainSocketEndPoint(path));
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            socket.Listen(SocketBacklog);
            return socket;
        }
        catch (SocketException error)
        {
            socket.Dispose();
            throw new IOException("The instance socket could not be bound.", error);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private async Task AcceptPipesAsync(string name, NamedPipeServerStream first, CancellationToken token)
    {
        NamedPipeServerStream? listening = first;
        try
        {
            while (listening is not null)
            {
                try { await listening.WaitForConnectionAsync(token).ConfigureAwait(false); }
                catch (IOException)
                {
                    // A client that vanished before the accept must not end the channel.
                    var replacement = TryCreatePipe(name);
                    await listening.DisposeAsync().ConfigureAwait(false);
                    listening = replacement;
                    await Task.Delay(RetryDelay, token).ConfigureAwait(false);
                    continue;
                }
                var connected = listening;
                // The next instance exists before this one closes, so the name is never released while the owner runs.
                listening = TryCreatePipe(name);
                await HandleAsync(connected, token).ConfigureAwait(false);
                listening ??= TryCreatePipe(name);
            }
        }
        catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException) { }
        finally
        {
            if (listening is not null) await listening.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static NamedPipeServerStream? TryCreatePipe(string name)
    {
        try { return CreatePipe(name, first: false); }
        catch (IOException) { return null; }
    }

    private async Task AcceptSocketsAsync(Socket listener, CancellationToken token)
    {
        try
        {
            while (true)
            {
                Socket connection;
                try { connection = await listener.AcceptAsync(token).ConfigureAwait(false); }
                catch (SocketException)
                {
                    // An aborted or refused accept must not end the channel.
                    await Task.Delay(RetryDelay, token).ConfigureAwait(false);
                    continue;
                }
                await HandleAsync(new NetworkStream(connection, ownsSocket: true), token).ConfigureAwait(false);
            }
        }
        catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException) { }
        finally { listener.Dispose(); }
    }

    private async Task HandleAsync(Stream connection, CancellationToken token)
    {
        await using (connection.ConfigureAwait(false))
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(ReadDeadline);
            try
            {
                var frame = await ReadFrameAsync(connection, deadline.Token).ConfigureAwait(false);
                if (frame is null) return;
                var request = LaunchRequest.Parse(frame);
                if (request is null || !await DeliverAsync(request, deadline.Token).ConfigureAwait(false)) return;
                await connection.WriteAsync(Acknowledgement, deadline.Token).ConfigureAwait(false);
                await connection.FlushAsync(deadline.Token).ConfigureAwait(false);
                await AwaitCloseAsync(connection, deadline.Token).ConfigureAwait(false);
            }
            catch (Exception error) when (error is OperationCanceledException or IOException or SocketException or ObjectDisposedException) { }
        }
    }

    // Reads one frame of at most MaximumFrameBytes that ends at the first newline, or returns null.
    private static async Task<byte[]?> ReadFrameAsync(Stream connection, CancellationToken token)
    {
        var buffer = new byte[LaunchRequest.MaximumFrameBytes];
        var length = 0;
        while (length < buffer.Length)
        {
            var read = await connection.ReadAsync(buffer.AsMemory(length), token).ConfigureAwait(false);
            if (read == 0) return null;
            var newline = buffer.AsSpan(length, read).IndexOf((byte)'\n');
            length += read;
            if (newline < 0) continue;
            var end = length - read + newline + 1;
            // A client sends exactly one frame; anything after the newline is a protocol violation.
            return end == length ? buffer[..end] : null;
        }
        return null;
    }

    // Lets the client read the acknowledgement before the connection closes, but never past the deadline.
    private static async Task AwaitCloseAsync(Stream connection, CancellationToken token)
    {
        var sink = new byte[1];
        while (await connection.ReadAsync(sink, token).ConfigureAwait(false) > 0) { }
    }

    // Hands the request on and reports whether it may be acknowledged. The wait happens outside the lock, so a slow
    // receiver never blocks Attach or Dispose; the accept loop is sequential, so requests still arrive in order.
    private async Task<bool> DeliverAsync(LaunchRequest request, CancellationToken token)
    {
        LaunchHandoff handoff;
        Task delivery;
        lock (gate)
        {
            if (disposed) return false;
            if (deliver is null)
            {
                // Before a receiver exists, the queue holds the request until one attaches.
                if (pending.Count >= MaximumPending) return false;
                pending.Enqueue(request);
                return true;
            }
            handoff = new LaunchHandoff(request);
            try { delivery = deliver(handoff) ?? Task.CompletedTask; }
            catch (Exception)
            {
                // A failing receiver must not stop the channel; the client then opens its own window.
                return false;
            }
        }
        try { await delivery.WaitAsync(token).ConfigureAwait(false); }
        catch (Exception)
        {
            // A hung or failing receiver, or the owner shutting down: settle the request below.
            if (!delivery.IsCompleted)
                _ = delivery.ContinueWith(static late => _ = late.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        }
        // A request the receiver has not taken is withdrawn, so a receiver that wakes up later cannot open it twice.
        return !handoff.TryAbandon();
    }
}
