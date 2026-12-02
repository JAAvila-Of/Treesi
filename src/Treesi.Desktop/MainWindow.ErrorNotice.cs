using Avalonia.Controls;
using Avalonia.Threading;
using Treesi.Desktop.Diagnostics;

namespace Treesi.Desktop;

/// <summary>A quiet notice that an unexpected failure was handled, with its details one click away.</summary>
public sealed partial class MainWindow
{
    private ErrorReport? _lastError;

    private void InitializeErrorNotice()
    {
        void Received(ErrorReport report) => Dispatcher.UIThread.Post(() => ShowErrorNotice(report));
        UnhandledErrorGuard.Reported += Received;
        Closed += (_, _) => UnhandledErrorGuard.Reported -= Received;
        Required<Button>("DismissErrorNoticeButton").Click += (_, _) => Required<Control>("ErrorNotice").IsVisible = false;
        Required<Button>("CopyErrorDetailsButton").Click += async (_, _) =>
        {
            if (_lastError is null || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
            try { await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(clipboard, _lastError.Text); _status.Text = "Error details copied"; }
            catch (Exception) { _status.Text = "The error details could not be copied"; }
        };
    }

    private void ShowErrorNotice(ErrorReport report)
    {
        if (_closed) return;
        _lastError = report;
        var notice = Required<Control>("ErrorNotice");
        var repeated = report.Repeats > 1 ? $" It happened {report.Repeats} times." : "";
        Required<TextBlock>("ErrorNoticeText").Text = "Something went wrong, but Treesi kept running. The details were saved to the error log." + repeated;
        ToolTip.SetTip(notice, UnhandledErrorGuard.LogLocation is { } location ? "Error log: " + location : null);
        if (!notice.IsVisible)
        {
            notice.IsVisible = true;
            _motion.Reveal(notice);
        }
    }
}
