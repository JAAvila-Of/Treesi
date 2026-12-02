using Avalonia.Threading;
using Treesi.Domain;

namespace Treesi.Desktop;

public sealed partial class RepositoryFilesView
{
    private const int BlameBatchSize = 100;
    private const int BlameCacheSize = 12;
    private readonly DispatcherTimer _blameViewportTimer = new() { Interval = TimeSpan.FromMilliseconds(110) };
    private readonly HashSet<int> _loadedBlameBatches = [];
    private readonly HashSet<int> _failedBlameBatches = [];
    private CancellationTokenSource? _blameViewportRequest;
    private int _blameLineCount;
    private int _readingBlameBatch;

    private void InitializeBlameViewport()
    {
        RepositoryFileBlame.TextArea.TextView.VisualLinesChanged += (_, _) => QueueBlameViewport();
        _blameViewportTimer.Tick += async (_, _) =>
        {
            _blameViewportTimer.Stop();
            await ReadBlameViewportAsync();
        };
    }

    private async Task ShowBlameAsync(RepositoryTree tree, RepositoryFileContent content)
    {
        _blameLineCount = content.LineCount;
        _blame.ResetLines(content.LineCount);
        _blameColors.SetText(content.Text!, _sourceTokens);
        RepositoryFileBlame.TextArea.Caret.Offset = 0;
        RepositoryFileBlame.ScrollToHome();
        SelectBlameRow(1);
        RepositoryFileStatus.Text = BlameStatus(tree);
        Show(RepositoryFileBlame);
        await ReadBlameViewportAsync();
    }

    private string BlameStatus(RepositoryTree tree) => $"{ScopeLabel(tree)} · {_blameLineCount} lines";

    private void ResetBlameViewport()
    {
        _blameViewportTimer.Stop();
        Stop(ref _blameViewportRequest);
        _loadedBlameBatches.Clear();
        _failedBlameBatches.Clear();
        _blameLineCount = 0;
        _blame.ResetLines(0);
    }

    private void QueueBlameViewport()
    {
        if (!BlamePane.IsVisible || _blameLineCount == 0) return;
        var (start, end) = VisibleBlameBatches();
        if (_blameViewportRequest is not null)
        {
            if (_readingBlameBatch >= start && _readingBlameBatch <= end) return;
            Stop(ref _blameViewportRequest);
            if (_tree is { } tree) RepositoryFileStatus.Text = BlameStatus(tree);
        }
        if (FirstMissingBlameBatch(start, end) < 0) return;
        _blameViewportTimer.Stop();
        _blameViewportTimer.Start();
    }

    private (int Start, int End) VisibleBlameBatches()
    {
        var view = RepositoryFileBlame.TextArea.TextView;
        var first = 1;
        var last = 1;
        if (view.VisualLinesValid && view.VisualLines.Count > 0)
        {
            first = Math.Min(_blameLineCount, view.VisualLines[0].FirstDocumentLine.LineNumber);
            last = Math.Min(_blameLineCount, view.VisualLines[^1].LastDocumentLine.LineNumber);
        }
        var start = (Math.Max(1, first - 1) - 1) / BlameBatchSize;
        var end = (Math.Min(_blameLineCount, last + 12) - 1) / BlameBatchSize;
        return (start, end);
    }

    private int FirstMissingBlameBatch(int start, int end)
    {
        var center = (start + end) / 2;
        var nearest = -1;
        for (var batch = start; batch <= end; batch++)
            if (!_loadedBlameBatches.Contains(batch) && !_failedBlameBatches.Contains(batch) &&
                (nearest < 0 || Math.Abs(center - batch) < Math.Abs(center - nearest))) nearest = batch;
        return nearest;
    }

    private async Task ReadBlameViewportAsync()
    {
        if (!BlamePane.IsVisible || _blameLineCount == 0 || _blameViewportRequest is not null ||
            _tree is not { } tree || _file is not { } file || _reader is null) return;
        var (start, end) = VisibleBlameBatches();
        var next = FirstMissingBlameBatch(start, end);
        if (next < 0) return;
        _readingBlameBatch = next;
        var request = _blameViewportRequest = new CancellationTokenSource();
        var token = request.Token;
        var first = next * BlameBatchSize + 1;
        var count = Math.Min(BlameBatchSize, _blameLineCount - first + 1);
        RepositoryFileStatus.Text = $"{BlameStatus(tree)} · Reading attribution…";
        try
        {
            var lines = await _reader.BlameAsync(tree, file.Path, first, count, token);
            if (request != _blameViewportRequest || token.IsCancellationRequested) return;
            if (lines.Count != count)
                throw new InspectionException("invalid_git_output", "Git returned incomplete line attribution.");
            _loadedBlameBatches.Add(next);
            _blame.AddLines(lines);
            if (_loadedBlameBatches.Count > BlameCacheSize)
            {
                var distant = _loadedBlameBatches.MaxBy(batch => Math.Abs(batch - next));
                _loadedBlameBatches.Remove(distant);
                _blame.RemoveLines(distant * BlameBatchSize + 1, BlameBatchSize);
            }
            SelectBlameRow(RepositoryFileBlame.TextArea.Caret.Line);
            RepositoryFileStatus.Text = BlameStatus(tree);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (request != _blameViewportRequest) return;
            _failedBlameBatches.Add(next);
            RepositoryFileStatus.Text = $"{BlameStatus(tree)} · {ErrorMessage(error, "Line attribution could not be loaded.")}";
        }
        finally
        {
            if (request == _blameViewportRequest)
            {
                _blameViewportRequest = null;
                request.Dispose();
                QueueBlameViewport();
            }
        }
    }
}
