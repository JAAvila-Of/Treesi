namespace Treesi.Desktop.Launch;

internal enum SingleInstanceRole
{
    /// <summary>This process holds the lock and serves the channel.</summary>
    Owner,
    /// <summary>The running owner acknowledged the request; this process should exit.</summary>
    Forwarded,
    /// <summary>No usable channel; this process opens its own window.</summary>
    Standalone,
}

/// <summary>The outcome of the startup check. The caller keeps <see cref="Lock"/> and <see cref="Server"/> alive until exit.</summary>
internal sealed record SingleInstanceStart(SingleInstanceRole Role, LaunchRequest Request, InstanceServer? Server, IDisposable? Lock);

/// <summary>Decides at startup whether this process owns the Treesi instance, forwards to it, or runs on its own.</summary>
internal static class SingleInstance
{
    public static readonly TimeSpan ForwardBudget = TimeSpan.FromSeconds(1);

    public static SingleInstanceStart Begin(IReadOnlyList<string> arguments, string workingDirectory, InstanceIdentity? identity, TimeSpan budget) =>
        Begin(arguments, workingDirectory, identity, budget, InstanceServer.Start);

    internal static SingleInstanceStart Begin(IReadOnlyList<string> arguments, string workingDirectory, InstanceIdentity? identity, TimeSpan budget,
        Func<InstanceIdentity, InstanceServer> startServer)
    {
        var request = BuildRequest(arguments, workingDirectory);
        if (identity is null) return new SingleInstanceStart(SingleInstanceRole.Standalone, request, null, null);

        IDisposable? held = null;
        try
        {
            held = InstanceLock.TryAcquire(identity);
            // A free lock means no owner exists, so no connection is attempted.
            if (held is not null) return new SingleInstanceStart(SingleInstanceRole.Owner, request, startServer(identity), held);
        }
        catch (Exception)
        {
            // Startup never fails because of the channel. Releasing the lock lets a later launch own a working channel.
            Release(held);
            return new SingleInstanceStart(SingleInstanceRole.Standalone, request, null, null);
        }

        var forwarded = InstanceClient.TryForwardAsync(identity, request, budget).GetAwaiter().GetResult();
        return new SingleInstanceStart(forwarded ? SingleInstanceRole.Forwarded : SingleInstanceRole.Standalone, request, null, null);
    }

    private static void Release(IDisposable? held)
    {
        try { held?.Dispose(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    // An argument that cannot become a path is treated as no argument, so it never reaches the owner or the window.
    private static LaunchRequest BuildRequest(IReadOnlyList<string> arguments, string workingDirectory)
    {
        try { return LaunchRequest.FromArguments(arguments, workingDirectory); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or IOException)
        {
            return new LaunchRequest((string?)null);
        }
    }
}
