using System.Text;
using Avalonia.Threading;

namespace Treesi.Desktop.Diagnostics;

/// <summary>An unexpected failure: when and where it happened, what it was, and how many times it repeated.</summary>
public sealed record ErrorReport(DateTimeOffset At, string Source, string Type, string Message, string Details, int Repeats = 1)
{
    public string Text => $"{At:yyyy-MM-dd HH:mm:ss zzz} [{Source}] {Type}: {Message}{Environment.NewLine}{Details}";
}

/// <summary>Keeps reports of unexpected failures where a person can find them.</summary>
public interface IErrorLog
{
    string Location { get; }
    void Write(ErrorReport report);
}

/// <summary>
/// Appends reports to a local text file. The file stays under <c>maximumBytes</c>: when the next report would pass the
/// limit, the current file becomes <c>.1</c>, replacing the older one. Writing never throws.
/// </summary>
public sealed class TextErrorLog(string? path = null, long maximumBytes = 1_048_576) : IErrorLog
{
    private readonly object _gate = new();
    public string Location { get; } = path ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Treesi", "logs", "errors.log");

    public void Write(ErrorReport report)
    {
        var entry = report.Text + Environment.NewLine + Environment.NewLine;
        var bytes = Encoding.UTF8.GetByteCount(entry);
        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(Location))!);
                if (File.Exists(Location) && new FileInfo(Location).Length + bytes > maximumBytes) File.Move(Location, Location + ".1", overwrite: true);
                File.AppendAllText(Location, entry.Length > maximumBytes ? entry[..(int)maximumBytes] : entry, new UTF8Encoding(false));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }
}

/// <summary>
/// Turns unexpected exceptions into reports. Cancellations are expected and ignored. The same failure repeating within
/// ten seconds is counted rather than written again, so a failure that repeats on every frame cannot flood the log.
/// </summary>
public sealed class ErrorReporter(IErrorLog log, Func<DateTimeOffset> now)
{
    private static readonly TimeSpan RepeatWindow = TimeSpan.FromSeconds(10);
    private readonly object _gate = new();
    private string? _lastSignature;
    private DateTimeOffset _lastAt;
    private int _repeats;

    public event Action<ErrorReport>? Reported;
    public IErrorLog Log => log;

    /// <returns>True when the failure was handled and the application can keep running.</returns>
    public bool Report(Exception error, string source)
    {
        if (IsCancellation(error)) return true;
        var at = now();
        var signature = error.GetType().FullName + "|" + error.StackTrace?.Split('\n').FirstOrDefault()?.Trim();
        ErrorReport report;
        lock (_gate)
        {
            var repeat = signature == _lastSignature && at - _lastAt <= RepeatWindow;
            _repeats = repeat ? _repeats + 1 : 1;
            _lastSignature = signature; _lastAt = at;
            report = new(at, source, error.GetType().FullName ?? error.GetType().Name, error.Message, error.ToString(), _repeats);
            if (!repeat) log.Write(report);
        }
        Reported?.Invoke(report);
        return true;
    }

    private static bool IsCancellation(Exception error) => error switch
    {
        OperationCanceledException => true,
        AggregateException aggregate => aggregate.Flatten().InnerExceptions.All(IsCancellation),
        _ => false
    };
}

/// <summary>
/// The application's safety net. A failure in an interface action or an unobserved background task is reported and
/// handled, so the window stays open; a fatal failure outside the interface is still recorded before the process ends.
/// </summary>
public static class UnhandledErrorGuard
{
    private static ErrorReporter? _reporter;
    private static bool _hooked;

    /// <summary>Raised for every handled report, possibly from a background thread.</summary>
    public static event Action<ErrorReport>? Reported;

    public static string? LogLocation => _reporter?.Log.Location;

    /// <summary>Starts reporting to a log; <c>null</c> stops reporting, which leaves failures to the default behaviour.</summary>
    public static void Install(IErrorLog? log)
    {
        _reporter = log is null ? null : new ErrorReporter(log, () => DateTimeOffset.Now);
        if (_reporter is not null) _reporter.Reported += report => Reported?.Invoke(report);
        if (_hooked) return;
        _hooked = true;
        Dispatcher.UIThread.UnhandledException += (_, args) =>
        {
            if (_reporter?.Report(args.Exception, "interface") == true) args.Handled = true;
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            if (_reporter?.Report(args.Exception, "background task") == true) args.SetObserved();
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception error) _reporter?.Report(error, "fatal");
        };
    }
}
