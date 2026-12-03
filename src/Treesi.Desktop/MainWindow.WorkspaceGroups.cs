using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Treesi.Application;
using Treesi.Desktop.Workspaces;
using Treesi.Domain;

namespace Treesi.Desktop;

public sealed partial class MainWindow
{
    private WorkspaceCatalog _workspaceCatalog = null!;
    private bool _updatingWorkspacePicker, _creatingWorkspace, _checkingWorkspaceRoot;
    private CancellationTokenSource? _addingWorkspaceRepository;
    private Guid? _browsedWorkspaceId;
    private long _workspaceChoiceGeneration;
    private WorkspaceGroupChoice? _editingWorkspace;
    private string _appliedWorkspaceName = "Recent repositories";
    private Guid? SelectedWorkspaceId => _browsedWorkspaceId;
    private WorkspaceRepositoryChoice? SelectedWorkspaceRepository => Required<ListBox>("WorkspaceRepositoriesList").SelectedItem as WorkspaceRepositoryChoice;

    private void InitializeWorkspaceGroups(IWorkspaceCatalogStore? store)
    {
        _workspaceCatalog = new(store);
        _browsedWorkspaceId = _workspaceCatalog.Document.SelectedWorkspaceId;
        _appliedWorkspaceName = _workspaceCatalog.Document.Workspaces.FirstOrDefault(item => item.Id == _browsedWorkspaceId)?.Name ?? "Recent repositories";
        Required<Button>("WorkspacePickerButton").Click += (_, _) => OpenWorkspacePicker();
        Required<Button>("NewWorkspaceGroupButton").Click += (_, _) => BeginWorkspaceNameEdit(null);
        Required<Button>("AddCurrentWorkspaceRepositoryButton").Click += (_, _) => EditWorkspaceGroup(() =>
        {
            if (SelectedWorkspaceId is { } id && _snapshot is { } snapshot) { _workspaceCatalog.AddRepository(id, snapshot.Root); PromoteRepositoryTab(snapshot.Root); }
        }, "Repository added to this workspace. Choose Open selected to apply it.");
        Required<Button>("AddWorkspaceRepositoryButton").Click += async (_, _) => await PickWorkspaceRepositoryAsync(false);
        Required<Button>("ReplaceWorkspaceRepositoryButton").Click += async (_, _) => await PickWorkspaceRepositoryAsync(true);
        Required<Button>("CancelWorkspaceValidationButton").Click += (_, _) =>
        { CancelWorkspaceRootCheck(); UpdateWorkspaceGroupActions(); ShowWorkspaceGroupNotice("Validation cancelled. Saved locations are unchanged."); };
        Required<Button>("OpenWorkspaceRepositoryButton").Click += (_, _) => PendingInspection = OpenWorkspaceRepositoryAsync();
        Required<ListBox>("WorkspaceGroupsList").SelectionChanged += (_, _) =>
        {
            if (_updatingWorkspacePicker || Required<ListBox>("WorkspaceGroupsList").SelectedItem is not WorkspaceGroupChoice group) return;
            var wasEditing = _editingWorkspace is not null;
            CancelWorkspaceRootCheck(); _editingWorkspace = null; _creatingWorkspace = false; _browsedWorkspaceId = group.Id;
            RefreshWorkspacePicker(updateGroups: wasEditing); ShowWorkspaceGroupNotice("Browsing a workspace. Open selected applies your choice; no files are deleted by workspace actions.");
        };
        Required<ListBox>("WorkspaceRepositoriesList").SelectionChanged += (_, _) => UpdateWorkspaceGroupActions();
        Required<ListBox>("WorkspaceRepositoriesList").KeyDown += (_, args) =>
        {
            if (args.Key == Key.Enter && SelectedWorkspaceRepository is not null && !_checkingWorkspaceRoot && !_creatingWorkspace)
            { args.Handled = true; PendingInspection = OpenWorkspaceRepositoryAsync(); }
        };
        UpdateWorkspacePickerCaption();
    }

    private void OpenWorkspacePicker()
    {
        Cancel(); _editingWorkspace = null; _creatingWorkspace = false;
        _browsedWorkspaceId = _workspaceCatalog.Document.SelectedWorkspaceId;
        RefreshWorkspacePicker();
        Required<Control>("WorkspacePickerPanel").IsVisible = true;
        ShowWorkspaceGroupNotice(_workspaceCatalog.LoadNotice ?? "Workspaces group saved repository locations. Double-click a workspace name to rename it. Open selected applies your choice.");
        ListRegion(Required<ListBox>("WorkspaceGroupsList"), Required<Button>("NewWorkspaceGroupButton")).Focus();
    }

    private void CloseWorkspacePicker(bool focus = true)
    {
        CancelWorkspaceRootCheck(); _editingWorkspace = null; _creatingWorkspace = false;
        Required<Control>("WorkspacePickerPanel").IsVisible = false;
        if (focus) Required<Button>("WorkspacePickerButton").Focus();
    }

    private void RefreshWorkspacePicker(string? preferredRoot = null, bool updateGroups = true)
    {
        _updatingWorkspacePicker = true;
        try
        {
            if (updateGroups)
            {
                var groups = new[] { new WorkspaceGroupChoice(null, "Recent repositories", _workspaceHistory.Entries.Count) }
                .Concat(_workspaceCatalog.Document.Workspaces.Select(item => _editingWorkspace?.Id == item.Id ? _editingWorkspace : new WorkspaceGroupChoice(item.Id, item.Name, item.RepositoryRoots.Count)))
                .Concat(_editingWorkspace is { IsNew: true } draft ? [draft] : Array.Empty<WorkspaceGroupChoice>()).ToArray();
                var list = Required<ListBox>("WorkspaceGroupsList"); list.ItemsSource = groups;
                list.SelectedItem = _editingWorkspace ?? groups.FirstOrDefault(item => item.Id == SelectedWorkspaceId) ?? groups[0];
            }
            var selected = _workspaceCatalog.Document.Workspaces.FirstOrDefault(item => item.Id == SelectedWorkspaceId);
            var roots = _editingWorkspace is { IsNew: true } ? [] : selected?.RepositoryRoots ?? (SelectedWorkspaceId is null ? _workspaceHistory.Entries.Select(item => item.Root).ToArray() : []);
            var items = roots.Select(root => new WorkspaceRepositoryChoice(root, FindRepositoryTab(root) is not null)).ToArray();
            var repositories = Required<ListBox>("WorkspaceRepositoriesList"); repositories.ItemsSource = items;
            repositories.SelectedItem = items.FirstOrDefault(item => WorkspaceCatalog.RootComparer.Equals(item.Root, preferredRoot)) ?? items.FirstOrDefault();
            Required<Control>("EmptyWorkspaceGroup").IsVisible = items.Length == 0;
            UpdateWorkspaceGroupActions();
            PendingProfiles = LoadRepositoryProfilesAsync(items);
        }
        finally { _updatingWorkspacePicker = false; }
    }

    private void UpdateWorkspacePickerCaption()
    {
        Required<TextBlock>("WorkspacePickerCaption").Text = _appliedWorkspaceName;
        ToolTip.SetTip(Required<TextBlock>("WorkspacePickerCaption"), _appliedWorkspaceName);
        AutomationProperties.SetName(Required<Button>("WorkspacePickerButton"), $"Current workspace: {_appliedWorkspaceName}. Choose another workspace.");
    }

    private void BeginWorkspaceNameEdit(WorkspaceGroupChoice? group)
    {
        if (_checkingWorkspaceRoot || group?.Id is null && group is not null) return;
        if (group is null && _workspaceCatalog.Document.Workspaces.Count >= WorkspaceCatalog.MaximumWorkspaces) return;
        _creatingWorkspace = true;
        var name = group?.Name ?? "New workspace";
        for (var suffix = 2; group is null && _workspaceCatalog.Document.Workspaces.Any(item => StringComparer.OrdinalIgnoreCase.Equals(item.Name, name)); suffix++) name = "New workspace " + suffix;
        _editingWorkspace = new(group?.Id ?? Guid.NewGuid(), name, group?.Count ?? 0, true, group is null);
        RefreshWorkspacePicker();
        var draft = _editingWorkspace;
        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(draft, _editingWorkspace)) return;
            var list = Required<ListBox>("WorkspaceGroupsList"); list.ScrollIntoView(draft!);
            list.UpdateLayout();
            var editor = list.ContainerFromIndex(list.SelectedIndex)?.GetVisualDescendants().OfType<TextBox>().FirstOrDefault();
            if (editor is not null) { editor.Focus(); editor.SelectAll(); }
        }, DispatcherPriority.Loaded);
    }

    private void EditWorkspaceName(object? sender, TappedEventArgs args)
    {
        if (sender is Control { DataContext: WorkspaceGroupChoice group } && group.Id is not null)
        { args.Handled = true; BeginWorkspaceNameEdit(group); }
    }

    private void WorkspaceNameKeyDown(object? sender, KeyEventArgs args)
    {
        if (_editingWorkspace is not { } draft || args.Key is not (Key.Enter or Key.Escape)) return;
        args.Handled = true;
        if (args.Key == Key.Escape) { _editingWorkspace = null; _creatingWorkspace = false; RefreshWorkspacePicker(); Required<Button>("NewWorkspaceGroupButton").Focus(); return; }
        try
        {
            var name = (sender as TextBox)?.Text ?? draft.DraftName;
            if (draft.IsNew) _browsedWorkspaceId = _workspaceCatalog.Create(name, select: false).Id;
            else if (draft.Id is { } id) _workspaceCatalog.Rename(id, name);
            _editingWorkspace = null; _creatingWorkspace = false; RefreshWorkspacePicker();
            UpdateRepositoryEmptyState();
            ShowWorkspaceGroupNotice("Workspace name saved. Open selected applies the workspace to the top bar.");
        }
        catch (InspectionException error) { ShowWorkspaceGroupNotice(error.Message); }
    }

    private void UpdateWorkspaceGroupActions()
    {
        if (_workspaceCatalog is null) return;
        var group = _workspaceCatalog.Document.Workspaces.FirstOrDefault(item => item.Id == SelectedWorkspaceId);
        var editing = group is not null && !_creatingWorkspace && !_checkingWorkspaceRoot;
        var selected = SelectedWorkspaceRepository is not null;
        Required<Button>("DiscoverWorktreesButton").IsEnabled = _snapshot is not null && _worktrees is not null && !_creatingWorkspace;
        Required<Button>("NewWorkspaceGroupButton").IsEnabled = !_creatingWorkspace && !_checkingWorkspaceRoot && _workspaceCatalog.Document.Workspaces.Count < WorkspaceCatalog.MaximumWorkspaces;
        Required<Button>("AddWorkspaceRepositoryButton").IsEnabled = editing && group!.RepositoryRoots.Count < WorkspaceCatalog.MaximumRepositories;
        Required<Button>("AddCurrentWorkspaceRepositoryButton").IsEnabled = editing && _snapshot is not null && group!.RepositoryRoots.Count < WorkspaceCatalog.MaximumRepositories && !group.RepositoryRoots.Contains(SessionRoot(_snapshot.Root), WorkspaceCatalog.RootComparer);
        Required<Button>("ReplaceWorkspaceRepositoryButton").IsEnabled = editing && selected;
        Required<Button>("OpenWorkspaceRepositoryButton").IsEnabled = selected && !_checkingWorkspaceRoot && !_creatingWorkspace;
        Required<Control>("CancelWorkspaceValidationButton").IsVisible = _checkingWorkspaceRoot;
        Required<Control>("WorkspaceValidationIndicator").IsVisible = _checkingWorkspaceRoot;
        Required<Control>("WorkspaceRepositoriesList").IsEnabled = !_creatingWorkspace;
    }

    private void ShowWorkspaceGroupNotice(string message)
    {
        if (_workspaceCatalog.SessionOnly) message += " Settings could not be saved; changes apply for this session.";
        Required<TextBlock>("WorkspaceGroupNotice").Text = message;
        ToolTip.SetTip(Required<TextBlock>("WorkspaceGroupNotice"), message);
        Required<TextBlock>("WorkspaceSessionNotice").IsVisible = _workspaceCatalog.SessionOnly;
    }

    private void EditWorkspaceGroup(Action edit, string success)
    {
        CancelWorkspaceRootCheck();
        try { edit(); RefreshWorkspacePicker(); ShowWorkspaceGroupNotice(success); }
        catch (InspectionException error) { ShowWorkspaceGroupNotice(error.Message); }
    }

    private async Task OpenWorkspaceRepositoryAsync()
    {
        if (_closed || SelectedWorkspaceRepository is not { } item || _checkingWorkspaceRoot || _creatingWorkspace) return;
        var generation = ++_workspaceChoiceGeneration;
        var selectedId = SelectedWorkspaceId;
        var name = _workspaceCatalog.Document.Workspaces.FirstOrDefault(group => group.Id == selectedId)?.Name ?? "Recent repositories";
        CloseWorkspacePicker(false);
        if (FindRepositoryTab(item.Root, selectedId is null ? null : false) is { } tab) { SelectRepositoryTab(tab); ActivateRepositoryTab(tab); }
        else
        {
            var recent = _workspaceHistory.Entries.FirstOrDefault(entry => WorkspaceCatalog.RootComparer.Equals(entry.Root, item.Root));
            await OpenWorkspaceAsync(item.Root, recent, selectedId is null ? null : false);
        }
        if (_closed || generation != _workspaceChoiceGeneration || selectedId is { } chosen && !_workspaceCatalog.Document.Workspaces.Any(group => group.Id == chosen)) return;
        if (_snapshot is not null && SessionRootComparer.Equals(SessionRoot(_snapshot.Root), SessionRoot(item.Root)))
        { _workspaceCatalog.Select(selectedId); _appliedWorkspaceName = name; UpdateWorkspacePickerCaption(); }
    }

    private async Task PickWorkspaceRepositoryAsync(bool replace)
    {
        if (_closed || SelectedWorkspaceId is not { } id || _creatingWorkspace || _checkingWorkspaceRoot) return;
        var previous = replace ? SelectedWorkspaceRepository?.Root : null;
        if (replace && previous is null) return;
        var selection = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = replace ? "Choose a replacement Git repository location" : "Add a local Git repository to this workspace",
            AllowMultiple = false
        });
        if (_closed || selection.FirstOrDefault()?.TryGetLocalPath() is not { } path || SelectedWorkspaceId != id || !Required<Control>("WorkspacePickerPanel").IsVisible) return;
        if (replace && SelectedWorkspaceRepository?.Root != previous) return;
        await AddRepositoryToSelectedWorkspaceAsync(path, replace);
    }

    public Task AddRepositoryToSelectedWorkspaceAsync(string path, bool replaceSelected = false)
    {
        if (_closed || SelectedWorkspaceId is not { } id || _creatingWorkspace || _checkingWorkspaceRoot || !Required<Control>("WorkspacePickerPanel").IsVisible) return Task.CompletedTask;
        var previous = replaceSelected ? SelectedWorkspaceRepository?.Root : null;
        if (replaceSelected && previous is null) return Task.CompletedTask;
        return PendingInspection = ValidateWorkspaceRepositoryAsync(id, path, previous);
    }

    private async Task ValidateWorkspaceRepositoryAsync(Guid id, string path, string? replace)
    {
        CancelWorkspaceRootCheck();
        var cancellation = _addingWorkspaceRepository = new CancellationTokenSource(); var token = cancellation.Token;
        _checkingWorkspaceRoot = true; UpdateWorkspaceGroupActions();
        ShowWorkspaceGroupNotice("Validating the selected local Git repository…");
        try
        {
            var snapshot = await _inspector.InspectAsync(path, token);
            if (_closed || cancellation.IsCancellationRequested || _addingWorkspaceRepository != cancellation || SelectedWorkspaceId != id) return;
            if (replace is null) _workspaceCatalog.AddRepository(id, snapshot.Root);
            else _workspaceCatalog.ReplaceRepository(id, replace, snapshot.Root);
            PromoteRepositoryTab(snapshot.Root);
            DemoteUnassociatedTabs();
            RefreshWorkspacePicker(snapshot.Root);
            ShowWorkspaceGroupNotice(_workspaceCatalog.SessionOnly ? "Shortcut updated for this session; settings could not be saved." : "Shortcut updated. No repository was opened or moved.");
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!_closed && !cancellation.IsCancellationRequested && _addingWorkspaceRepository == cancellation)
                ShowWorkspaceGroupNotice(error is InspectionException known ? known.Message : "The location could not be validated. Choose a local Git working tree.");
        }
        finally
        {
            if (_addingWorkspaceRepository == cancellation)
            { _checkingWorkspaceRoot = false; UpdateWorkspaceGroupActions(); }
        }
    }

    private void CancelWorkspaceRootCheck()
    {
        _addingWorkspaceRepository?.Cancel(); _addingWorkspaceRepository?.Dispose(); _addingWorkspaceRepository = null;
        _checkingWorkspaceRoot = false;
    }
}
