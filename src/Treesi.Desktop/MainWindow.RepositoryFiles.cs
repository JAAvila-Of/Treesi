using Avalonia.Controls;
using Treesi.Application;

namespace Treesi.Desktop;

public sealed partial class MainWindow
{
    private IRepositoryFilesReader? _repositoryFilesReader;
    private RepositoryFilesView? _repositoryFiles;
    private ContentControl FilesHost => Required<ContentControl>("RepositoryFilesHost");
    private bool RepositoryFilesVisible => FilesHost.IsVisible;

    private void InitializeRepositoryFiles(IRepositoryFilesReader? reader)
    {
        _repositoryFilesReader = reader;
        Required<Button>("BrowseFilesViewButton").Click += (_, _) => PendingInspection = ShowRepositoryFilesAsync();
    }

    /// <summary>
    /// Shows Files at a revision. With <paramref name="historyPath"/>, opens that file's history starting at the revision;
    /// with <paramref name="filePath"/>, opens that file's content.
    /// </summary>
    private async Task ShowRepositoryFilesAsync(string? atRevision = null, string? historyPath = null, string? filePath = null, TextLocation? at = null)
    {
        if (_snapshot is not { } snapshot || _repositoryFilesReader is null || (RepositoryFilesVisible && atRevision is null && filePath is null)) return;
        if (_repositoryFiles is null)
        {
            _repositoryFiles = new RepositoryFilesView();
            _repositoryFiles.Configure(_repositoryFilesReader, _history, _revisions,
                Required<SearchablePicker>("FileHistoryCommitPicker"), Required<Control>("FileHistoryHeader"), _reading);
            FilesHost.Content = _repositoryFiles;
        }
        var revision = atRevision ?? (_recentVisible ? _recentSelected?.Target.Branch : null) ?? _graphPage?.Scope.Reference ?? "HEAD";
        _loading?.Cancel();
        _readingGraph?.Cancel();
        _reviewingGraph?.Cancel();
        _comparingRevisions?.Cancel();
        ExitRecentChanges();
        CloseWorkspacePicker(false);
        CloseRevisionPicker(true, false);
        CloseComparisonOptions(false);
        Required<Control>("CommitDetailsPanel").IsVisible = false;
        SetGraphVisibility(false);
        Required<Control>("WorkspaceFrame").IsVisible = false;
        Required<Control>("HomeSurface").IsVisible = false;
        FilesHost.IsVisible = true;
        Required<Button>("FocusWorkspaceButton").IsVisible = false;
        UpdateComparisonSidebar();
        _status.Text = "Repository files · read-only";
        UpdateRepositoryFilesButton();
        if (historyPath is not null) await _repositoryFiles.OpenHistoryAsync(snapshot.Root, revision, historyPath);
        else if (filePath is not null) await _repositoryFiles.OpenFileAsync(snapshot.Root, revision, filePath, at);
        else await _repositoryFiles.OpenAsync(snapshot.Root, revision);
    }

    private void ExitRepositoryFiles()
    {
        if (!RepositoryFilesVisible) return;
        FilesHost.IsVisible = false;
        _repositoryFiles?.Close();
        UpdateRepositoryFilesButton();
    }

    private void UpdateRepositoryFilesButton()
    {
        var button = Required<Button>("BrowseFilesViewButton");
        button.IsEnabled = _repositoryFilesReader is not null && _snapshot is not null;
        button.Classes.Set("active-mode", RepositoryFilesVisible);
    }
}
