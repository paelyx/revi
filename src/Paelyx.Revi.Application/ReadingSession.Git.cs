namespace Paelyx.Revi.Application;

public sealed partial class ReadingSession
{
    private readonly IGitStatusReader? _git;
    private readonly CancellationTokenSource _gitLifetime = new();
    private TaskCompletionSource _gitSignal = NewSignal();
    private Task<GitReadResult>? _gitRead;
    private Task? _gitDelay;
    private long _nextBackgroundRead;
    private bool _gitRepeat;
    private long _gitContext;
    private long _readContext;
    private long _gitBoundary;
    private long _readBoundary;
    private long _confirmedBoundary;
    private long? _refreshStarted;
    private long _gitGeneration;
    private OpenCheck? _openCheck;
    private (SessionFocus Focus, bool Changes) _returnTo;

    private sealed record GitReadResult(GitStatus Status, Dictionary<string, string>? RemappedPaths);
    private sealed record OpenCheck(string Path, Task<ReadError?> Task, CancellationTokenSource Cancellation);

    public GitChanges Changes { get; } = new();
    public bool ShowingChanges { get; private set; }
    public ReadError? OpenError { get; private set; }
    public Task? GitSignal => _git is null ? null : _gitSignal.Task;
    private bool BoundaryUnconfirmed => Volatile.Read(ref _gitBoundary) != _confirmedBoundary;

    public bool IsModified(string path) => FindTab(path)?.IsModified == true;

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private void SignalGit(GitSignalKind kind)
    {
        if (kind is GitSignalKind.Context or GitSignalKind.Boundary)
            Interlocked.Increment(ref _gitContext);
        if (kind == GitSignalKind.Boundary)
            Interlocked.Increment(ref _gitBoundary);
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
        _readBoundary = Volatile.Read(ref _gitBoundary);
        _refreshStarted ??= _clock.GetTimestamp();
        _gitRead = ReadGitAsync(Root, ++_gitGeneration, _reader.CreatePathResolver(_gitLifetime.Token), _gitLifetime.Token);
    }

    private Task<GitReadResult> ReadGitAsync(
        string root,
        long generation,
        Func<string, string>? resolvePath,
        CancellationToken token)
    {
        string[]? tabPaths = null;
        string[]? treePaths = null;
        if (resolvePath is not null)
        {
            var openCount = _tabs.Count + (Preview is { SourceTab: null } ? 1 : 0);
            if (openCount > 0)
            {
                tabPaths = new string[openCount];
                for (var i = 0; i < _tabs.Count; i++)
                    tabPaths[i] = _tabs[i].Path;
                if (Preview is { SourceTab: null } preview)
                    tabPaths[^1] = preview.Path;
            }
            if (_treeRows.Count > 0)
            {
                treePaths = new string[_treeRows.Count];
                for (var i = 0; i < _treeRows.Count; i++)
                    treePaths[i] = _treeRows[i].Entry.Path;
            }
        }

        return _git!.ReadAsync(root, generation, resolvePath, token).ContinueWith(
            completed =>
            {
                if (!completed.IsCompletedSuccessfully)
                {
                    if (completed.IsFaulted)
                        _ = completed.Exception;
                    return new GitReadResult(new(GitState.Failed), null);
                }

                var status = completed.Result;
                var remapped = resolvePath is not null && status.Snapshot is { } snapshot
                    ? ReconcilePaths(snapshot, resolvePath, tabPaths, treePaths)
                    : null;
                return new GitReadResult(status, remapped);
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private static Dictionary<string, string>? ReconcilePaths(
        GitSnapshot snapshot,
        Func<string, string> resolvePath,
        string[]? tabPaths,
        string[]? treePaths)
    {
        Dictionary<string, string>? remapped = null;
        if (tabPaths is not null)
        {
            foreach (var path in tabPaths)
            {
                var resolved = resolvePath(path);
                if (resolved == path)
                    continue;
                remapped ??= new(StringComparer.Ordinal);
                remapped[path] = resolved;
                for (var (oldDir, newDir) = (Path.GetDirectoryName(path), Path.GetDirectoryName(resolved));
                    oldDir is not null && newDir is not null && oldDir != newDir;
                    oldDir = Path.GetDirectoryName(oldDir), newDir = Path.GetDirectoryName(newDir))
                {
                    remapped[oldDir] = newDir;
                }
            }
        }

        if (treePaths is not null && snapshot.CreateCaseInsensitivePaths() is { } candidates)
        {
            foreach (var path in treePaths)
            {
                if (remapped is not null && remapped.ContainsKey(path))
                    continue;
                if (snapshot.ContainsExactPath(path) || !candidates.Contains(path))
                    continue;
                var resolved = resolvePath(path);
                if (resolved != path)
                    (remapped ??= new(StringComparer.Ordinal))[path] = resolved;
            }
        }

        return remapped;
    }

    private void ApplyRemappedPaths(Dictionary<string, string> remapped)
    {
        var contentChanged = false;
        for (var i = 0; i < _tabs.Count; i++)
        {
            var tab = _tabs[i];
            if (remapped.TryGetValue(tab.Path, out var resolved) && FindTab(resolved) is null)
            {
                tab.UpdatePath(Path.GetFileName(resolved), resolved, Path.GetRelativePath(Root, resolved));
                contentChanged = true;
            }
        }

        if (Preview is not null && remapped.TryGetValue(Preview.Path, out var previewResolved))
        {
            Preview.UpdatePath(previewResolved, Path.GetRelativePath(Root, previewResolved));
            contentChanged = true;
        }

        RemapTreePaths(_rootNodes, remapped);
        if (contentChanged)
            ContentVersion++;
    }

    private void RemapTreePaths(IReadOnlyList<TreeNode> siblings, Dictionary<string, string> remapped)
    {
        HashSet<string>? occupied = null;
        for (var i = 0; i < siblings.Count; i++)
        {
            var node = siblings[i];
            var path = node.Entry.Path;
            if (remapped.TryGetValue(path, out var resolved) && TryMove(path, resolved))
            {
                var leaf = Path.GetFileName(resolved.AsSpan());
                var name = leaf.SequenceEqual(node.Entry.Name) ? node.Entry.Name : leaf.ToString();
                node.UpdatePath(name, resolved, Path.GetRelativePath(Root, resolved));
            }
            else if (node.Parent is { } parent && !Path.GetDirectoryName(path.AsSpan()).SequenceEqual(parent.Entry.Path))
            {
                var expected = Path.Combine(parent.Entry.Path, node.Entry.Name);
                if (TryMove(path, expected))
                    node.UpdatePath(node.Entry.Name, expected, Path.Combine(parent.RelativePath, node.Entry.Name));
            }

            if (node.State == TreeNodeState.Expanded)
                RemapTreePaths(node.Children, remapped);
        }

        bool TryMove(string from, string to)
        {
            if (siblings.Count == 1)
                return true;
            if (occupied is null)
            {
                occupied = new HashSet<string>(siblings.Count + 1, StringComparer.Ordinal);
                for (var i = 0; i < siblings.Count; i++)
                    occupied.Add(siblings[i].Entry.Path);
            }
            if (!occupied.Add(to))
                return false;
            occupied.Remove(from);
            return true;
        }
    }

    private bool UpdateGit()
    {
        if (BoundaryUnconfirmed)
            CancelOpen();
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

        var result = read.IsCompletedSuccessfully ? read.Result : new GitReadResult(new(GitState.Failed), null);
        var status = result.Status;
        if (status.Snapshot is { } snapshot && snapshot.Generation != _gitGeneration)
            return false;

        if (result.RemappedPaths is { Count: > 0 } remapped)
            ApplyRemappedPaths(remapped);

        var boundaryChanged = _readBoundary != _confirmedBoundary;
        if (status.State != GitState.Failed)
            _confirmedBoundary = _readBoundary;

        var old = Changes.Selected?.FullPath;
        Changes.Apply(status, repeat, resetOnFailure: boundaryChanged);
        if (Changes.Selected?.FullPath != old || BoundaryUnconfirmed)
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
        if (Focus != SessionFocus.Changes || Changes.Selected is not { } file || _close is not null || BoundaryUnconfirmed)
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
        if (Focus != SessionFocus.Changes || Changes.Selected?.FullPath != check.Path || BoundaryUnconfirmed)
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
