using Avalonia.Controls;
using Treesi.Application;
using Treesi.Desktop.Workspaces;
using Treesi.Domain;

namespace Treesi.Desktop;

public sealed partial class MainWindow
{
    private WorkspaceHistory _workspaceHistory = null!;
    private ListBox _recents = null!;
    private (string Path, WorkspaceEntry? Entry, bool? Temporary, Guid? Workspace, bool ShowGraph)? _failedWorkspace;
    private bool _isOpeningWorkspace;

    private void InitializeWorkspaces(IWorkspaceHistoryStore? store, string? initialPath)
    {
        _workspaceHistory = new WorkspaceHistory(store);
        _recents = Required<ListBox>("RecentRepositories");
        _recents.SelectionChanged += (_, _) => UpdateRecentActions();
        Required<Button>("ResumeWorkspaceButton").Click += (_, _) =>
        {
            if (_recents.SelectedItem is WorkspaceRepositoryChoice { Entry: { } entry }) PendingInspection = OpenChosenRepositoryAsync(entry.Root, entry);
        };
        Required<Button>("RemoveRecentButton").Click += (_, _) =>
        {
            if (_recents.SelectedItem is not WorkspaceRepositoryChoice { Entry: { } entry }) return;
            var saved = _workspaceHistory.Forget(entry.Root);
            RefreshRecentWorkspaces();
            ShowHomeNotice(saved ? "Shortcut removed. Repository files were not changed." : "Shortcut removed for this session; the change could not be saved.");
            FocusHome();
        };
        Required<Button>("ClearRecentsButton").Click += (_, _) =>
        {
            var saved = _workspaceHistory.Clear(); RefreshRecentWorkspaces();
            ShowHomeNotice(saved ? "Recent shortcuts cleared. Repository files were not changed." : "List cleared for this session; the change could not be saved.");
            FocusHome();
        };
        foreach (var name in new[] { "RetryOpenButton", "RetryWorkspaceButton" })
            Required<Button>(name).Click += (_, _) =>
            {
                if (_failedWorkspace is { } failed) PendingInspection = OpenWorkspaceAsync(failed.Path, failed.Entry, failed.Temporary, failed.Workspace, failed.ShowGraph);
            };
        Required<Button>("ChooseWorkspaceButton").Click += (_, _) => ShowRecentWorkspaces();
        _recents.KeyDown += (_, args) =>
        {
            if (args.Key != Avalonia.Input.Key.Enter || _recents.SelectedItem is not WorkspaceRepositoryChoice { Entry: { } entry }) return;
            args.Handled = true; PendingInspection = OpenChosenRepositoryAsync(entry.Root, entry);
        };
        Opened += (_, _) => { if (Required<Control>("HomeSurface").IsVisible) FocusHome(); };
        RefreshRecentWorkspaces();
    }

    private WorkspaceEntry? CurrentWorkspace() => _recentVisible || _snapshot is null || _revisionComparison is not null || _activeRepositoryTab?.IsTemporary != false ? null : new WorkspaceEntry(_snapshot.Root,
        _files.SelectedFile?.Path,
        _comparison.SelectedIndex switch { 1 => Comparison.Staged, 2 => Comparison.Head, _ => Comparison.WorkingTree },
        _diffMode.SelectedIndex == 1, _filesPanelVisible);

    private void SaveCurrentWorkspace()
    {
        if (CurrentWorkspace() is { } entry && !_workspaceHistory.Update(entry))
            _status.Text = "Workspace remains available for this session; its view could not be saved.";
    }

    private void RefreshRecentWorkspaces()
    {
        var items = _workspaceHistory.Entries.Select(entry => new WorkspaceRepositoryChoice(entry.Root, FindRepositoryTab(entry.Root) is not null, entry)).ToArray();
        _recents.ItemsSource = items;
        if (Required<Control>("HomeSurface").IsVisible) PendingProfiles = LoadRepositoryProfilesAsync(items);
        _recents.SelectedIndex = _workspaceHistory.Entries.Count > 0 ? 0 : -1;
        Required<Control>("NoRecentWorkspaces").IsVisible = _workspaceHistory.Entries.Count == 0;
        UpdateRecentActions();
    }

    private void UpdateRecentActions()
    {
        var selected = _recents.SelectedItem is WorkspaceRepositoryChoice;
        Required<Button>("ResumeWorkspaceButton").IsEnabled = selected;
        Required<Button>("RemoveRecentButton").IsEnabled = selected;
        Required<Button>("ClearRecentsButton").IsEnabled = _workspaceHistory.Entries.Count > 0;
    }

    private void ShowRecentWorkspaces()
    {
        Cancel(); SaveCurrentWorkspace();
        ConfigureRepositoryDestination();
        Required<Control>("HomeSurface").IsVisible = true;
        Required<TextBlock>("HomeNotice").IsVisible = false;
        Required<Button>("RetryOpenButton").IsVisible = false;
        RefreshRecentWorkspaces();
        if (IsVisible)
        {
            FocusHome();
        }
    }

    private void ShowComparison()
    {
        ExitRepositoryFiles();
        SetGraphVisibility(false);
        Required<Control>("HomeSurface").IsVisible = false;
        Required<Control>("WorkspaceFrame").IsVisible = true;
        Required<Button>("FocusWorkspaceButton").IsEnabled = true;
        Required<Button>("FocusWorkspaceButton").IsVisible = true;
        UpdateComparisonSidebar();
        FocusComparison();
    }

    private void FocusHome()
    {
        if (_workspaceHistory.Entries.Count > 0) ListRegion(_recents, Required<Button>("OpenFolderButton")).Focus();
        else Required<Button>("OpenFolderButton").Focus();
    }

    private void FocusComparison()
    {
        if (!ActiveEditor.TextArea.Focus()) Required<Button>("ToggleFilesButton").Focus();
    }

    private void ShowHomeNotice(string message)
    {
        var notice = Required<TextBlock>("HomeNotice");
        notice.Text = message; notice.IsVisible = true;
    }

    private void DismissOpenRecovery()
    {
        Required<Control>("OpenRecoveryNotice").IsVisible = false;
        if (!ActiveEditor.TextArea.Focus()) Required<Button>("NewRepositoryTabButton").Focus();
    }

    private void ShowOpenFailure(string path, WorkspaceEntry? entry, Exception exception, bool? temporary = null, Guid? workspace = null, bool showGraph = true)
    {
        _failedWorkspace = (path, entry, temporary, workspace, showGraph);
        var message = exception is InspectionException inspection ? inspection.Message : "Check the location's permissions and choose a local Git working tree.";
        _status.Text = "Location could not be opened. Choose another location or retry.";
        if (Required<Control>("HomeSurface").IsVisible)
        {
            ShowHomeNotice(message);
            Required<Button>("RetryOpenButton").IsVisible = true;
        }
        else
        {
            Required<TextBlock>("OpenRecoveryMessage").Text = message;
            Required<TextBlock>("OpenRecoveryContext").Text = _snapshot is null ? "Choose another location or retry when it becomes available." : "Your current comparison is still available.";
            Required<Control>("OpenRecoveryNotice").IsVisible = true;
            Required<Button>("RetryWorkspaceButton").Focus();
        }
    }
}
