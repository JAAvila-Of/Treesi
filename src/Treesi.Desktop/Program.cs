using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Win32;
using Treesi.Application;
using Treesi.Git;
using Treesi.Desktop.Appearance;
using Treesi.Desktop.Workspaces;

namespace Treesi.Desktop;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        var graphics = OperatingSystem.IsWindows() ? new GraphicsPreferences(new JsonGraphicsPreferenceStore()) : null;
        var builder = AppBuilder.Configure(() => new App(graphics)).UsePlatformDetect();
        if (OperatingSystem.IsWindows() && graphics!.UseSoftware(WindowsGraphicsProbe.HasHardwareAdapter))
            builder.With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.Software] });
        builder.StartWithClassicDesktopLifetime(args);
    }
}

public sealed class App : Avalonia.Application
{
    private readonly GraphicsPreferences? _graphics;
    public App() { }
    public App(GraphicsPreferences? graphics) => _graphics = graphics;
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
            desktop.MainWindow = new MainWindow(new InstrumentedInspectionService(new InspectionService(git)), desktop.Args?.FirstOrDefault(), _appearance!, new JsonMotionPreferenceStore(), new JsonWorkspaceHistoryStore(), new InstrumentedRevisionService(new RevisionService(git)), new InstrumentedHistoryService(new HistoryService(git)), new JsonWorkspaceCatalogStore(), new InstrumentedGraphService(new GraphService(git)), new InstrumentedWorktreeService(new WorktreeService(git)), _graphics, new LocalRepositoryProfileReader(), showStartupSplash: true, comparisonHistory: new InstrumentedComparisonHistoryService(new ComparisonHistoryService(git)), recentChanges: new InstrumentedRecentChangesReader(git), activitySource: new FileSystemActivitySource(), repositoryFiles: git, writer: new RepositoryWriteService(git, git), sync: new RepositorySyncService(git, git), merge: new RepositoryMergeService(git), commitSearch: new InstrumentedCommitSearchService(new CommitSearchService(git)), searchPreferences: new JsonSearchPreferenceStore(), textSearch: new InstrumentedTextSearchService(new TextSearchService(git)));
        }
        base.OnFrameworkInitializationCompleted();
    }
}
