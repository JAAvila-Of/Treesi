using Avalonia.Controls;
using Avalonia.Threading;
using Treesi.Desktop.Launch;

namespace Treesi.Desktop;

public sealed partial class MainWindow
{
    private const string UnacceptableLocationNotice = "Treesi could not open that location. Use a full local folder path.";
    private static readonly TimeSpan OpeningPoll = TimeSpan.FromMilliseconds(25);
    private readonly TaskCompletionSource _windowOpened = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task _externalQueue = Task.CompletedTask;

    // Registered after InitializeLoading, so PendingStartup is already assigned when a waiting request resumes.
    private void InitializeExternalLaunch()
    {
        Opened += (_, _) => _windowOpened.TrySetResult();
        // A window closed before it ever opened must not leave forwarded requests waiting forever.
        Closed += (_, _) => _windowOpened.TrySetResult();
    }

    /// <summary>Connects the instance channel to this window and stops it when the window closes.</summary>
    /// <remarks>
    /// A request is acknowledged only after the UI thread has taken it, so a hung window lets the launch open its own.
    /// Stopping the channel on close means a launch during shutdown opens its own window instead of being dropped.
    /// </remarks>
    internal void AttachInstanceServer(InstanceServer server)
    {
        ArgumentNullException.ThrowIfNull(server);
        Closed += (_, _) => server.Dispose();
        server.Attach(handoff => Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (!_closed && handoff.TryTake()) _ = OpenExternalAsync(handoff.Request);
        }).GetTask());
    }

    // The start-up path comes from outside the process too, so it follows the same rules as a forwarded request.
    private Task OpenLaunchPathAsync(string path)
    {
        if (LaunchPathRules.IsAcceptable(path)) return NamesFile(path) ? OpenWorkingRepositoryAsync(path) : OpenRepositoryAsync(path);
        ShowLocationNotice(UnacceptableLocationNotice);
        return Task.CompletedTask;
    }

    /// <summary>Opens a folder forwarded by another Treesi launch. The path is untrusted input and is validated here.</summary>
    /// <remarks>Requests run one at a time in arrival order, so a later launch never cancels an earlier one's opening.</remarks>
    internal Task OpenExternalAsync(LaunchRequest request)
    {
        // Called on the UI thread only; the chain and every continuation stay there.
        var next = OpenAfterAsync(_externalQueue, request);
        _externalQueue = next;
        return next;
    }

    private async Task OpenAfterAsync(Task previous, LaunchRequest request)
    {
        // A failed earlier request has already shown its own notice; it must not stop this one.
        await previous.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
        await OpenExternalNowAsync(request);
    }

    private async Task OpenExternalNowAsync(LaunchRequest request)
    {
        await _windowOpened.Task;
        // A failed start-up has already reported itself; it must not stop later launches.
        await PendingStartup.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
        if (_closed) return;
        BringToFront();
        if (request.Path is not { } path) return;
        if (!LaunchPathRules.IsAcceptable(path))
        {
            ShowLocationNotice(UnacceptableLocationNotice);
            return;
        }
        // Opening another folder cancels an opening in progress, so let a user-started one finish first.
        await WaitForOpeningAsync();
        if (_closed) return;
        if (FileDropBlocked || _writeBusy)
        {
            var trimmed = Path.TrimEndingDirectorySeparator(path);
            var name = Path.GetFileName(trimmed);
            if (name.Length == 0) name = trimmed;
            ShowLocationNotice(_writeBusy && !ReviewPanelOpen
                ? $"Treesi is finishing a change. Open {name} again in a moment."
                : $"Close the open panel, then open {name} again.");
            return;
        }
        if (FindRepositoryTab(path) is { } tab)
        {
            SelectRepositoryTab(tab); ActivateRepositoryTab(tab);
            return;
        }
        PendingInspection = OpenWorkspaceAsync(path, null, temporary: null, showGraph: !NamesFile(path));
        await PendingInspection;
    }

    // A specific file opens straight into its comparison, as a dropped file does; a folder starts in the graph.
    private static bool NamesFile(string path) => File.Exists(path);

    private async Task WaitForOpeningAsync()
    {
        while (_isOpeningWorkspace && !_closed)
        {
            // PendingInspection is usually the opening itself; when it is not, yield instead of spinning on a finished task.
            var pending = PendingInspection;
            if (!pending.IsCompleted) await pending.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
            else await Task.Delay(OpeningPoll);
        }
    }

    internal void BringToFront()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }
}
