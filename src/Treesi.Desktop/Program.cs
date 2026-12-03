using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Win32;
using Treesi.Application;
using Treesi.Git;
using Treesi.Desktop.Appearance;
using Treesi.Desktop.Launch;
using Treesi.Desktop.Workspaces;

namespace Treesi.Desktop;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        var start = SingleInstance.Begin(args, Environment.CurrentDirectory, TryCurrentIdentity(), SingleInstance.ForwardBudget);
        // The running window owns the request now; this process exits before any graphics work.
        if (start.Role == SingleInstanceRole.Forwarded) return;
        var graphics = OperatingSystem.IsWindows() ? new GraphicsPreferences(new JsonGraphicsPreferenceStore()) : null;
        var builder = AppBuilder.Configure(() => new App(graphics, start)).UsePlatformDetect();
        if (OperatingSystem.IsWindows() && graphics!.UseSoftware(WindowsGraphicsProbe.HasHardwareAdapter))
            builder.With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.Software] });
        builder.StartWithClassicDesktopLifetime(start.Request.Path is { } path ? [path] : []);
        // The lock lives as long as the process; collecting it early would let a second owner start.
        GC.KeepAlive(start);
    }

    private static InstanceIdentity? TryCurrentIdentity()
    {
        try { return InstanceIdentity.Current(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }
}

public sealed class App : Avalonia.Application
{
    private readonly GraphicsPreferences? _graphics;
    private readonly SingleInstanceStart? _instance;
    public App() { }
    internal App(GraphicsPreferences? graphics, SingleInstanceStart? instance) { _graphics = graphics; _instance = instance; }
    private ThemeController? _appearance;
    public override void Initialize()
    {
        DesktopStyling.Install(this);
        _appearance = new ThemeController(this, new JsonThemePreferenceStore());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        // From here on, an unexpected failure in the interface is recorded and reported instead of closing the application.
        Diagnostics.UnhandledErrorGuard.Install(new Diagnostics.TextErrorLog());
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var git = new GitInspector(lineEndings: GitLineEndings.ReadUserDefaults());
            desktop.MainWindow = new MainWindow(new InstrumentedInspectionService(new InspectionService(git)), desktop.Args?.FirstOrDefault(), _appearance!, new JsonMotionPreferenceStore(), new JsonWorkspaceHistoryStore(), new InstrumentedRevisionService(new RevisionService(git)), new InstrumentedHistoryService(new HistoryService(git)), new JsonWorkspaceCatalogStore(), new InstrumentedGraphService(new GraphService(git)), new InstrumentedWorktreeService(new WorktreeService(git)), _graphics, new LocalRepositoryProfileReader(), showStartupSplash: true, comparisonHistory: new InstrumentedComparisonHistoryService(new ComparisonHistoryService(git)), recentChanges: new InstrumentedRecentChangesReader(git), activitySource: new FileSystemActivitySource(), repositoryFiles: git, writer: new RepositoryWriteService(git, git), sync: new RepositorySyncService(git, git), merge: new RepositoryMergeService(git), commitSearch: new InstrumentedCommitSearchService(new CommitSearchService(git)), searchPreferences: new JsonSearchPreferenceStore(), textSearch: new InstrumentedTextSearchService(new TextSearchService(git)), readingPreferences: new JsonReadingPreferenceStore(), worktreeWriter: new WorktreeWriteService(git));
            var window = (MainWindow)desktop.MainWindow;
            if (_instance?.Server is { } server) window.AttachInstanceServer(server);
            desktop.Exit += (_, _) =>
            {
                // The window's Closed handler has already stopped the server; disposing it again is harmless. The server goes
                // first: releasing the lock earlier would let a new owner bind a socket this disposal then deletes.
                _instance?.Server?.Dispose();
                _instance?.Lock?.Dispose();
            };
        }
        base.OnFrameworkInitializationCompleted();
    }
}
