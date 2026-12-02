using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Application;
using Treesi.Desktop.Appearance;
using Treesi.Desktop.Diagnostics;
using Treesi.Domain;

namespace Treesi.Desktop.Tests;

[TestFixture]
public sealed class UnhandledErrorGuardTests
{
    private static string TemporaryLog() => Path.Combine(Path.GetTempPath(), "treesi-errors-" + Guid.NewGuid().ToString("N"), "errors.log");

    [Test]
    public void TheLogKeepsEachReportAndRotatesWhenItGrowsTooLarge()
    {
        var path = TemporaryLog();
        try
        {
            var log = new TextErrorLog(path, maximumBytes: 2048);
            log.Write(new ErrorReport(DateTimeOffset.UnixEpoch, "interface", "System.InvalidOperationException", "first failure", "at Somewhere()"));
            File.ReadAllText(path).Contains("first failure", StringComparison.Ordinal).Test().BeTrue();
            for (var index = 0; index < 40; index++)
                log.Write(new ErrorReport(DateTimeOffset.UnixEpoch, "interface", "System.InvalidOperationException", $"failure {index}", new string('x', 100)));
            (new FileInfo(path).Length <= 2048).Test().BeTrue();
            File.Exists(path + ".1").Test().BeTrue();
            File.ReadAllText(path).Contains("failure 39", StringComparison.Ordinal).Test().BeTrue();
        }
        finally { Directory.Delete(Path.GetDirectoryName(path)!, recursive: true); }
    }

    [Test]
    public void RepeatsAreCountedInsteadOfFloodingTheLogAndCancellationsAreIgnored()
    {
        var log = new MemoryLog();
        var guard = new ErrorReporter(log, () => DateTimeOffset.UnixEpoch);
        var reports = new List<ErrorReport>();
        guard.Reported += reports.Add;
        Exception Failure() { try { throw new InvalidOperationException("same failure"); } catch (Exception error) { return error; } }
        var first = Failure();
        guard.Report(first, "interface").Test().BeTrue();
        guard.Report(first, "interface").Test().BeTrue();
        log.Written.Count.Test().Be(1);
        reports.Count.Test().Be(2);
        reports[^1].Repeats.Test().Be(2);
        guard.Report(new OperationCanceledException(), "interface").Test().BeTrue();
        guard.Report(new AggregateException(new TaskCanceledException()), "task").Test().BeTrue();
        log.Written.Count.Test().Be(1);
        reports.Count.Test().Be(2);
    }

    [AvaloniaTest]
    public async Task AFailureInAnInterfaceActionKeepsTheWindowOpenAndSaysSo()
    {
        var log = new MemoryLog();
        UnhandledErrorGuard.Install(log);
        var window = new MainWindow(new Inspector(), null, new ThemeController(Avalonia.Application.Current!, new Preferences()));
        try
        {
            window.Show(); await window.OpenRepositoryAsync(Root);
            Dispatcher.UIThread.Post(() => throw new InvalidOperationException("action failed unexpectedly"));
            Dispatcher.UIThread.RunJobs();
            Dispatcher.UIThread.RunJobs();
            log.Written.Single().Message.Test().Be("action failed unexpectedly");
            var notice = window.FindControl<Border>("ErrorNotice")!;
            notice.IsVisible.Test().BeTrue();
            window.FindControl<TextBlock>("ErrorNoticeText")!.Text!.Contains("kept running", StringComparison.Ordinal).Test().BeTrue();
            // The window still responds.
            window.FindControl<Button>("SearchEverywhereButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.FindControl<Border>("SearchEverywherePanel")!.IsVisible.Test().BeTrue();
            window.FindControl<Button>("DismissErrorNoticeButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            notice.IsVisible.Test().BeFalse();
        }
        finally { window.Close(); UnhandledErrorGuard.Install(null); }
    }

    private static readonly string Root = Path.Combine(Path.GetTempPath(), "treesi-error-guard");

    private sealed class MemoryLog : IErrorLog
    {
        public List<ErrorReport> Written { get; } = [];
        public string Location => "memory";
        public void Write(ErrorReport report) => Written.Add(report);
    }

    private sealed class Preferences : IThemePreferenceStore { public string? Load() => "dark"; public bool Save(string themeId) => true; }

    private sealed class Inspector : IInspectionService
    {
        public Task<RepositorySnapshot> InspectAsync(string path, CancellationToken cancellationToken = default) => Task.FromResult(new RepositorySnapshot(Root, null, []));
        public Task<FileDiff> DiffAsync(string repository, string path, Comparison comparison, CancellationToken cancellationToken = default, DiffOptions? options = null) =>
            Task.FromResult(new FileDiff(path, comparison, "", false, []));
    }
}
