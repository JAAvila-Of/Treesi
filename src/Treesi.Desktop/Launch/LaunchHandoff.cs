namespace Treesi.Desktop.Launch;

/// <summary>
/// One forwarded request on its way to the receiver. The receiver and the channel race to settle it exactly once:
/// the receiver takes it, or the channel abandons it when the deadline passes and the client opens its own window.
/// </summary>
internal sealed class LaunchHandoff(LaunchRequest request)
{
    private const int Pending = 0;
    private const int Taken = 1;
    private const int Abandoned = 2;
    private int state;

    public LaunchRequest Request { get; } = request ?? throw new ArgumentNullException(nameof(request));

    public bool IsTaken => Volatile.Read(ref state) == Taken;

    public bool IsAbandoned => Volatile.Read(ref state) == Abandoned;

    /// <summary>Claims the request for the receiver. Only the first claim succeeds; false means the client gave up, so the request must be dropped.</summary>
    public bool TryTake() => Interlocked.CompareExchange(ref state, Taken, Pending) == Pending;

    /// <summary>Withdraws a request the receiver has not taken yet. False means the receiver already took it.</summary>
    internal bool TryAbandon() => Interlocked.CompareExchange(ref state, Abandoned, Pending) == Pending;
}
