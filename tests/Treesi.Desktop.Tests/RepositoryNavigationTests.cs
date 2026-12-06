using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using JAAvila.FluentOperations;
using NUnit.Framework;
using Treesi.Application;
using Treesi.Desktop.Appearance;
using Treesi.Desktop.Workspaces;
using Treesi.Domain;

namespace Treesi.Desktop.Tests;

[TestFixture]
public sealed class RepositoryNavigationTests
{
    private static readonly string Root = Path.Combine(Path.GetPathRoot(Path.GetTempPath())!, "navigation-fixture");
    private static T Get<T>(Window window, string name) where T : Control => window.FindControl<T>(name)!;
    private static void Click(Window window, string name) => Get<Button>(window, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void Frame(Window window, string? name = null)
    {
        using var frame = window.CaptureRenderedFrame();
        if (name is null || Environment.GetEnvironmentVariable("TREESI_RENDER_OUTPUT") is not { Length: > 0 } output) return;
        Directory.CreateDirectory(output); frame!.Save(Path.Combine(output, name), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
    }
    private static MainWindow Create(Store store, string theme = "dark", IRepositoryFolderPicker? picker = null) => new(new Inspector(), null, new ThemeController(Avalonia.Application.Current!, new Themes(theme)), workspaceCatalog: store, folderPicker: picker) { Width = 900, Height = 560 };

    [AvaloniaTest, TestCase("dark"), TestCase("light")]
    public void EmptyStartupInvitesWithoutOpeningAModalAndCreationCanBeSkipped(string theme)
    {
        var store = new Store(); var window = Create(store, theme);
        try
        {
            window.Show(); Frame(window, "startup-" + theme + ".png");
            Get<Control>(window, "RepositoryEmptyState").IsVisible.Test().BeTrue();
            Get<Control>(window, "WorkspaceInvitation").IsVisible.Test().BeTrue();
            Get<Control>(window, "HomeSurface").IsVisible.Test().BeFalse();
            Get<Control>(window, "ModalOutside").IsVisible.Test().BeFalse();
            Click(window, "SkipWorkspaceInvitationButton");
            Get<Control>(window, "WorkspaceInvitation").IsVisible.Test().BeFalse(); store.Document.Workspaces.Count.Test().Be(0);
            Click(window, "NewRepositoryTabButton"); Frame(window, "temporary-chooser-" + theme + ".png");
            Get<Control>(window, "HomeSurface").IsVisible.Test().BeTrue();
            window.FindControl<CheckBox>("TemporaryRepositoryToggle").Test().BeNull();
            ModalTestActions.Dismiss(window); Get<Control>(window, "HomeSurface").IsVisible.Test().BeFalse();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task EmptyStateIsOneNamedAutomationRegionOnlyWhileNoRepositoryIsOpen()
    {
        var store = new Store(); var window = Create(store);
        try
        {
            window.Show(); Frame(window);
            var empty = Get<Control>(window, "RepositoryEmptyState");
            var peer = ControlAutomationPeer.CreatePeerForElement(empty);
            peer.GetAutomationId().Test().Be("RepositoryEmptyState");
            peer.GetName().Test().Be("No repository open");
            peer.IsControlElement().Test().BeTrue();
            // Native UI tests search the control view, so the empty state must be reachable there, with its actions inside it.
            ControlView(window).Count(item => item.GetAutomationId() == "RepositoryEmptyState").Test().Be(1);
            ControlView(window).Any(item => item.GetAutomationId() == "CreateFirstWorkspaceButton").Test().BeTrue();
            await window.OpenRepositoryAsync(Root); Frame(window);
            empty.IsVisible.Test().BeFalse();
            ControlView(window).Any(item => item.GetAutomationId() == "RepositoryEmptyState").Test().BeFalse();
        }
        finally { window.Close(); }
    }

    private static List<AutomationPeer> ControlView(Window window)
    {
        var found = new List<AutomationPeer>();
        void Walk(AutomationPeer peer)
        {
            foreach (var child in peer.GetChildren())
            {
                if (child.IsControlElement()) found.Add(child);
                Walk(child);
            }
        }
        Walk(ControlAutomationPeer.CreatePeerForElement(window));
        return found;
    }

    [AvaloniaTest]
    public void WorkspaceInvitationCreatesAnInlineDraftAndEscapeLeavesSetupOptional()
    {
        var store = new Store(); var window = Create(store);
        try
        {
            window.Show(); Click(window, "CreateFirstWorkspaceButton"); Frame(window);
            var editor = Get<ListBox>(window, "WorkspaceGroupsList").GetVisualDescendants().OfType<TextBox>().Single(item => item.IsEffectivelyVisible);
            editor.IsFocused.Test().BeTrue(); editor.Text = "My projects";
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null); window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null); Dispatcher.UIThread.RunJobs();
            store.Document.Workspaces.Count.Test().Be(0);
            Get<Control>(window, "WorkspacePickerPanel").IsVisible.Test().BeTrue();
            ModalTestActions.Dismiss(window); Get<Control>(window, "HomeSurface").IsVisible.Test().BeFalse();
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task TemporaryTabsRemainIndependentAndCanCoexistWithAWorkspaceTab()
    {
        var id = Guid.NewGuid(); var store = new Store { Document = new([new(id, "Studio", [])], id) }; var picker = new FolderPicker { Path = Root }; var window = Create(store, picker: picker);
        try
        {
            window.Show(); Get<Control>(window, "WorkspaceInvitation").IsVisible.Test().BeFalse();
            Get<MenuItem>(window, "OpenTemporaryRepositoryMenuItem").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); await window.PendingInspection;
            Frame(window, "temporary-tab-dark.png");
            var tabs = Get<TabStrip>(window, "RepositoryTabs");
            ((RepositoryTab)tabs.Items[0]!).IsTemporary.Test().BeTrue(); store.Document.Workspaces.Single().RepositoryRoots.Count.Test().Be(0);
            Click(window, "NewRepositoryTabButton");
            await window.OpenRepositoryAsync(Root); Frame(window);
            tabs.Items.Count.Test().Be(2); tabs.Items.Cast<RepositoryTab>().Count(tab => tab.IsTemporary).Test().Be(1);
            store.Document.Workspaces.Single().RepositoryRoots.Single().Test().Be(Root);
            Get<MenuItem>(window, "OpenTemporaryRepositoryMenuItem").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); await window.PendingInspection;
            tabs.Items.Count.Test().Be(2);
            ((RepositoryTab)tabs.SelectedItem!).IsTemporary.Test().BeTrue();
            Click(window, "RefreshButton"); await window.PendingInspection;
            ((RepositoryTab)tabs.SelectedItem!).IsTemporary.Test().BeTrue(); tabs.Items.Count.Test().Be(2);
            Click(window, "WorkspacePickerButton"); Frame(window);
            ModalTestActions.ItemAction(window, "WorkspaceRepositoriesList"); Frame(window);
            store.Document.Workspaces.Single().RepositoryRoots.Count.Test().Be(0);
            Get<Control>(window, "WorkspacePickerPanel").IsVisible.Test().BeTrue();
            tabs.Items.Count.Test().Be(2);
        }
        finally { window.Close(); }
    }

    [AvaloniaTest]
    public async Task RowActionsAppearOnSelectionOrHoverAndDeleteTheInvokingItem()
    {
        var first = Guid.NewGuid(); var second = Guid.NewGuid();
        var store = new Store { Document = new([new(first, "First", [Root]), new(second, "Second", [Root + "-other"])], first) };
        var window = Create(store);
        try
        {
            window.Show(); Click(window, "WorkspacePickerButton"); Frame(window);
            var list = Get<ListBox>(window, "WorkspaceGroupsList");
            Button Menu(int index) => list.ContainerFromIndex(index)!.GetVisualDescendants().OfType<Button>().Single();
            Menu(1).Opacity.Test().Be(1d); Menu(2).Opacity.Test().Be(0d);
            var other = Menu(2).TranslatePoint(new Point(5, 5), window)!.Value;
            window.MouseMove(other); Frame(window); Menu(2).Opacity.Test().Be(1d);
            // Invoke the unselected row: deletion must target that row, not the selected workspace.
            var button = Menu(2); button.Flyout!.ShowAt(button); Frame(window, "workspace-item-menu-dark.png");
            ModalTestActions.Dismiss(window);
            button.Flyout.IsOpen.Test().BeFalse(); Get<Control>(window, "WorkspacePickerPanel").IsVisible.Test().BeTrue();
            button.Flyout.ShowAt(button); Frame(window);
            ((MenuFlyout)button.Flyout).Items.OfType<MenuItem>().Single().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); button.Flyout.Hide();
            store.Document.Workspaces.Single().Id.Test().Be(first); store.Document.SelectedWorkspaceId.Test().Be(first);
            Get<Control>(window, "WorkspacePickerPanel").IsVisible.Test().BeTrue();
            Get<Border>(window, "WorkspacePickerPanel").BoxShadow.Count.Test().BeGreaterThan(0);
            await window.OpenRepositoryAsync(Root); ((RepositoryTab)Get<TabStrip>(window, "RepositoryTabs").SelectedItem!).IsTemporary.Test().BeFalse();
        }
        finally { window.Close(); }
    }

    private sealed class Store : IWorkspaceCatalogStore
    {
        public WorkspaceCatalogDocument Document = WorkspaceCatalogDocument.Empty;
        public WorkspaceCatalogLoad Load() => new(Document);
        public bool Save(WorkspaceCatalogDocument document) { Document = document; return true; }
    }
    private sealed class FolderPicker : IRepositoryFolderPicker
    {
        public string? Path;
        public int Calls;
        public Task<string?> PickAsync(string title) { Calls++; return Task.FromResult(Path); }
        public Task<string?> PickFileAsync(string title) => Task.FromResult<string?>(null);
    }
    [AvaloniaTest, TestCase("dark"), TestCase("light")]
    public async Task SplitArrowIsIndependentAndTemporaryActionChoosesAFolderWithoutTheChooser(string theme)
    {
        var picker = new FolderPicker(); var store = new Store(); var window = Create(store, theme, picker);
        try
        {
            window.Show(); Get<CheckBox>(window, "ReduceMotionToggle").IsChecked = true; Frame(window);
            var add = Get<Button>(window, "NewRepositoryTabButton"); var arrow = Get<Button>(window, "RepositoryAddMenuButton");
            var point = arrow.TranslatePoint(new Point(arrow.Bounds.Width / 2, arrow.Bounds.Height / 2), window)!.Value;
            (point.X > add.TranslatePoint(default, window)!.Value.X + add.Bounds.Width).Test().BeTrue();
            window.MouseMove(point); window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left); Frame(window, "repository-add-menu-" + theme + ".png");
            arrow.Flyout!.IsOpen.Test().BeTrue(); Get<Control>(window, "HomeSurface").IsVisible.Test().BeFalse();
            Get<MenuItem>(window, "OpenTemporaryRepositoryMenuItem").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); await window.PendingInspection;
            picker.Calls.Test().Be(1); Get<TabStrip>(window, "RepositoryTabs").Items.Count.Test().Be(0);
            Get<Control>(window, "HomeSurface").IsVisible.Test().BeFalse();
            picker.Path = Root;
            Get<MenuItem>(window, "OpenTemporaryRepositoryMenuItem").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); await window.PendingInspection;
            ((RepositoryTab)Get<TabStrip>(window, "RepositoryTabs").SelectedItem!).IsTemporary.Test().BeTrue();
            store.Document.Workspaces.Count.Test().Be(0);
            Click(window, "NewRepositoryTabButton"); Get<Control>(window, "HomeSurface").IsVisible.Test().BeTrue();
        }
        finally { window.Close(); }
    }
    [AvaloniaTest]
    public async Task StartupDoesNotReadProfilesOfHiddenRecentRepositories()
    {
        var profiles = new Profiles();
        var window = new MainWindow(new Inspector(), null, new ThemeController(Avalonia.Application.Current!, new Themes("dark")), workspaceHistory: new Recents(), profiles: profiles);
        try
        {
            window.Show(); Frame(window); await window.PendingProfiles;
            profiles.Reads.Test().Be(0);
            Click(window, "NewRepositoryTabButton"); await window.PendingProfiles;
            profiles.Reads.Test().Be(1);
        }
        finally { window.Close(); }
    }
    private sealed class Profiles : IRepositoryProfileReader
    {
        public int Reads;
        public Task<RepositoryProfile> ReadAsync(string root, CancellationToken cancellationToken = default) { Reads++; return Task.FromResult(new RepositoryProfile([])); }
    }
    private sealed class Recents : IWorkspaceHistoryStore
    {
        public IReadOnlyList<WorkspaceEntry> Load() => [new(Root)];
        public bool Save(IReadOnlyList<WorkspaceEntry> entries) => true;
    }
    private sealed class Themes(string theme) : IThemePreferenceStore { public string? Load() => theme; public bool Save(string value) => true; }
    private sealed class Inspector : IInspectionService
    {
        public Task<RepositorySnapshot> InspectAsync(string path, CancellationToken cancellationToken = default) => Task.FromResult(new RepositorySnapshot(path, "sample.txt", [new("sample.txt", null, ".", "M")]));
        public Task<FileDiff> DiffAsync(string repository, string path, Comparison comparison, CancellationToken cancellationToken = default, DiffOptions? options = null) => Task.FromResult(new FileDiff(path, comparison, "-old\n+new", false, []));
    }
}
