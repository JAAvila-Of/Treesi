using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Treesi.Application;
using Treesi.Domain;

namespace Treesi.Desktop;

public sealed partial class MainWindow
{
    private RepositorySyncService? _sync;
    private RemoteSyncPlan? _syncPlan;
    private RepositoryRemotes? _remoteCatalog;
    private bool _addingRemote;
    private bool _canPublishLocalBranch;

    private void InitializeRepositorySync(RepositorySyncService? sync)
    {
        _sync = sync;
        Required<Button>("OpenSyncButton").Click += (_, _) => PendingWrite = OpenSyncAsync();
        Required<Button>("FetchUpstreamButton").Click += (_, _) => StartSync(RemoteSyncAction.Fetch, "Upstream fetched.", "Fetching upstream…");
        Required<Button>("PushUpstreamButton").Click += (_, _) => StartSync(RemoteSyncAction.Push, "Push completed.", "Pushing to upstream…");
        Required<TabStrip>("SyncTabs").IsVisible = sync?.SupportsRemoteConfiguration == true;
        Required<TabStrip>("SyncTabs").SelectionChanged += (_, _) =>
        {
            if (!Required<Control>("RemoteSyncPanel").IsVisible) return;
            ClearSyncCredentials();
            Required<TextBlock>("SyncError").Text = null;
            UpdateRepositoryWriteChrome();
            if (ShowingRemotes && _remoteCatalog is null && _writeDraftTarget is { } target)
                PendingWrite = LoadRemoteCatalogAsync(target);
        };
        Required<SearchablePicker>("SyncRemotePicker").PropertyChanged += (_, args) =>
        {
            if (args.Property == SearchablePicker.TextProperty && ShowingRemotes) SelectRemote();
        };
        Required<SearchablePicker>("SyncBranchPicker").PropertyChanged += (_, args) =>
        {
            if (args.Property == SearchablePicker.TextProperty) UpdateRepositoryWriteChrome();
        };
        foreach (var field in new[] { "RemoteName", "RemoteAddress" })
            Required<TextBox>(field).TextChanged += (_, _) => UpdateRepositoryWriteChrome();
        Required<Button>("NewRemoteButton").Click += (_, _) => BeginAddingRemote();
        Required<Button>("SaveRemoteButton").Click += (_, _) => SaveRemote();
        Required<Button>("TrackRemoteBranchButton").Click += (_, _) => TrackRemoteBranch();
        Required<Button>("PublishRemoteBranchButton").Click += (_, _) => PublishRemoteBranch();
    }

    private bool ShowingRemotes => Required<TabStrip>("SyncTabs").SelectedIndex == 1;
    private RepositoryRemote? SelectedRemote
    {
        get
        {
            var name = Required<SearchablePicker>("SyncRemotePicker").Text;
            return _remoteCatalog?.Remotes.FirstOrDefault(remote => remote.Name == name);
        }
    }

    private void UpdateRemoteSyncChrome(bool available, RepositoryWriteTarget? target, bool draftAvailable)
    {
        var open = Required<Button>("OpenSyncButton");
        open.IsVisible = _recentVisible && _sync is not null;
        open.IsEnabled = available && (_sync?.SupportsRemoteConfiguration == true || target is { Branch: not null, Revision: not null });
        if (!Required<Control>("RemoteSyncPanel").IsVisible) return;
        var remotes = ShowingRemotes;
        var canSync = draftAvailable && _syncPlan is not null;
        Required<Control>("SyncUpstreamPage").IsVisible = !remotes;
        Required<Control>("SyncRemotesPage").IsVisible = remotes;
        Required<Control>("SyncUpstreamHint").IsVisible = _syncPlan is not null;
        Required<Control>("SyncTransferActions").IsVisible = !remotes && _syncPlan is not null;
        Required<Button>("FetchUpstreamButton").IsEnabled = canSync;
        Required<Button>("PullUpstreamButton").IsEnabled = canSync;
        Required<Button>("PushUpstreamButton").IsEnabled = canSync;
        var remote = SelectedRemote;
        var address = Required<TextBox>("RemoteAddress").Text?.Trim();
        var canTrack = remotes && !_addingRemote && remote is { CanTrack: true } && address == remote.FetchAddress &&
            target is { Branch: not null, Revision: not null };
        var branch = Required<SearchablePicker>("SyncBranchPicker").Text;
        var publish = canTrack && _canPublishLocalBranch && remote?.CanPublish == true;
        Required<Control>("RemoteTrackFields").IsVisible = canTrack;
        Required<Control>("SyncCredentials").IsVisible = remotes ? canTrack : _syncPlan is not null;
        Required<Control>("RemoteBranchActions").IsVisible = canTrack;
        Required<Button>("TrackRemoteBranchButton").IsEnabled = draftAvailable && !string.IsNullOrWhiteSpace(branch);
        Required<Control>("RemotePublishFields").IsVisible = publish;
        Required<Button>("PublishRemoteBranchButton").IsVisible = publish;
        Required<Button>("PublishRemoteBranchButton").IsEnabled = draftAvailable;
        if (publish)
        {
            Required<TextBlock>("RemotePublishDestination").Text = $"Create {remote!.Name}/{BranchName(target!.Branch!)}";
            Required<TextBlock>("RemotePublishAddress").Text = remote.PushAddress;
        }
        var editable = _addingRemote || remote?.FetchAddress is not null;
        Required<Control>("RemoteEditRow").IsVisible = editable;
        Required<TextBox>("RemoteName").IsVisible = _addingRemote;
        Required<Button>("NewRemoteButton").IsEnabled = draftAvailable && _remoteCatalog is not null;
        var save = Required<Button>("SaveRemoteButton");
        save.Content = _addingRemote ? "Add remote" : "Save address";
        save.IsEnabled = draftAvailable && editable && !string.IsNullOrWhiteSpace(address) &&
            (_addingRemote ? !string.IsNullOrWhiteSpace(Required<TextBox>("RemoteName").Text) : address != remote?.FetchAddress);
    }

    private async Task OpenSyncAsync()
    {
        if (_sync is not { } sync || _writeBusy || CurrentWriteTarget() is not { } target ||
            (!sync.SupportsRemoteConfiguration && target is not { Branch: not null, Revision: not null })) return;
        CloseRepositoryWritePanels();
        _writeDraftTarget = target;
        Required<Control>("RemoteSyncPanel").IsVisible = true;
        await LoadSyncViewAsync(target);
    }

    private async Task LoadSyncViewAsync(RepositoryWriteTarget target)
    {
        if (_sync is not { } sync) return;
        var version = _writeDraftVersion;
        var summary = Required<TextBlock>("SyncSummary");
        var addresses = Required<TextBlock>("SyncAddresses");
        var error = Required<TextBlock>("SyncError");
        summary.Text = "Checking the configured upstream…";
        addresses.Text = null;
        error.Text = null;
        _syncPlan = null;
        _canPublishLocalBranch = false;
        UpdateRepositoryWriteChrome();
        if (target is not { Branch: { } branch, Revision: not null })
        {
            summary.Text = "Check out a local branch with a commit to track an upstream. You can add or edit addresses in Remotes.";
            return;
        }
        try
        {
            var plan = await sync.DescribeAsync(target, _recentCancellation?.Token ?? CancellationToken.None);
            if (_closed || version != _writeDraftVersion || CurrentWriteTarget() != target) return;
            _syncPlan = plan;
            summary.Text = $"{BranchName(branch)} → {plan.Remote}/{BranchName(plan.Branch)}";
            addresses.Text = plan.FetchAddress == plan.PushAddress
                ? plan.FetchAddress
                : $"Fetch: {plan.FetchAddress}\nPush: {plan.PushAddress}";
        }
        catch (InspectionException exception) when (exception.Code == "upstream_unavailable")
        {
            if (!_closed && version == _writeDraftVersion)
            {
                _canPublishLocalBranch = true;
                summary.Text = sync.SupportsRemoteConfiguration
                    ? $"{BranchName(branch)} has no upstream. Open Remotes to track or publish a branch."
                    : $"{BranchName(branch)} has no upstream.";
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            if (!_closed && version == _writeDraftVersion)
            {
                summary.Text = null;
                if (!ShowingRemotes) error.Text = WriteError(exception);
            }
        }
        if (!_closed) UpdateRepositoryWriteChrome();
    }

    private static string BranchName(string reference) => reference["refs/heads/".Length..];

    private void StartSync(RemoteSyncAction action, string success, string activity)
    {
        if (_sync is not { } sync || _syncPlan is not { } plan || _writeBusy ||
            CurrentWriteTarget() is not { } target || _writeDraftTarget != target) return;
        var credentials = ReadSyncCredentials();
        PendingWrite = RunRepositoryWriteAsync(target, () => sync.RunAsync(target, plan, action, credentials), success,
            Required<TextBlock>("SyncError"), refreshCatalog: action == RemoteSyncAction.Pull, activity: activity);
    }

    private async Task LoadRemoteCatalogAsync(RepositoryWriteTarget target, string? preferred = null)
    {
        if (_sync is not { SupportsRemoteConfiguration: true } sync) return;
        var version = _writeDraftVersion;
        var notice = Required<TextBlock>("RemoteNotice");
        notice.Text = "Reading configured remotes…";
        try
        {
            var catalog = await sync.ReadRemotesAsync(target, _recentCancellation?.Token ?? CancellationToken.None);
            if (_closed || version != _writeDraftVersion || CurrentWriteTarget() != target) return;
            _remoteCatalog = catalog;
            var picker = Required<SearchablePicker>("SyncRemotePicker");
            picker.ItemsSource = catalog.Remotes.Select(remote => new RevisionOption(remote.Name, remote.Name,
                remote.FetchAddress ?? "Unsupported address")).ToArray();
            picker.IsEnabled = catalog.Remotes.Count > 0;
            picker.Text = preferred ?? _syncPlan?.Remote ?? catalog.Remotes.FirstOrDefault()?.Name;
            if (catalog.Remotes.Count == 0) BeginAddingRemote(focus: false);
            else SelectRemote();
        }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            if (_closed || version != _writeDraftVersion) return;
            notice.Text = WriteError(exception);
        }
        if (!_closed && version == _writeDraftVersion) UpdateRepositoryWriteChrome();
    }

    private void SelectRemote()
    {
        ClearSyncCredentials();
        Required<TextBlock>("SyncError").Text = null;
        _addingRemote = false;
        var remote = SelectedRemote;
        Required<TextBox>("RemoteAddress").Text = remote?.FetchAddress;
        Required<TextBlock>("RemoteNotice").Text = remote switch
        {
            null => "Select a remote or add one.",
            { FetchAddress: null } => "This remote has an unsupported fetch address.",
            { PushAddress: null } => "This remote has an unsupported push address.",
            { CanTrack: false } => "This remote uses a custom branch mapping.",
            { } item when item.PushAddress != item.FetchAddress => $"Push address: {item.PushAddress}\nPublishing requires a shared fetch and push address.",
            _ => null
        };
        var branch = Required<SearchablePicker>("SyncBranchPicker");
        branch.ItemsSource = (_remoteCatalog?.Branches ?? []).Where(item => item.Remote == remote?.Name)
            .Select(item => new RevisionOption(item.Name, item.Name, "")).ToArray();
        branch.Text = null;
        if (_writeDraftTarget?.Branch is { } reference)
            Required<TextBlock>("RemoteTrackLabel").Text = $"Upstream for {BranchName(reference)}";
        UpdateRepositoryWriteChrome();
    }

    private void BeginAddingRemote(bool focus = true)
    {
        var picker = Required<SearchablePicker>("SyncRemotePicker");
        picker.Text = null;
        _addingRemote = true;
        ClearSyncCredentials();
        Required<TextBlock>("SyncError").Text = null;
        Required<TextBlock>("RemoteNotice").Text = "Add an HTTPS remote. Saving only updates local Git configuration.";
        var name = Required<TextBox>("RemoteName");
        name.Text = null;
        Required<TextBox>("RemoteAddress").Text = null;
        UpdateRepositoryWriteChrome();
        if (focus) name.Focus();
    }

    private void SaveRemote()
    {
        if (_sync is not { } sync || CurrentWriteTarget() is not { } target || target != _writeDraftTarget) return;
        var existing = _addingRemote ? null : SelectedRemote;
        var name = existing?.Name ?? Required<TextBox>("RemoteName").Text?.Trim() ?? "";
        var address = Required<TextBox>("RemoteAddress").Text?.Trim() ?? "";
        var draft = _writeDraftVersion;
        PendingWrite = RunRepositoryWriteAsync(target, () => sync.SaveRemoteAsync(target, name, address, existing),
            "Remote address saved.", Required<TextBlock>("SyncError"), afterWrite: async () =>
            {
                if (draft != _writeDraftVersion) return;
                await LoadRemoteCatalogAsync(target, name);
                await LoadSyncViewAsync(target);
            });
    }

    private void TrackRemoteBranch()
    {
        if (_sync is not { } sync || CurrentWriteTarget() is not { } target || target != _writeDraftTarget ||
            SelectedRemote is not { CanTrack: true } remote || Required<SearchablePicker>("SyncBranchPicker").Text is not { } branch) return;
        var credentials = ReadSyncCredentials();
        SetUpstreamFromPanel(target, () => sync.TrackBranchAsync(target, remote, branch, credentials),
            "Upstream configured.", "Fetching the branch to track…");
    }

    private void PublishRemoteBranch()
    {
        if (_sync is not { } sync || !_canPublishLocalBranch || CurrentWriteTarget() is not { } target || target != _writeDraftTarget ||
            SelectedRemote is not { CanPublish: true } remote) return;
        var credentials = ReadSyncCredentials();
        SetUpstreamFromPanel(target, () => sync.PublishBranchAsync(target, remote, credentials),
            "Branch published and upstream configured.", "Publishing the branch…");
    }

    private void SetUpstreamFromPanel(RepositoryWriteTarget target, Func<Task> action, string success, string activity)
    {
        var draft = _writeDraftVersion;
        PendingWrite = RunRepositoryWriteAsync(target, action, success, Required<TextBlock>("SyncError"), activity: activity, afterWrite: async () =>
            {
                if (draft != _writeDraftVersion) return;
                _remoteCatalog = null;
                Required<TabStrip>("SyncTabs").SelectedIndex = 0;
                await LoadSyncViewAsync(target);
            });
    }

    private RemoteCredentials? ReadSyncCredentials()
    {
        var user = Required<TextBox>("SyncUser").Text?.Trim() ?? "";
        var token = Required<TextBox>("SyncToken").Text ?? "";
        ClearSyncCredentials();
        return user.Length == 0 && token.Length == 0 ? null : new RemoteCredentials(user, token);
    }

    private void ClearSyncCredentials()
    {
        Required<TextBox>("SyncUser").Text = null;
        Required<TextBox>("SyncToken").Text = null;
    }

    private void CloseSyncPanel()
    {
        Required<Control>("RemoteSyncPanel").IsVisible = false;
        _syncPlan = null;
        _canPublishLocalBranch = false;
        _remoteCatalog = null;
        _addingRemote = false;
        Required<TabStrip>("SyncTabs").SelectedIndex = 0;
        foreach (var name in new[] { "SyncRemotePicker", "SyncBranchPicker" })
        {
            var picker = Required<SearchablePicker>(name);
            picker.IsDropDownOpen = false;
            picker.ItemsSource = Array.Empty<RevisionOption>();
            picker.Text = null;
        }
        Required<TextBox>("RemoteAddress").Text = null;
        ClearSyncCredentials();
    }
}
