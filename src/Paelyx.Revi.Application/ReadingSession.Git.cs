namespace Paelyx.Revi.Application;

public sealed partial class ReadingSession
{
    private readonly IGitStatusReader? _git;
    private readonly CancellationTokenSource _gitLifetime = new();
    private TaskCompletionSource _gitSignal = NewSignal();
    private Task<GitStatus>? _gitRead;
    private Task? _gitDelay;
    private long _nextBackgroundRead;
    private bool _gitRepeat;
    private long _gitContext;
    private long _readContext;
    private long? _refreshStarted;
    private long _gitGeneration;
    private OpenCheck? _openCheck;
    private (SessionFocus Focus, bool Changes) _returnTo;

    private sealed record OpenCheck(string Path, Task<ReadError?> Task, CancellationTokenSource Cancellation);

    public GitChanges Changes { get; } = new();
    public bool ShowingChanges { get; private set; }
    public ReadError? OpenError { get; private set; }
    public Task? GitSignal => _git is null ? null : _gitSignal.Task;

    public bool IsModified(string path) => FindTab(path)?.IsModified == true;

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private void SignalGit(GitSignalKind kind)
    {
        if (kind == GitSignalKind.Context)
            Interlocked.Increment(ref _gitContext);
        Volatile.Read(ref _gitSignal).TrySetResult();
    }

    private void RefreshGit(bool delayed = false)
    {
        if (_git is null || IsLoadingDirectory || DirectoryError is not null)
            return;
        if (_gitRead is not null)
        {
            _gitRepeat = true;
            return;
        }

        _pendingDirty = true;
        if (delayed)
        {
            // Collect related events without extending the deadline on every write.
            // During sustained writes, start at most three background reads per second.
            var delay = Math.Max(80, _nextBackgroundRead - Environment.TickCount64);
            _gitDelay ??= Task.Delay((int)delay, _gitLifetime.Token);
            return;
        }

        if (_gitDelay is not null)
            _nextBackgroundRead = Environment.TickCount64 + 350;
        _gitDelay = null;
        _readContext = Volatile.Read(ref _gitContext);
        _refreshStarted ??= _clock.GetTimestamp();
        _gitRead = _git.ReadAsync(Root, ++_gitGeneration, _reader.CreatePathResolver(_gitLifetime.Token), _gitLifetime.Token);
    }

    private bool UpdateGit()
    {
        if (_gitSignal.Task.IsCompleted)
        {
            Interlocked.Exchange(ref _gitSignal, NewSignal());
            RefreshGit(delayed: true);
        }
        if (_gitDelay is { IsCompleted: true })
            RefreshGit();

        if (_gitRead is not { IsCompleted: true } read)
            return false;
        _gitRead = null;
        _pendingDirty = true;
        if (read.IsFaulted)
            _ = read.Exception;
        var contextChanged = _readContext != Volatile.Read(ref _gitContext);
        var repeat = _gitRepeat || contextChanged;
        if (repeat)
        {
            _gitRepeat = false;
            RefreshGit(delayed: true);
            // Debounce short bursts, but publish progress during sustained writes.
            if (contextChanged)
            {
                _refreshStarted = null;
                return false;
            }
            if (_clock.GetElapsedTime(_refreshStarted!.Value).TotalMilliseconds < 500)
                return false;
        }
        else
            _refreshStarted = null;

        var status = read.IsCompletedSuccessfully ? read.Result : new GitStatus(GitState.Failed);
        if (status.Snapshot is { } snapshot && snapshot.Generation != _gitGeneration)
            return false;

        var old = Changes.Selected?.FullPath;
        Changes.Apply(status, repeat);
        if (Changes.Selected?.FullPath != old)
            CancelOpen();
        TreeVersion++;
        return true;
    }

    public bool FocusChanges()
    {
        CancelReveal();
        CancelOpen();
        if (Focus != SessionFocus.Changes)
        {
            _returnTo = (Focus, ShowingChanges);
            CloseSearch();
            if (Focus == SessionFocus.Document)
                Flush(ActiveTab);
            ShowingChanges = true;
            Focus = SessionFocus.Changes;
            ContentVersion++;
        }
        if (_git is null || DirectoryError is not null)
            Changes.Apply(new(_git is null ? GitState.Unavailable : GitState.Failed));
        else if (_gitRead is null || Changes.State != GitState.Loading)
            RefreshGit();
        TreeVersion++;
        return true;
    }

    public bool EscapeChanges()
    {
        CancelOpen();
        CancelReveal();
        ShowingChanges = _returnTo.Changes;
        Focus = _returnTo.Focus == SessionFocus.Document && ActiveTab is not null ? SessionFocus.Document : SessionFocus.Tree;
        if (Focus == SessionFocus.Tree)
            ShowingChanges = false;
        TreeVersion++;
        ContentVersion++;
        return true;
    }

    public bool MoveChange(int delta) => ChangeSelection(Changes.Move(delta));
    public bool NavigateChange(bool right) => ChangeSelection(Changes.Navigate(right));

    private bool ChangeSelection(bool moved)
    {
        CancelReveal();
        if (moved)
        {
            CancelOpen();
            TreeVersion++;
        }
        return moved;
    }

    public bool OpenChange()
    {
        if (Focus != SessionFocus.Changes || Changes.Selected is not { } file || _close is not null)
            return false;

        CancelReveal();
        CancelOpen();
        var cts = new CancellationTokenSource();
        _openCheck = new(file.FullPath, _reader.CheckFileAsync(file.FullPath, cts.Token), cts);
        _pendingDirty = true;
        TreeVersion++;
        return true;
    }

    private bool FinishOpen()
    {
        if (_openCheck is not { Task.IsCompleted: true } check)
            return false;

        _openCheck = null;
        check.Cancellation.Dispose();
        _pendingDirty = true;
        if (check.Task.IsFaulted)
            _ = check.Task.Exception;
        if (Focus != SessionFocus.Changes || Changes.Selected?.FullPath != check.Path)
            return false;
        OpenError = check.Task.IsCompletedSuccessfully ? check.Task.Result : ReadError.ReadFailed;
        if (OpenError is not null)
        {
            TreeVersion++;
            return true;
        }
        return OpenDocument(Path.GetFileName(check.Path), check.Path, Path.GetRelativePath(Root, check.Path), reusePreview: null);
    }

    private void CancelOpen()
    {
        if (_openCheck is { } check)
        {
            CancelAndDispose(check.Cancellation);
            _openCheck = null;
            _pendingDirty = true;
        }
        if (OpenError is not null)
        {
            OpenError = null;
            TreeVersion++;
        }
    }
}
