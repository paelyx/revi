namespace Paelyx.Revi.Application;

public sealed partial class ReadingSession
{
    private sealed record SearchWork(DocumentSearch Search, long Id, DocumentSnapshot Snapshot,
        CancellationTokenSource Cancellation, Task<SearchMatches> Task);

    private SearchWork? _searchWork;
    internal Func<DocumentSnapshot, string, CancellationToken, Task<SearchMatches>> FindAsync { get; init; } =
        static (snapshot, query, token) => Task.Run(() => SearchMatches.Find(snapshot, query, token), token);

    public DocumentSearch? Search { get; private set; }

    public bool OpenSearch()
    {
        if (_disposed || ShouldQuit || ClosePrompt is not null || ConfirmReload || Search is not null
            || Editor is not { Content.Error: null } tab)
            return false;

        // A pending save can finish between keystrokes. Keep Find's owner open.
        if (_close?.Targets.Contains(tab) == true)
            CancelClose();
        CancelReveal();
        Search = new(tab);
        RequestSearch(Search);
        return true;
    }

    public bool CloseSearch()
    {
        if (Search is not { } search)
            return false;
        if (search.Pending)
            search.Owner.RestoreView(search.Origin);
        CancelSearch();
        return true;
    }

    private void CancelSearch()
    {
        if (Search is null)
            return;
        _searchWork?.Cancellation.Cancel();
        Search = null;
        ContentVersion++;
    }

    public bool InsertSearchText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (Search is not { } search || text.Length == 0 || text.AsSpan().ContainsAny('\r', '\n', '\0'))
            return false;

        search.Replace(search.Caret, search.Caret, text);
        RequestSearch(search);
        return true;
    }

    public bool DeleteSearchText(bool forward)
    {
        if (Search is not { } search)
            return false;
        var end = search.Step(forward);
        if (end == search.Caret)
            return false;
        search.Replace(Math.Min(end, search.Caret), Math.Max(end, search.Caret), "");
        RequestSearch(search);
        return true;
    }

    public bool MoveSearchCaret(bool forward, bool edge = false)
    {
        if (Search is not { } search)
            return false;
        var target = edge ? forward ? search.Query.Length : 0 : search.Step(forward);
        if (target == search.Caret)
            return false;
        search.Caret = target;
        ContentVersion++;
        return true;
    }

    public bool MoveMatch(bool forward)
    {
        if (Search is not { } search || (!search.Pending && search.Count <= 1))
            return false;
        search.Navigate(forward ? 1 : -1);
        ContentVersion++;
        return true;
    }

    private void RequestSearch(DocumentSearch search)
    {
        search.Begin(++_nextRequestId);
        ContentVersion++;
        // Keep only the newest query while the previous scan winds down.
        if (_searchWork is not null)
            _searchWork.Cancellation.Cancel();
        else if (search.Pending)
            StartSearch(search);
    }

    private void StartSearch(DocumentSearch search)
    {
        var snapshot = search.Owner.Snapshot!.Value;
        var cancellation = new CancellationTokenSource();
        var task = FindAsync(snapshot, search.Query, cancellation.Token);
        _searchWork = new(search, search.RequestId, snapshot, cancellation, task);
        _pendingDirty = true;
    }

    private bool UpdateSearch()
    {
        if (_searchWork is not { Task.IsCompleted: true } work)
            return false;

        _searchWork = null;
        _pendingDirty = true;
        work.Cancellation.Dispose();
        if (work.Task.IsFaulted)
            _ = work.Task.Exception;

        if (Search is not { Pending: true } search)
            return false;
        if (search != work.Search || search.RequestId != work.Id)
        {
            StartSearch(search);
            return false;
        }
        if (search.Owner != Editor || search.Owner.DocumentId != work.Snapshot.DocumentId
            || search.Owner.Revision != work.Snapshot.Revision)
        {
            CancelSearch();
            return true;
        }

        search.Complete(work.Task.IsCompletedSuccessfully ? work.Task.Result : null);
        ContentVersion++;
        return true;
    }
}
