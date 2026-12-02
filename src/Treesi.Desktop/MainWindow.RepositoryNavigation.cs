using Avalonia.Controls;
using Avalonia.Interactivity;
using Treesi.Application;
using Treesi.Desktop.Workspaces;

namespace Treesi.Desktop;

public sealed partial class MainWindow
{
    private bool _workspaceInvitationDismissed;
    private bool RepositoryBelongsToWorkspace(string root) => _workspaceCatalog.Document.Workspaces.Any(group => group.RepositoryRoots.Contains(SessionRoot(root), WorkspaceCatalog.RootComparer));

    private void InitializeRepositoryNavigation()
    {
        Required<MenuItem>("OpenTemporaryRepositoryMenuItem").Click += (_, _) =>
        {
            Required<Button>("RepositoryAddMenuButton").Flyout?.Hide();
            PendingInspection = PickTemporaryRepositoryAsync();
        };
        Required<Button>("CreateFirstWorkspaceButton").Click += (_, _) =>
        {
            OpenWorkspacePicker(); BeginWorkspaceNameEdit(null);
        };
        Required<Button>("SkipWorkspaceInvitationButton").Click += (_, _) =>
        {
            _workspaceInvitationDismissed = true;
            Required<Control>("WorkspaceInvitation").IsVisible = false;
            Required<Button>("NewRepositoryTabButton").Focus();
        };
        UpdateRepositoryEmptyState();
    }

    private void ShowRepositoryEmptyState()
    {
        Required<Control>("HomeSurface").IsVisible = false;
        UpdateRepositoryEmptyState();
        Required<Button>("NewRepositoryTabButton").Focus();
    }

    private void UpdateRepositoryEmptyState()
    {
        Required<Control>("RepositoryEmptyState").IsVisible = _snapshot is null;
        Required<Control>("WorkspaceInvitation").IsVisible = !_workspaceInvitationDismissed && _snapshot is null && _workspaceCatalog.Document.Workspaces.Count == 0;
    }

    private void ConfigureRepositoryDestination()
    {
        var active = _workspaceCatalog.Document.Workspaces.FirstOrDefault(group => group.Id == _workspaceCatalog.Document.SelectedWorkspaceId);
        Required<TextBlock>("RepositoryDestinationHint").Text = active is null
            ? "No active workspace. This repository opens as a temporary tab."
            : $"The repository will be added to {active.Name}.";
    }

    private Task OpenChosenRepositoryAsync(string path, WorkspaceEntry? resume, bool showGraph = true)
    {
        var active = _workspaceCatalog.Document.SelectedWorkspaceId;
        var choosing = Required<Control>("HomeSurface").IsVisible;
        bool? temporary = choosing ? active is null : null;
        if (!choosing && (path == _snapshot?.Root || path == _activeRepositoryTab?.Root)) temporary = _activeRepositoryTab?.IsTemporary;
        return OpenWorkspaceAsync(path, resume, temporary, choosing && temporary == false ? active : null, showGraph);
    }

    private async Task PickTemporaryRepositoryAsync()
    {
        var path = await _repositoryFolders.PickAsync("Open a temporary Git repository");
        if (_closed || path is null) return;
        await OpenWorkspaceAsync(path, null, temporary: true);
    }

    private Task OpenWorkingRepositoryAsync(string path) => OpenChosenRepositoryAsync(path, null, showGraph: false);

    private void DeleteWorkspaceFromItem(object? sender, RoutedEventArgs args)
    {
        if (sender is not MenuItem { Tag: WorkspaceGroupChoice { Id: { } id } }) return;
        if (_creatingWorkspace || _checkingWorkspaceRoot) return;
        EditWorkspaceGroup(() =>
        {
            _workspaceCatalog.Remove(id);
            if (_browsedWorkspaceId == id) _browsedWorkspaceId = null;
            DemoteUnassociatedTabs();
        }, "Workspace deleted. Repository folders, Git history and open tabs are kept.");
        UpdateRepositoryEmptyState();
    }

    private void RemoveRepositoryFromItem(object? sender, RoutedEventArgs args)
    {
        if (sender is not MenuItem { Tag: WorkspaceRepositoryChoice item } || _creatingWorkspace || _checkingWorkspaceRoot) return;
        EditWorkspaceGroup(() =>
        {
            if (SelectedWorkspaceId is { } id) _workspaceCatalog.RemoveRepository(id, item.Root);
            else _workspaceHistory.Forget(item.Root);
            DemoteUnassociatedTabs();
        }, "Repository entry removed. Its folder, Git history and open tabs are kept.");
    }

    private void PromoteRepositoryTab(string root)
    {
        if (FindRepositoryTab(root, false) is null && FindRepositoryTab(root, true) is { } tab)
        {
            tab.IsTemporary = false;
            _workspaceHistory.Remember(tab == _activeRepositoryTab && CurrentWorkspace() is { } current ? current : new WorkspaceEntry(tab.Root));
        }
    }

    private void DemoteUnassociatedTabs()
    {
        foreach (var tab in _repositoryTabs.Where(tab => !RepositoryBelongsToWorkspace(tab.Root)))
        { tab.IsTemporary = true; ForgetUnassociatedTemporaryRecent(tab); }
    }

    private void ForgetUnassociatedTemporaryRecent(RepositoryTab tab)
    {
        if (!tab.IsTemporary || RepositoryBelongsToWorkspace(tab.Root) || _repositoryTabs.Any(other => !other.IsTemporary && SessionRootComparer.Equals(other.Root, tab.Root))) return;
        if (_workspaceHistory.Entries.Any(entry => SessionRootComparer.Equals(SessionRoot(entry.Root), tab.Root))) _workspaceHistory.Forget(tab.Root);
    }
}
