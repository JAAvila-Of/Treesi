using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Automation;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Treesi.Application;
using Treesi.Desktop.Appearance;
using Treesi.Desktop.Workspaces;

namespace Treesi.Desktop;

public sealed partial class MainWindow
{
    private AnchoredModalHost _modals = null!;
    private IRepositoryProfileReader? _profiles;
    private CancellationTokenSource? _readingProfiles;
    public Task PendingProfiles { get; private set; } = Task.CompletedTask;

    private void InitializeModals(GraphicsPreferences? graphics)
    {
        _modals = new(this, Required<Canvas>("ModalLayer"), Required<Border>("ModalOutside"), _motion.Reveal, _motion.Stop);
        void Register(string name, Func<Control> anchor, Action dismiss) => _modals.Register(Required<Border>(name), anchor, dismiss);
        Register("HomeSurface", () => Required<Button>("NewRepositoryTabButton"), () => Required<Control>("HomeSurface").IsVisible = false);
        Register("WorkspacePickerPanel", () => Required<Button>("WorkspacePickerButton"), () => CloseWorkspacePicker(false));
        Register("WorktreesPanel", () => _worktreesAnchor ?? Required<Button>("DiscoverWorktreesButton"), () => CloseWorktrees(false));
        Register("DiffOptionsPanel", () => Required<Button>("DiffOptionsButton"), () => CloseComparisonOptions(false));
        Register("RevisionPanel", () => _revisionPickerAnchor ?? Required<Button>("CompareRevisionsButton"), () => CloseRevisionPicker(true, false));
        Register("CommitDetailsPanel", () => Required<Button>("RevisionEndpointsButton"), () => Required<Control>("CommitDetailsPanel").IsVisible = false);
        Register("OpenRecoveryNotice", () => Required<Button>("NewRepositoryTabButton"), () => Required<Control>("OpenRecoveryNotice").IsVisible = false);
        Register("SettingsPanel", () => Required<Button>("SettingsButton"), () => Required<Control>("SettingsPanel").IsVisible = false);
        Register("CommitWritePanel", () => Required<Button>("OpenCommitButton"), () => CloseRepositoryWritePanels());
        Register("BranchWritePanel", () => Required<Button>("OpenBranchActionsButton"), () => CloseRepositoryWritePanels());
        Register("RemoteSyncPanel", () => Required<Button>("OpenSyncButton"), () => CloseRepositoryWritePanels());
        Register("MergePanel", () => Required<Button>("OpenMergeButton"), () => CloseRepositoryWritePanels());
        Register("ResolveConflictPanel", () => Required<Button>("ResolveConflictButton"), () => CloseRepositoryWritePanels());
        Register("MergeWritePanel", () => _mergeWriteSide is null ? _mergeEditor.ApplyAnchor : _mergeEditor.AcceptAnchor, () => CloseRepositoryWritePanels());
        Register("DiscardDraftsPanel", () => Required<Control>("RepositoryTabs"), () => _discardMergeDrafts = null);
        Register("StashPanel", () => Required<Button>("OpenStashButton"), () => CloseRepositoryWritePanels());
        foreach (var control in this.GetLogicalDescendants().OfType<Control>().Where(control => !string.IsNullOrEmpty(control.Name)))
            if (string.IsNullOrEmpty(AutomationProperties.GetAutomationId(control))) AutomationProperties.SetAutomationId(control, control.Name);
        foreach (var picker in this.GetLogicalDescendants().OfType<SearchablePicker>())
        {
            Control? surface = null;
            picker.DropDownOpened += (_, _) => surface = RevealPickerSurface(picker);
            picker.DropDownClosed += (_, _) => { if (surface is not null) _motion.Stop(surface); };
        }
        foreach (var picker in this.GetLogicalDescendants().OfType<ComboBox>())
        {
            Control? surface = null;
            picker.DropDownOpened += (_, _) => surface = RevealPickerSurface(picker);
            picker.DropDownClosed += (_, _) => { if (surface is not null) _motion.Stop(surface); };
        }
        Required<Button>("SettingsButton").Click += (_, _) =>
        {
            Required<ComboBox>("GraphicsModeSelector").SelectedIndex = (int)(graphics?.Saved ?? GraphicsMode.Automatic);
            Required<ComboBox>("GraphicsModeSelector").IsEnabled = graphics is not null;
            Required<Button>("SaveGraphicsSettingsButton").IsEnabled = graphics is not null;
            Required<Control>("GraphicsSaveError").IsVisible = false;
            Required<TextBlock>("GraphicsCurrentMode").Text = graphics is null ? "Graphics overrides are unavailable on this platform." : "Current session: " + (graphics.Startup == GraphicsMode.Software ? "Software compatibility" : "Automatic");
            Required<Control>("SettingsPanel").IsVisible = true;
            Required<ListBox>("SettingsGroups").Focus();
        };
        Required<ListBox>("SettingsGroups").SelectionChanged += (_, _) =>
        {
            var general = Required<ListBox>("SettingsGroups").SelectedIndex != 1;
            Required<Control>("GeneralSettings").IsVisible = general;
            Required<Control>("GraphicsSettings").IsVisible = !general;
        };
        Required<Button>("SaveGraphicsSettingsButton").Click += (_, _) =>
        {
            var mode = Required<ComboBox>("GraphicsModeSelector").SelectedIndex;
            if (graphics is null || mode is < 0 or > 1 || !graphics.Save((GraphicsMode)mode))
            { Required<Control>("GraphicsSaveError").IsVisible = true; return; }
            _status.Text = graphics.RequiresRestart ? "Graphics preference saved. Restart Treesi when you are ready to apply it." : "Graphics preference saved; no restart is needed.";
            _modals.Dismiss();
        };
    }

    private Control? RevealPickerSurface(Control picker)
    {
        var surface = picker.GetVisualDescendants().OfType<Popup>().FirstOrDefault(popup => popup.IsOpen)?.Child;
        if (surface is null) return null;
        surface.Classes.Add("transient-surface");
        surface.RenderTransformOrigin = new Avalonia.RelativePoint(.5, 0, Avalonia.RelativeUnit.Relative);
        _motion.Reveal(surface);
        return surface;
    }

    private async Task LoadRepositoryProfilesAsync(IEnumerable<WorkspaceRepositoryChoice> choices)
    {
        _readingProfiles?.Cancel(); _readingProfiles?.Dispose();
        if (_profiles is null) return;
        var cancellation = _readingProfiles = new CancellationTokenSource(); var token = cancellation.Token;
        try
        {
            await Task.WhenAll(choices.Select(async item =>
            {
                var profile = await _profiles.ReadAsync(item.Root, token);
                if (!_closed && !cancellation.IsCancellationRequested) item.SetProfile(profile);
            }));
        }
        catch (OperationCanceledException) { }
        catch (Exception) { /* Metadata is optional; repository avatars remain available. */ }
    }
}
