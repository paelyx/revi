namespace Paelyx.Revi.Application;

public sealed partial class ReadingSession
{
    private sealed record Work(long Id, HighlightRequest Request, CancellationTokenSource Cancellation,
        CancellationTokenSource Window, Task<HighlightLines> Task);

    private readonly ISyntaxHighlighter? _highlighter;
    private readonly List<DocumentChange> _changes = [];
    private Guid _changeDocument;
    private int _insertedLength;
    private Work? _highlight;
    private HighlightRequest? _wanted;
    private long _highlightId;
    private (Guid Document, long Revision) _colored;
    private HighlightLines? _colors;
    private bool _failed;

    private void RecordChange(DocumentTab tab)
    {
        if (_highlighter is null || !tab.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            return;

        CancelHighlight();
        var change = tab.LastChange;
        if (_changeDocument != tab.DocumentId || _changes.Count == 64 || _insertedLength + change.Inserted.Length > FilePreview.MaxBytes)
        {
            _changes.Clear();
            _insertedLength = 0;
        }
        _changeDocument = tab.DocumentId;
        _insertedLength += change.Inserted.Length;
        _changes.Add(change);

        if (_colored != (tab.DocumentId, change.Before) || _colors is null || change.LineDelta != 0)
            return;

        var line = tab.Content!.Lines[change.Start.Line];
        try
        {
            if (_highlighter.TryEdit(_colors, change, line) is { } updated)
            {
                _colored = (tab.DocumentId, change.After);
                _colors = updated;
            }
        }
        catch (Exception)
        {
            // Let the next frame request background highlighting without interrupting the edit.
            _colors = null;
        }
    }

    private void CancelHighlight()
    {
        _highlight?.Cancellation.Cancel();
        CancelWindow();
    }

    private void CancelWindow()
    {
        _wanted = null;
        _failed = false;
        _highlightId++;
        _highlight?.Window.Cancel();
    }

    private void ReleaseHighlights(Guid documentId)
    {
        if (_colored.Document == documentId)
        {
            _colors = null;
            _colored = default;
        }
        if (_changeDocument == documentId)
        {
            _changes.Clear();
            _insertedLength = 0;
            _changeDocument = default;
        }
        _highlighter?.Release(documentId);
    }

    public bool IsCSharp => (Preview?.Path ?? ActiveTab?.Path)?.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) == true;

    // Called after following the caret. Never delay the first frame for a new snapshot.
    public HighlightLines? HighlightVisibleLines(int rows)
    {
        if (_highlighter is null || _disposed || ShouldQuit || rows <= 0
            || DisplayedSnapshot is not { Content: { Error: null, Lines.Count: > 0 } file } snapshot
            || !IsCSharp
            || (file.Lines.Count == 1 && file.Lines[0].Length == 0))
            return null;

        var first = FirstLine;
        var end = first + Math.Min(rows, file.Lines.Count - first);
        var ready = _colored == (snapshot.DocumentId, snapshot.Revision) ? _colors : null;
        if (_failed || (ready is not null && ready.FirstLine <= first && ready.FirstLine + ready.Lines.Length >= end))
        {
            if (_wanted is not null)
                CancelWindow();
            return ready;
        }

        if (_wanted is null || _wanted.FirstLine > first || _wanted.FirstLine + _wanted.LineCount < end)
        {
            CancelWindow();
            var margin = 2 * Math.Min(rows, 256);
            var start = Math.Max(0, first - margin);
            var count = end - start + Math.Min(margin, file.Lines.Count - end);
            _wanted = new(snapshot, start, count, _changeDocument == snapshot.DocumentId ? [.. _changes] : []);
            if (_highlight is null)
                StartHighlight();
        }
        return ready;
    }

    private void StartHighlight()
    {
        var cancellation = new CancellationTokenSource();
        var window = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
        var request = _wanted! with { WindowCancellation = window.Token };
        Task<HighlightLines> task;
        try
        {
            task = _highlighter!.HighlightAsync(request, cancellation.Token);
        }
        catch (Exception error)
        {
            task = Task.FromException<HighlightLines>(error);
        }
        _highlight = new(_highlightId, request, cancellation, window, task);
        _pendingDirty = true;
    }

    private bool UpdateHighlight()
    {
        if (_highlight is not { Task.IsCompleted: true } work)
            return false;

        _highlight = null;
        _pendingDirty = true;
        work.Window.Dispose();
        work.Cancellation.Dispose();
        if (work.Task.IsFaulted)
            _ = work.Task.Exception;

        var snapshot = work.Request.Snapshot;
        if (work.Id != _highlightId || DisplayedSnapshot is not { } current
            || current.DocumentId != snapshot.DocumentId || current.Revision != snapshot.Revision)
        {
            if (_wanted is not null)
                StartHighlight();
            return false;
        }

        _wanted = null;
        if (!work.Task.IsCompletedSuccessfully || work.Task.Result is not { } result
            || result.FirstLine != work.Request.FirstLine || result.Lines.Length != work.Request.LineCount)
        {
            _failed = true;
            return false;
        }

        _colored = (snapshot.DocumentId, snapshot.Revision);
        _colors = result;
        _changes.Clear();
        _insertedLength = 0;
        ContentVersion++;
        return true;
    }
}
