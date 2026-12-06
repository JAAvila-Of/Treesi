using System.Diagnostics;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Text;
using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Desktop.Launch;

namespace Treesi.Desktop.Tests;

[TestFixture]
public sealed class SingleInstanceChannelTests
{
    private static readonly TimeSpan Budget = SingleInstance.ForwardBudget;

    [Test]
    public void KeysDifferByUserSessionAndInstallationAndAreStable()
    {
        var install = OperatingSystem.IsWindows() ? "C:\\Apps\\Treesi" : "/opt/treesi";
        var key = InstanceIdentity.ComputeKey("DOMAIN\\ana", 1, install);

        key.Length.Test().Be(16);
        key.All(static character => char.IsAsciiHexDigitLower(character) || char.IsAsciiDigit(character)).Test().BeTrue();
        InstanceIdentity.ComputeKey("DOMAIN\\ana", 1, install).Test().Be(key);
        InstanceIdentity.ComputeKey("DOMAIN\\bob", 1, install).Test().NotBe(key);
        InstanceIdentity.ComputeKey("DOMAIN\\ana", 2, install).Test().NotBe(key);
        InstanceIdentity.ComputeKey("DOMAIN\\ana", 1, install + "2").Test().NotBe(key);
        if (OperatingSystem.IsWindows())
            InstanceIdentity.ComputeKey("DOMAIN\\ana", 1, "c:\\apps\\treesi\\").Test().Be(key);
    }

    [Test]
    [Platform(Include = "Win")]
    [SupportedOSPlatform("windows")]
    public void CurrentWindowsIdentityUsesTheProcessSession()
    {
        using var process = Process.GetCurrentProcess();
        var expected = InstanceIdentity.ComputeKey(Environment.UserDomainName + "\\" + Environment.UserName, process.SessionId, AppContext.BaseDirectory);

        InstanceIdentity.Current().Key.Test().Be(expected);
    }

    [Test]
    public void OnlyOneOwnerHoldsTheLock()
    {
        using var scope = new InstanceScope();
        var first = scope.Track(InstanceLock.TryAcquire(scope.Identity));
        first.Test().NotBeNull();
        scope.Track(InstanceLock.TryAcquire(scope.Identity)).Test().BeNull();

        first!.Dispose();
        scope.Track(InstanceLock.TryAcquire(scope.Identity)).Test().NotBeNull();
    }

    [Test]
    public async Task ForwardedRequestReachesTheOwnerAndIsAcknowledged()
    {
        using var scope = new InstanceScope();
        var server = scope.Track(InstanceServer.Start(scope.Identity));
        var received = new Inbox();
        server.Attach(received.Add);
        var path = Path.Combine(scope.Directory, "repo & más %20 #1");

        (await InstanceClient.TryForwardAsync(scope.Identity, new LaunchRequest(path), Budget)).Test().BeTrue();

        received.Joined().Test().Be(path);
    }

    [Test]
    public async Task RequestsBeforeAttachAreDeliveredInOrder()
    {
        using var scope = new InstanceScope();
        var server = scope.Track(InstanceServer.Start(scope.Identity));
        var a = Path.Combine(scope.Directory, "a");
        var b = Path.Combine(scope.Directory, "b");

        (await InstanceClient.TryForwardAsync(scope.Identity, new LaunchRequest(a), Budget)).Test().BeTrue();
        (await InstanceClient.TryForwardAsync(scope.Identity, new LaunchRequest(b), Budget)).Test().BeTrue();
        var received = new Inbox();
        server.Attach(received.Add);

        received.Joined().Test().Be(a + "|" + b);
    }

    [Test]
    public async Task ConcurrentForwardsAreDeliveredInOrder()
    {
        using var scope = new InstanceScope();
        var server = scope.Track(InstanceServer.Start(scope.Identity));
        var received = new Inbox();
        server.Attach(received.Add);
        var sequential = Enumerable.Range(0, 10).Select(index => Path.Combine(scope.Directory, "s" + index)).ToArray();

        foreach (var path in sequential)
            (await InstanceClient.TryForwardAsync(scope.Identity, new LaunchRequest(path), Budget)).Test().BeTrue();
        received.Joined().Test().Be(string.Join("|", sequential));

        var parallel = Enumerable.Range(0, 10).Select(index => Path.Combine(scope.Directory, "p" + index)).ToArray();
        // Each client stands for a separate launching process. On Windows, NamedPipeClientStream.ConnectAsync waits for a
        // busy pipe on a blocked thread-pool thread, so ten clients inside this one process can starve the owner's accept
        // loop on a small runner and miss the budget. Spare pool threads for the clients, which separate processes would
        // bring with them, keep this test about the channel.
        ThreadPool.GetMinThreads(out var workers, out var completions);
        ThreadPool.SetMinThreads(workers + 2 * parallel.Length, completions).Test().BeTrue();
        bool[] results;
        try { results = await Task.WhenAll(parallel.Select(path => InstanceClient.TryForwardAsync(scope.Identity, new LaunchRequest(path), Budget))); }
        finally { ThreadPool.SetMinThreads(workers, completions); }
        results.All(static result => result).Test().BeTrue();
        var delivered = received.Snapshot().Skip(sequential.Length).ToArray();
        delivered.Length.Test().Be(10);
        string.Join("|", delivered.Order(StringComparer.Ordinal)).Test().Be(string.Join("|", parallel.Order(StringComparer.Ordinal)));
    }

    [Test]
    public async Task ForwardingWithoutAnOwnerFailsFast()
    {
        using var scope = new InstanceScope();
        var clock = Stopwatch.StartNew();

        (await InstanceClient.TryForwardAsync(scope.Identity, new LaunchRequest(scope.Directory), Budget)).Test().BeFalse();

        // A missing channel is only retried for the start-up window, well inside the 1 s budget.
        clock.Elapsed.TotalMilliseconds.Test().BeLessThan((InstanceClient.StartupWindow + TimeSpan.FromMilliseconds(300)).TotalMilliseconds);
    }

    [Test]
    public async Task ForwardWaitsForAnOwnerThatIsStillStarting()
    {
        using var scope = new InstanceScope();
        scope.Track(InstanceLock.TryAcquire(scope.Identity)).Test().NotBeNull();
        var received = new Inbox();
        var starting = Task.Run(async () =>
        {
            await Task.Delay(100);
            var server = InstanceServer.Start(scope.Identity);
            server.Attach(received.Add);
            return server;
        });
        try
        {
            SingleInstance.Begin(["."], scope.Directory, scope.Identity, Budget).Role.Test().Be(SingleInstanceRole.Forwarded);
        }
        finally { scope.Track(await starting); }

        received.Joined().Test().Be(scope.Directory);
    }

    [Test]
    public void UnixRuntimeDirectoryIsPrivateToTheUser()
    {
        var root = Path.GetFullPath(Path.GetTempPath());
        var runtime = Path.Combine(root, "xdg-runtime");
        var home = Path.Combine(root, "home");
        var cache = Path.Combine(home, ".cache", "treesi", "run");

        InstanceIdentity.UnixRuntimeDirectory(runtime, home).Test().Be(Path.Combine(runtime, "treesi"));
        InstanceIdentity.UnixRuntimeDirectory(null, home).Test().Be(cache);
        InstanceIdentity.UnixRuntimeDirectory("", home).Test().Be(cache);
        InstanceIdentity.UnixRuntimeDirectory("relative/run", home).Test().Be(cache);
        Action noHome = () => InstanceIdentity.UnixRuntimeDirectory(null, null);
        noHome.Test().Throw<IOException>();
        Action relativeHome = () => InstanceIdentity.UnixRuntimeDirectory(null, "relative/home");
        relativeHome.Test().Throw<IOException>();
    }

    [Test]
    [Platform(Exclude = "Win")]
    [UnsupportedOSPlatform("windows")]
    public void CurrentIdentityUsesThePrivateRuntimeDirectory()
    {
        var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        var home = Environment.GetEnvironmentVariable("HOME");
        var expected = !string.IsNullOrEmpty(runtime) && Path.IsPathFullyQualified(runtime)
            ? Path.Combine(runtime, "treesi")
            : Path.Combine(home!, ".cache", "treesi", "run");

        var identity = InstanceIdentity.Current();

        identity.RuntimeDirectory.Test().Be(expected);
        System.Text.Encoding.UTF8.GetByteCount(identity.SocketPath).Test().BeLessThanOrEqualTo(InstanceIdentity.MaximumSocketPathBytes);
    }

    [Test]
    public async Task HungOwnerFallsBackWithinTheBudget()
    {
        using var scope = new InstanceScope();
        using var stop = new CancellationTokenSource();
        var listener = scope.Track(RawListener.Start(scope.Identity, stop.Token));
        try
        {
            var clock = Stopwatch.StartNew();
            (await InstanceClient.TryForwardAsync(scope.Identity, new LaunchRequest(scope.Directory), Budget)).Test().BeFalse();
            clock.Elapsed.TotalMilliseconds.Test().BeLessThan(1500d);
        }
        finally { await stop.CancelAsync(); }
    }

    [Test]
    public async Task MalformedFramesAreDroppedWithoutBlockingTheNextClient()
    {
        using var scope = new InstanceScope();
        var server = scope.Track(InstanceServer.Start(scope.Identity));
        var received = new Inbox();
        server.Attach(received.Add);

        (await SendRawAsync(scope.Identity, Enumerable.Repeat((byte)'a', 9000).ToArray())).Test().Be("");
        (await InstanceClient.TryForwardAsync(scope.Identity, new LaunchRequest(scope.Directory), Budget)).Test().BeTrue();

        received.Joined().Test().Be(scope.Directory);
    }

    [Test]
    public async Task PendingRequestsAreCappedBeforeAttach()
    {
        using var scope = new InstanceScope();
        var server = scope.Track(InstanceServer.Start(scope.Identity));
        var paths = Enumerable.Range(0, InstanceServer.MaximumPending + 1).Select(index => Path.Combine(scope.Directory, "q" + index)).ToArray();

        foreach (var path in paths[..InstanceServer.MaximumPending])
            (await InstanceClient.TryForwardAsync(scope.Identity, new LaunchRequest(path), Budget)).Test().BeTrue();
        (await InstanceClient.TryForwardAsync(scope.Identity, new LaunchRequest(paths[^1]), Budget)).Test().BeFalse();
        var received = new Inbox();
        server.Attach(received.Add);

        received.Joined().Test().Be(string.Join("|", paths[..InstanceServer.MaximumPending]));
    }

    [Test]
    public async Task AcknowledgementWaitsUntilTheReceiverTakesTheRequest()
    {
        using var scope = new InstanceScope();
        var server = scope.Track(InstanceServer.Start(scope.Identity));
        var taken = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        LaunchHandoff? arrived = null;
        server.Attach(handoff => { Volatile.Write(ref arrived, handoff); return taken.Task; });

        var forward = InstanceClient.TryForwardAsync(scope.Identity, new LaunchRequest(scope.Directory), Budget);
        await WaitUntil(() => Volatile.Read(ref arrived) is not null);
        await Task.Delay(100);
        forward.IsCompleted.Test().BeFalse();
        arrived!.TryTake().Test().BeTrue();
        taken.SetResult();

        (await forward).Test().BeTrue();
        arrived.Request.Path.Test().Be(scope.Directory);
    }

    [Test]
    public async Task HungReceiverIsNotAcknowledgedAndCannotTakeTheRequestLater()
    {
        using var scope = new InstanceScope();
        var server = scope.Track(InstanceServer.Start(scope.Identity));
        var never = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        LaunchHandoff? arrived = null;
        server.Attach(handoff => { Volatile.Write(ref arrived, handoff); return never.Task; });

        var clock = Stopwatch.StartNew();
        (await InstanceClient.TryForwardAsync(scope.Identity, new LaunchRequest(scope.Directory), Budget)).Test().BeFalse();
        clock.Elapsed.TotalMilliseconds.Test().BeLessThan(1500d);

        // The client has opened its own window, so a receiver that wakes up later must not open the folder again.
        await WaitUntil(() => Volatile.Read(ref arrived) is { IsAbandoned: true });
        arrived!.TryTake().Test().BeFalse();
    }

    [Test]
    public async Task ReceiverThatDeclinesTheRequestIsNotAcknowledged()
    {
        using var scope = new InstanceScope();
        var server = scope.Track(InstanceServer.Start(scope.Identity));
        server.Attach(static _ => Task.CompletedTask);

        (await InstanceClient.TryForwardAsync(scope.Identity, new LaunchRequest(scope.Directory), Budget)).Test().BeFalse();
    }

    [Test]
    public void StartupFailuresInTheChannelFallBackToStandalone()
    {
        using var scope = new InstanceScope();
        var unusable = new InstanceIdentity("bad\0key", scope.Directory);
        var lockFailure = scope.Track(SingleInstance.Begin(["."], scope.Directory, unusable, Budget));
        lockFailure.Role.Test().Be(SingleInstanceRole.Standalone);
        lockFailure.Request.Path.Test().Be(scope.Directory);

        var serverFailure = scope.Track(SingleInstance.Begin(["."], scope.Directory, scope.Identity, Budget,
            static _ => throw new InvalidOperationException("Injected channel failure.")));
        serverFailure.Role.Test().Be(SingleInstanceRole.Standalone);
        serverFailure.Server.Test().BeNull();
        serverFailure.Lock.Test().BeNull();
        // The lock was released, so a later launch can own a working channel.
        scope.Track(InstanceLock.TryAcquire(scope.Identity)).Test().NotBeNull();
    }

    [Test]
    public async Task SilentClientIsDisconnectedAtTheReadDeadline()
    {
        using var scope = new InstanceScope();
        var server = scope.Track(InstanceServer.Start(scope.Identity));
        var received = new Inbox();
        server.Attach(received.Add);

        (await SendRawAsync(scope.Identity, [])).Test().Be("");
        (await InstanceClient.TryForwardAsync(scope.Identity, new LaunchRequest(scope.Directory), Budget)).Test().BeTrue();

        received.Joined().Test().Be(scope.Directory);
    }

    [Test]
    public void BeginChoosesOwnerForwardedOrStandalone()
    {
        using var scope = new InstanceScope();
        var cwd = scope.Directory;

        var owner = scope.Track(SingleInstance.Begin(["."], cwd, scope.Identity, Budget));
        owner.Role.Test().Be(SingleInstanceRole.Owner);
        owner.Request.Path.Test().Be(cwd);
        var received = new Inbox();
        owner.Server!.Attach(received.Add);

        var second = scope.Track(SingleInstance.Begin(["."], cwd, scope.Identity, Budget));
        second.Role.Test().Be(SingleInstanceRole.Forwarded);
        received.Joined().Test().Be(cwd);

        owner.Server.Dispose();
        var clock = Stopwatch.StartNew();
        var orphaned = scope.Track(SingleInstance.Begin(["."], cwd, scope.Identity, Budget));
        orphaned.Role.Test().Be(SingleInstanceRole.Standalone);
        clock.Elapsed.TotalMilliseconds.Test().BeLessThan(1500d);

        scope.Track(SingleInstance.Begin(["."], cwd, null, Budget)).Role.Test().Be(SingleInstanceRole.Standalone);
    }

    [Test]
    public void ClaimingAnUnownedInstanceIsCheap()
    {
        using var warmUp = new InstanceScope();
        warmUp.Track(SingleInstance.Begin(["."], warmUp.Directory, warmUp.Identity, Budget)).Role.Test().Be(SingleInstanceRole.Owner);
        using var scope = new InstanceScope();

        var clock = Stopwatch.StartNew();
        var start = scope.Track(SingleInstance.Begin(["."], scope.Directory, scope.Identity, Budget));
        clock.Stop();

        start.Role.Test().Be(SingleInstanceRole.Owner);
        clock.Elapsed.TotalMilliseconds.Test().BeLessThan(50d);
    }

    [Test]
    [Platform(Exclude = "Win")]
    [UnsupportedOSPlatform("windows")]
    public void SocketAndDirectoryAreOwnerOnly()
    {
        using var scope = new InstanceScope();
        scope.Track(SingleInstance.Begin(["."], scope.Directory, scope.Identity, Budget)).Role.Test().Be(SingleInstanceRole.Owner);

        File.GetUnixFileMode(scope.Directory).Test().Be(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        File.GetUnixFileMode(scope.Identity.SocketPath).Test().Be(UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    [Test]
    [Platform(Exclude = "Win")]
    [UnsupportedOSPlatform("windows")]
    public async Task StaleSocketFromACrashedOwnerIsReplaced()
    {
        using var scope = new InstanceScope();
        await File.WriteAllTextAsync(scope.Identity.SocketPath, "stale");

        var owner = scope.Track(SingleInstance.Begin(["."], scope.Directory, scope.Identity, Budget));
        owner.Role.Test().Be(SingleInstanceRole.Owner);
        var received = new Inbox();
        owner.Server!.Attach(received.Add);

        (await InstanceClient.TryForwardAsync(scope.Identity, new LaunchRequest(scope.Directory), Budget)).Test().BeTrue();
        received.Joined().Test().Be(scope.Directory);
    }

    [Test]
    [Platform(Exclude = "Win")]
    [UnsupportedOSPlatform("windows")]
    public void UnsafeRuntimeDirectoryDisablesTheChannel()
    {
        using var scope = new InstanceScope();
        File.SetUnixFileMode(scope.Directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);

        var start = scope.Track(SingleInstance.Begin(["."], scope.Directory, scope.Identity, Budget));

        start.Role.Test().Be(SingleInstanceRole.Standalone);
        File.Exists(scope.Identity.SocketPath).Test().BeFalse();
    }

    // Sends raw bytes the way a hostile local client could, and returns whatever the owner replies before closing.
    private static async Task<string> SendRawAsync(InstanceIdentity identity, byte[] payload)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var stream = await RawConnectAsync(identity, timeout.Token);
        try
        {
            await stream.WriteAsync(payload, timeout.Token);
            await stream.FlushAsync(timeout.Token);
        }
        catch (IOException) { }
        var reply = new MemoryStream();
        var buffer = new byte[64];
        try
        {
            int read;
            while ((read = await stream.ReadAsync(buffer, timeout.Token)) > 0) reply.Write(buffer, 0, read);
        }
        catch (IOException) { }
        return Encoding.UTF8.GetString(reply.ToArray());
    }

    private static async Task<Stream> RawConnectAsync(InstanceIdentity identity, CancellationToken token)
    {
        if (OperatingSystem.IsWindows())
        {
            var pipe = new NamedPipeClientStream(".", identity.ChannelName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(token);
            return pipe;
        }
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await socket.ConnectAsync(new UnixDomainSocketEndPoint(identity.SocketPath), token);
        return new NetworkStream(socket, ownsSocket: true);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 300 && !condition(); attempt++) await Task.Delay(10);
        condition().Test().BeTrue();
    }

    private sealed class Inbox
    {
        private readonly List<string?> paths = [];
        public Task Add(LaunchHandoff handoff)
        {
            if (handoff.TryTake()) lock (paths) paths.Add(handoff.Request.Path);
            return Task.CompletedTask;
        }
        public string?[] Snapshot() { lock (paths) return [.. paths]; }
        public string Joined() => string.Join("|", Snapshot());
    }

    // A listener on the owner's channel that accepts and then never answers, like a hung owner.
    private sealed class RawListener : IDisposable
    {
        private readonly IDisposable endpoint;
        private readonly List<IDisposable> connections = [];
        private Task accepting = Task.CompletedTask;

        private RawListener(IDisposable endpoint) => this.endpoint = endpoint;

        public static RawListener Start(InstanceIdentity identity, CancellationToken token)
        {
            if (OperatingSystem.IsWindows())
            {
                var pipe = new NamedPipeServerStream(identity.ChannelName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                var pipeListener = new RawListener(pipe);
                pipeListener.accepting = AcceptPipeAsync(pipe, token);
                return pipeListener;
            }
            var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            socket.Bind(new UnixDomainSocketEndPoint(identity.SocketPath));
            socket.Listen(4);
            var socketListener = new RawListener(socket);
            socketListener.accepting = socketListener.AcceptSocketsAsync(socket, token);
            return socketListener;
        }

        private static async Task AcceptPipeAsync(NamedPipeServerStream pipe, CancellationToken token)
        {
            try { await pipe.WaitForConnectionAsync(token); await Task.Delay(Timeout.Infinite, token); }
            catch (OperationCanceledException) { }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
        }

        private async Task AcceptSocketsAsync(Socket socket, CancellationToken token)
        {
            try
            {
                while (true)
                {
                    var connection = await socket.AcceptAsync(token);
                    lock (connections) connections.Add(connection);
                }
            }
            catch (OperationCanceledException) { }
            catch (SocketException) { }
            catch (ObjectDisposedException) { }
        }

        public void Dispose()
        {
            endpoint.Dispose();
            try { accepting.Wait(TimeSpan.FromSeconds(5)); } catch (AggregateException) { }
            lock (connections) foreach (var connection in connections) connection.Dispose();
        }
    }

    // A private runtime directory and a fresh key per test, so nothing collides with a real Treesi or another test.
    private sealed class InstanceScope : IDisposable
    {
        private readonly List<IDisposable> owned = [];

        public InstanceScope()
        {
            var directory = System.IO.Directory.CreateTempSubdirectory("treesi-instance-");
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(directory.FullName, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory = directory.FullName;
            Identity = new InstanceIdentity("t" + Guid.NewGuid().ToString("N")[..15], Directory);
        }

        public string Directory { get; }
        public InstanceIdentity Identity { get; }

        public T Track<T>(T value)
        {
            switch (value)
            {
                case SingleInstanceStart start:
                    if (start.Server is not null) owned.Add(start.Server);
                    if (start.Lock is not null) owned.Add(start.Lock);
                    break;
                case IDisposable disposable:
                    owned.Add(disposable);
                    break;
            }
            return value;
        }

        public void Dispose()
        {
            try
            {
                for (var index = owned.Count - 1; index >= 0; index--) owned[index].Dispose();
            }
            finally
            {
                try { System.IO.Directory.Delete(Directory, recursive: true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
