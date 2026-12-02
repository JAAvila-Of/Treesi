using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Application;
using Treesi.Desktop.Appearance;
using Treesi.Desktop.Workspaces;
using Treesi.Domain;

namespace Treesi.Desktop.Tests;

[TestFixture]
public sealed class AnchoredModalTests
{
    private static readonly string Root = Path.Combine(Path.GetPathRoot(Path.GetTempPath())!, "modal-fixtures");
    private static readonly string[] Panels = ["HomeSurface", "WorkspacePickerPanel", "WorktreesPanel", "DiffOptionsPanel", "RevisionPanel", "CommitDetailsPanel", "OpenRecoveryNotice", "SettingsPanel"];
    private static T Get<T>(Window window, string name) where T : Control => window.FindControl<T>(name)!;
    private static void Click(Window window, string name) => Get<Button>(window, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void Frame(Window window, string? name = null)
    {
        using var frame = window.CaptureRenderedFrame();
        if (name is null || Environment.GetEnvironmentVariable("TREESI_RENDER_OUTPUT") is not { Length: > 0 } directory) return;
        Directory.CreateDirectory(directory); frame!.Save(Path.Combine(directory, name), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
    }
    private static MainWindow Create(string theme = "dark", IWorkspaceCatalogStore? catalog = null, IRepositoryProfileReader? profiles = null) =>
        new(new Inspector(), null, new ThemeController(Avalonia.Application.Current!, new ThemeStore(theme)), workspaceCatalog: catalog, profiles: profiles) { Width = 900, Height = 560 };

    [AvaloniaTest, TestCase("dark"), TestCase("light")]
    public async Task EveryModalUsesTheSameLayerDismissalAnimationAndBounds(string theme)
    {
        var window = Create(theme);
        try
        {
            window.Show(); await window.OpenRepositoryAsync(Root);
            foreach (var name in Panels)
            {
                var panel = Get<Border>(window, name); panel.IsVisible = true; Frame(window);
                await window.PendingMotion.WaitAsync(TimeSpan.FromSeconds(5)); Frame(window);
                Panels.Count(candidate => Get<Control>(window, candidate).IsVisible).Test().Be(1);
                (panel.Parent == Get<Canvas>(window, "ModalLayer")).Test().BeTrue();
                panel.CornerRadius.Test().Be(new CornerRadius(18)); panel.Padding.Test().Be(new Thickness(20));
                var point = panel.TranslatePoint(default, window)!.Value;
                (point.X >= 7 && point.Y >= 7 && point.X + panel.Bounds.Width <= window.ClientSize.Width - 7 && point.Y + panel.Bounds.Height <= window.ClientSize.Height - 7).Test().BeTrue();
                panel.GetVisualDescendants().OfType<Button>().Any(button => button.Content is string label && label is "×" or "Close" or "Cancel").Test().BeFalse();
                ModalTestActions.Dismiss(window); panel.IsVisible.Test().BeFalse(); Get<Control>(window, "ModalOutside").IsVisible.Test().BeFalse();
            }
            foreach (var (buttonName, panelName) in new[] { ("WorkspacePickerButton", "WorkspacePickerPanel"), ("SettingsButton", "SettingsPanel"), ("NewRepositoryTabButton", "HomeSurface") })
            {
                Click(window, buttonName); Frame(window); await window.PendingMotion.WaitAsync(TimeSpan.FromSeconds(5)); Frame(window);
                var anchor = Get<Button>(window, buttonName); var panel = Get<Control>(window, panelName);
                var anchorPoint = anchor.TranslatePoint(default, window)!.Value;
                (Math.Abs(panel.TranslatePoint(default, window)!.Value.Y - anchorPoint.Y - anchor.Bounds.Height - 6) <= 1).Test().BeTrue();
                ModalTestActions.Dismiss(window); anchor.IsFocused.Test().BeTrue();
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task WorkspaceDraftsSaveWithEnterCancelWithEscapeAndApplyOnlyWhenOpened()
    {
        var store = new CatalogStore(); var window = Create(catalog: store);
        try
        {
            window.Show(); await window.OpenRepositoryAsync(Root);
            Click(window, "WorkspacePickerButton"); Click(window, "NewWorkspaceGroupButton"); Frame(window);
            TextBox Editor() => Get<ListBox>(window, "WorkspaceGroupsList").GetVisualDescendants().OfType<TextBox>().Single(item => item.IsEffectivelyVisible);
            Editor().IsFocused.Test().BeTrue();
            Editor().Text = "Discard me"; Editor().RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            store.Document.Workspaces.Count.Test().Be(0); Get<Control>(window, "WorkspacePickerPanel").IsVisible.Test().BeTrue();
            Click(window, "NewWorkspaceGroupButton"); Frame(window);
            Editor().Text = "Studio"; Editor().RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            store.Document.Workspaces.Single().Name.Test().Be("Studio"); store.Document.SelectedWorkspaceId.Test().BeNull();
            Get<TextBlock>(window, "WorkspacePickerCaption").Text.Test().Be("Recent repositories");
            Click(window, "AddCurrentWorkspaceRepositoryButton"); Click(window, "OpenWorkspaceRepositoryButton"); await window.PendingInspection;
            Get<TextBlock>(window, "WorkspacePickerCaption").Text.Test().Be("Studio"); store.Document.SelectedWorkspaceId.Test().Be(store.Document.Workspaces.Single().Id);
            Click(window, "WorkspacePickerButton"); Get<ListBox>(window, "WorkspaceGroupsList").SelectedIndex = 0;
            Get<TextBlock>(window, "WorkspacePickerCaption").Text.Test().Be("Studio"); ModalTestActions.Dismiss(window);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task LateOpeningCannotOverwriteANewerAppliedWorkspaceForTheSameRepository()
    {
        var first = new LocalWorkspace(Guid.NewGuid(), "First", [Root + "-other"]);
        var second = new LocalWorkspace(Guid.NewGuid(), "Second", [Root + "-other"]);
        var store = new CatalogStore { Document = new([first, second]) }; var inspector = new Inspector();
        var window = new MainWindow(inspector, null, new ThemeController(Avalonia.Application.Current!, new ThemeStore("dark")), workspaceCatalog: store);
        try
        {
            window.Show(); await window.OpenRepositoryAsync(Root);
            inspector.Delayed = new();
            Click(window, "WorkspacePickerButton"); Get<ListBox>(window, "WorkspaceGroupsList").SelectedIndex = 1;
            Click(window, "OpenWorkspaceRepositoryButton"); var pending = window.PendingInspection;
            Click(window, "WorkspacePickerButton"); Get<ListBox>(window, "WorkspaceGroupsList").SelectedIndex = 2;
            Click(window, "OpenWorkspaceRepositoryButton"); await window.PendingInspection;
            Get<TextBlock>(window, "WorkspacePickerCaption").Text.Test().Be("Second");
            inspector.Delayed.SetResult(new("sample.txt", Comparison.WorkingTree, "-old\n+new", false, [])); await pending;
            Get<TextBlock>(window, "WorkspacePickerCaption").Text.Test().Be("Second"); store.Document.SelectedWorkspaceId.Test().Be(second.Id);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task RepositoryRowsHaveProfilesAndThePlusImmediatelyFollowsTheTabs()
    {
        var store = new CatalogStore { Document = new([new(Guid.NewGuid(), "Studio", [Root])]) };
        var window = Create(catalog: store, profiles: new Profiles());
        try
        {
            window.Show(); await window.OpenRepositoryAsync(Root); await window.OpenRepositoryAsync(Root + "-other");
            Get<CheckBox>(window, "ReduceMotionToggle").IsChecked = true;
            Frame(window);
            var tabs = Get<TabStrip>(window, "RepositoryTabs"); var add = Get<Button>(window, "NewRepositoryTabButton");
            (Math.Abs(add.TranslatePoint(default, window)!.Value.X - tabs.TranslatePoint(default, window)!.Value.X - tabs.Bounds.Width) <= 6).Test().BeTrue();
            tabs.Items.Cast<RepositoryTab>().All(tab => tab.Avatar.Length > 0).Test().BeTrue();
            Click(window, "WorkspacePickerButton"); Get<ListBox>(window, "WorkspaceGroupsList").SelectedIndex = 1; await window.PendingProfiles;
            var choice = (WorkspaceRepositoryChoice)Get<ListBox>(window, "WorkspaceRepositoriesList").Items[0]!;
            choice.Technologies.Count.Test().Be(3); choice.Avatar.Length.Test().BeGreaterThan(0);
            Frame(window, "workspace-profiles.png"); ModalTestActions.Dismiss(window);
            Click(window, "SettingsButton"); Frame(window, "settings-general.png");
            Get<ComboBox>(window, "ThemeSelector").IsEffectivelyVisible.Test().BeTrue();
            Get<ListBox>(window, "SettingsGroups").SelectedIndex = 1; Frame(window, "settings-graphics.png");
            Get<ComboBox>(window, "ThemeSelector").IsEffectivelyVisible.Test().BeFalse();
        }
        finally { window.Close(); }
    }

    private sealed class ThemeStore(string theme) : IThemePreferenceStore { public string? Load() => theme; public bool Save(string value) => true; }
    private sealed class CatalogStore : IWorkspaceCatalogStore
    {
        public WorkspaceCatalogDocument Document = WorkspaceCatalogDocument.Empty;
        public WorkspaceCatalogLoad Load() => new(Document);
        public bool Save(WorkspaceCatalogDocument document) { Document = document; return true; }
    }
    private sealed class Profiles : IRepositoryProfileReader
    {
        public Task<RepositoryProfile> ReadAsync(string root, CancellationToken cancellationToken = default) => Task.FromResult(new RepositoryProfile([new("svelte", "Svelte"), new("typescript", "TypeScript"), new("javascript", "JavaScript")]));
    }
    private sealed class Inspector : IInspectionService
    {
        public TaskCompletionSource<FileDiff>? Delayed;
        public Task<RepositorySnapshot> InspectAsync(string path, CancellationToken cancellationToken = default) => Task.FromResult(new RepositorySnapshot(path.Replace('\\', '/') + "/", "sample.txt", [new("sample.txt", null, ".", "M")]));
        public Task<FileDiff> DiffAsync(string repository, string path, Comparison comparison, CancellationToken cancellationToken = default, DiffOptions? options = null) => Delayed?.Task ?? Task.FromResult(new FileDiff(path, comparison, "-old\n+new", false, []));
    }
}
