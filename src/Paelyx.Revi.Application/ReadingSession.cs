namespace Paelyx.Revi.Application;

public sealed partial class ReadingSession : IDisposable
{
    private readonly IProjectReader _reader;
    private readonly List<TreeNode> _rootNodes = [];
    private readonly List<TreeNode> _treeRows = [];
    private readonly List<int> _expandedRows = [];
    private int _lastCollapsedBeforeFirstExpanded = -1;
    private int _firstCollapsedAfterLastExpanded = -1;
    private readonly List<DocumentTab> _tabs = [];
    private readonly List<DirectoryRead> _directoryReads = [];
    private readonly List<TabRead> _tabReads = [];
    private RootDirectoryRead? _rootRead;
    private PreviewRead? _previewRead;
    private RevealRequest? _reveal;
    private Task? _pendingRead;
    private bool _pendingDirty = true;
    private long _nextRequestId;
    private bool _disposed;

    public ReadingSession(string startPath, IProjectReader reader, IFileWriter? writer = null,
        EditorSettings? settings = null, TimeProvider? clock = null, ISyntaxHighlighter? highlighter = null, IGitStatusReader? git = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        _reader = reader;
        _highlighter = highlighter;
        _writer = writer;
        Settings = settings ?? new EditorSettings();
        _clock = clock ?? TimeProvider.System;
        Root = startPath;
        _git = git;
        if (git is not null)
            git.Changed += SignalGit;

        var cts = new CancellationTokenSource();
        _rootRead = new RootDirectoryRead(reader.ReadRootAsync(startPath, cts.Token), cts);
    }

    public string Root { get; private set; }
    public bool IsLoadingDirectory => _rootRead is not null;
    public ReadError? DirectoryError { get; private set; }
    public ReadError? RevealError { get; private set; }
    public bool IsRevealing => _reveal is not null;
    public SessionFocus Focus { get; private set; } = SessionFocus.Tree;
    public IReadOnlyList<TreeNode> TreeRows => _treeRows;
    public int SelectedIndex { get; private set; } = -1;
    public TreeNode? SelectedNode => SelectedIndex < 0 ? null : _treeRows[SelectedIndex];
    public ProjectEntry? Selected => SelectedNode?.Entry;
    public IReadOnlyList<DocumentTab> Tabs => _tabs;
    public DocumentTab? ActiveTab
    {
        get;
        private set
        {
            if (field != value)
            {
                CloseSearch();
                CancelHighlight();
            }
            field = value;
        }
    }

    public DocumentPreview? Preview
    {
        get;
        private set
        {
            if (field != value)
            {
                CloseSearch();
                CancelHighlight();
                if (field is { SourceTab: null, Snapshot: { } previous } && ActiveTab?.DocumentId != previous.DocumentId)
                    ReleaseHighlights(previous.DocumentId);
            }
            field = value;
        }
    }

    private DocumentSnapshot? DisplayedSnapshot => Preview is not null ? Preview.Snapshot : ActiveTab?.Snapshot;
    public FilePreview? DisplayedContent => DisplayedSnapshot?.Content;
    public int FirstLine => Preview?.FirstLine ?? ActiveTab?.FirstLine ?? 0;
    public int FirstColumn => Preview is null ? ActiveTab?.FirstColumn ?? 0 : 0;
    public long TreeVersion { get; private set; }
    public long ContentVersion { get; private set; }

    public Task? PendingRead
    {
        get
        {
            if (_pendingDirty)
            {
                _pendingRead = BuildPendingRead();
                _pendingDirty = false;
            }

            return _pendingRead;
        }
    }

    // Only the UI thread updates the session. Request identity and ownership
    // discard stale directory, tab and preview results, including errors.
    public bool UpdateReads()
    {
        var changed = UpdateWrites();

        if (_rootRead is { Task.IsCompleted: true } rootRead)
        {
            _rootRead = null;
            _pendingDirty = true;
            rootRead.Cancellation.Dispose();

            var listing = ExtractDirectoryListing(rootRead.Task, Root);
            if (listing is not null)
            {
                Root = listing.Root;
                DirectoryError = listing.Error;
                _rootNodes.Clear();
                foreach (var entry in listing.Entries)
                    _rootNodes.Add(new TreeNode(entry, entry.Name, depth: 0, parent: null));

                RebuildTreeRows(preserveSelection: false);
                if (listing.Error is null)
                {
                    var index = FindInitialFile(listing.RequestedFile);
                    if (index >= 0)
                    {
                        SelectedIndex = index;
                        var node = _treeRows[index];
                        OpenTab(node.Entry.Name, node.Entry.Path, node.RelativePath, reusePreview: null);
                    }
                    else if (listing.RequestedFile is not null)
                    {
                        DirectoryError = ReadError.NotFound;
                    }
                    else if (_treeRows.Count > 0)
                    {
                        SelectedIndex = 0;
                    }
                    RefreshGit();
                }
                if (DirectoryError is not null && ShowingChanges)
                    Changes.Apply(new(GitState.Failed));

                TreeVersion++;
                ContentVersion++;
                changed = true;
            }
        }

        if (_previewRead is { Task.IsCompleted: true } previewRead)
        {
            _previewRead = null;
            _pendingDirty = true;
            previewRead.Cancellation.Dispose();

            if (Preview is { } preview
                && ReferenceEquals(preview, previewRead.Preview)
                && preview.PendingReadId == previewRead.Id)
            {
                var content = ExtractFilePreview(previewRead.Task);
                if (content is not null)
                {
                    preview.ApplyRead(content);
                    ContentVersion++;
                    changed = true;
                }
            }
        }

        for (var i = _tabReads.Count - 1; i >= 0; i--)
        {
            var tabRead = _tabReads[i];
            if (!tabRead.Task.IsCompleted)
                continue;

            _tabReads.RemoveAt(i);
            _pendingDirty = true;
            tabRead.Cancellation.Dispose();

            if (tabRead.Tab.PendingReadId != tabRead.Id)
                continue;

            var content = ExtractFilePreview(tabRead.Task);
            var tab = tabRead.Tab;
            var reloading = tab.Content is not null;
            if (reloading && content is not { CanEdit: true })
            {
                tab.ClearPendingRead();
                tab.SaveError = SaveError.ReloadFailed;
                ContentVersion++;
                changed = true;
                continue;
            }
            if (content is null)
            {
                tab.ClearPendingRead();
                continue;
            }

            if (reloading)
                ReleaseHighlights(tab.DocumentId);
            tab.ApplyRead(content);
            if (Search is { } search && search.Owner == tab)
            {
                // Keep input in Find, but anchor the new scan to the reloaded document.
                Search = new(tab, search.Query, search.Caret);
                RequestSearch(Search);
            }
            if (reloading && ClosePrompt?.Contains(tab) == true)
            {
                ClosePrompt = null;
                ConfirmCloseConflict = false;
            }
            if (CloseBlockedBy == tab)
                CloseBlockedBy = null;
            var updatedPreview = Preview?.SourceTab == tab;
            if (updatedPreview || (Preview is null && ActiveTab == tab))
                CancelHighlight();

            if (ActiveTab == tab || updatedPreview || reloading)
                ContentVersion++;

            changed = true;
        }

        // Writes and reloads can both change the set of unsaved files. Closing
        // may cancel other reads, so wait until the tab read loop has finished.
        if (_close is not null && ClosePrompt is null)
            changed |= FinishClose();

        var treeChanged = false;
        for (var i = _directoryReads.Count - 1; i >= 0; i--)
        {
            var directoryRead = _directoryReads[i];
            if (!directoryRead.Task.IsCompleted)
                continue;

            _directoryReads.RemoveAt(i);
            _pendingDirty = true;
            directoryRead.Cancellation.Dispose();

            var node = directoryRead.Node;
            if (node.State != TreeNodeState.Loading || node.PendingReadId != directoryRead.Id)
                continue;

            var listing = ExtractDirectoryListing(directoryRead.Task, node.Entry.Path);
            if (listing is null)
            {
                node.Collapse();
                treeChanged = true;
                continue;
            }

            var error = listing.Error ?? (listing.RequestedFile is not null ? ReadError.ReadFailed : null);
            if (error is { } readError)
                node.Fail(readError);
            else
                node.ApplyChildren(listing.Entries);

            treeChanged = true;
        }

        if (treeChanged)
        {
            RebuildTreeRows(preserveSelection: true);
            TreeVersion++;
            changed = true;
        }

        // A directory outside the route may also have shifted the target row.
        if (_reveal is { Directory: { State: not TreeNodeState.Loading } directory } waiting)
        {
            if (directory.State == TreeNodeState.Expanded)
                ContinueReveal(waiting, directory, directory.Children, directory.Depth + 1, freshlyLoaded: true);
            else
                FailReveal(directory.Error ?? ReadError.ReadFailed);
        }

        if (_reveal is { Check: { Task.IsCompleted: true } check } reveal)
        {
            FinishReveal(reveal, check);
            changed = true;
        }

        if (_reveal is { Refresh: { Task.IsCompleted: true } refresh } refreshing)
        {
            FinishRevealRefresh(refreshing, refresh);
            changed = true;
        }

        changed |= UpdateGit();
        changed |= FinishOpen();
        changed |= UpdateHighlight();
        changed |= UpdateSearch();
        return changed;
    }

    public bool RevealActiveFile()
    {
        CancelOpen();
        if (ActiveTab is not { } tab)
            return false;

        // A repeated command can reuse an in-flight expansion or refresh,
        // but must re-check file availability before committing the reveal.
        if (_reveal is { } pending
            && ReferenceEquals(pending.Tab, tab)
            && (pending.Directory is not null || pending.Refresh is not null))
        {
            _reveal = pending with { Id = ++_nextRequestId, Verified = false };
            return true;
        }

        CancelReveal();
        var relative = Path.GetRelativePath(Root, tab.Path);
        var parts = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (Path.IsPathRooted(relative) || parts[0] is ".." or ".")
        {
            FailReveal(ReadError.OutsideRoot);
            return true;
        }

        ContinueReveal(new RevealRequest(++_nextRequestId, tab, parts), parent: null, _rootNodes, depth: 0, freshlyLoaded: false);
        return true;
    }

    private void ContinueReveal(
        RevealRequest request,
        TreeNode? parent,
        IReadOnlyList<TreeNode> nodes,
        int depth,
        bool freshlyLoaded)
    {
        while (true)
        {
            var last = depth == request.Parts.Length - 1;
            var node = nodes.FirstOrDefault(child => last
                ? child.Entry.Path == request.Tab.Path
                : child.Entry.Name == request.Parts[depth]);
            if (node is null || node.Entry.IsDirectory == last)
            {
                if (!freshlyLoaded)
                {
                    StartFileCheck(request, target: null, parent, pendingMerges: null);
                    return;
                }

                FailReveal(ReadError.NotFound);
                return;
            }

            if (last)
            {
                StartFileCheck(request, node, refreshParent: null, pendingMerges: null);
                return;
            }

            if (node.State != TreeNodeState.Expanded)
            {
                var expand = node.State == TreeNodeState.Collapsed;
                _reveal = request with { Directory = node, OwnsExpansion = expand };
                if (expand)
                    StartExpansion(node, request.Id);
                return;
            }

            parent = node;
            nodes = node.Children;
            depth++;
            freshlyLoaded = false;
        }
    }

    private void StartFileCheck(
        RevealRequest request,
        TreeNode? target,
        TreeNode? refreshParent,
        IReadOnlyList<PendingMerge>? pendingMerges)
    {
        var cts = new CancellationTokenSource();
        var check = new FileCheck(target, refreshParent, pendingMerges, _reader.CheckFileAsync(request.Tab.Path, cts.Token), cts);
        _reveal = request with { Directory = null, Check = check, Refresh = null };
        _pendingDirty = true;
    }

    private void FinishReveal(RevealRequest request, FileCheck check)
    {
        _reveal = null;
        _pendingDirty = true;
        check.Cancellation.Dispose();
        if (ActiveTab != request.Tab)
        {
            TreeVersion++;
            return;
        }

        if (check.Target is { RowIndex: < 0 })
        {
            TreeVersion++;
            return;
        }

        if (check.Task.IsFaulted)
            _ = check.Task.Exception;

        var error = check.Task.IsCompletedSuccessfully ? check.Task.Result : ReadError.ReadFailed;
        if (error is { } failure)
        {
            FailReveal(failure);
            return;
        }

        if (check.Target is { } target)
        {
            CompleteReveal(request.Tab, target);
            return;
        }

        if (check.PendingMerges is { } pendingMerges)
        {
            CommitPendingMerges(request.Tab, pendingMerges);
            return;
        }

        if (!IsRefreshRootValid(check.RefreshParent))
        {
            TreeVersion++;
            return;
        }

        var refreshPath = check.RefreshParent?.Entry.Path ?? Root;
        var depth = check.RefreshParent is { } parent ? parent.Depth + 1 : 0;
        var cts = new CancellationTokenSource();
        var refresh = new RefreshRead(check.RefreshParent, refreshPath, depth, _reader.ReadDirectoryAsync(refreshPath, cts.Token), cts);
        _reveal = request with { Directory = null, Check = null, Refresh = refresh, Verified = true };
        _pendingDirty = true;
    }

    private void FinishRevealRefresh(RevealRequest request, RefreshRead refresh)
    {
        _reveal = null;
        _pendingDirty = true;
        refresh.Cancellation.Dispose();
        if (ActiveTab != request.Tab)
        {
            TreeVersion++;
            return;
        }

        var rootParent = request.PendingMerges is { Count: > 0 } existing ? existing[0].Parent : refresh.Parent;
        if (!IsRefreshRootValid(rootParent))
        {
            TreeVersion++;
            return;
        }

        var listing = ExtractDirectoryListing(refresh.Task, refresh.Path);
        if (listing is null)
        {
            TreeVersion++;
            return;
        }

        var error = listing.Error ?? (listing.RequestedFile is not null ? ReadError.ReadFailed : null);
        if (error is { } failure)
        {
            FailReveal(failure);
            return;
        }

        var last = refresh.Depth == request.Parts.Length - 1;
        var match = FindEntry(listing.Entries, request.Tab.Path, request.Parts[refresh.Depth], last);
        if (match is null || match.IsDirectory == last)
        {
            FailReveal(ReadError.NotFound);
            return;
        }

        var merge = new PendingMerge(refresh.Parent, refresh.Path, listing.Entries);
        var merges = request.PendingMerges is { Count: > 0 } previous
            ? (IReadOnlyList<PendingMerge>)[.. previous, merge]
            : [merge];

        if (!last)
        {
            var cts = new CancellationTokenSource();
            var nextRefresh = new RefreshRead(Parent: null, match.Path, refresh.Depth + 1, _reader.ReadDirectoryAsync(match.Path, cts.Token), cts);
            _reveal = request with { Refresh = nextRefresh, PendingMerges = merges };
            _pendingDirty = true;
            return;
        }

        if (!request.Verified)
        {
            StartFileCheck(request with { PendingMerges = merges }, target: null, refreshParent: null, merges);
            return;
        }

        CommitPendingMerges(request.Tab, merges);
    }

    private void CommitPendingMerges(DocumentTab tab, IReadOnlyList<PendingMerge> merges)
    {
        if (!IsRefreshRootValid(merges[0].Parent))
        {
            TreeVersion++;
            return;
        }

        IReadOnlyList<TreeNode> nodes;
        if (merges[0].Parent is { } dir)
        {
            var removed = dir.MergeChildren(merges[0].Entries);
            for (var i = 0; i < removed.Count; i++)
                CancelSubtreeReads(removed[i]);
            nodes = dir.Children;
        }
        else
        {
            var removed = TreeNode.MergeEntries(
                _rootNodes,
                merges[0].Entries,
                entry => new TreeNode(entry, entry.Name, depth: 0, parent: null));
            for (var i = 0; i < removed.Count; i++)
                CancelSubtreeReads(removed[i]);
            nodes = _rootNodes;
        }

        for (var i = 1; i < merges.Count; i++)
        {
            var child = nodes.FirstOrDefault(node => node.Entry.IsDirectory && node.Entry.Path == merges[i].Path);
            if (child is null)
            {
                RebuildTreeRows(preserveSelection: true);
                FailReveal(ReadError.NotFound);
                return;
            }

            child.ApplyChildren(merges[i].Entries);
            nodes = child.Children;
        }

        var target = nodes.FirstOrDefault(node => !node.Entry.IsDirectory && node.Entry.Path == tab.Path);
        RebuildTreeRows(preserveSelection: true);
        if (target is null || target.RowIndex < 0)
        {
            FailReveal(ReadError.NotFound);
            return;
        }

        CompleteReveal(tab, target);
    }

    private static bool IsRefreshRootValid(TreeNode? rootParent) =>
        rootParent is null || (rootParent.State == TreeNodeState.Expanded && rootParent.RowIndex >= 0);

    private static ProjectEntry? FindEntry(IReadOnlyList<ProjectEntry> entries, string targetPath, string name, bool last)
    {
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (last ? entry.Path == targetPath : entry.Name == name)
                return entry;
        }

        return null;
    }

    private void CompleteReveal(DocumentTab tab, TreeNode target)
    {
        _reveal = null;
        _pendingDirty = true;
        if (ActiveTab != tab || target.RowIndex < 0)
        {
            TreeVersion++;
            return;
        }

        CloseSearch();
        if (Focus == SessionFocus.Document)
            Flush(tab);
        if (ClearPreview() || Focus != SessionFocus.Tree)
            ContentVersion++;
        SelectedIndex = target.RowIndex;
        ShowingChanges = false;
        Focus = SessionFocus.Tree;
        TreeVersion++;
    }

    private void FailReveal(ReadError error)
    {
        _reveal = null;
        RevealError = error;
        TreeVersion++;
    }

    private void ReleaseRevealForNode(TreeNode? node)
    {
        if (_reveal is { OwnsExpansion: true, Directory: { } directory } && ReferenceEquals(directory, node))
            _reveal = _reveal with { OwnsExpansion = false };

        CancelReveal();
    }

    private void CancelReveal()
    {
        var treeChanged = false;
        if (RevealError is not null)
        {
            RevealError = null;
            treeChanged = true;
        }

        if (_reveal is { Check: { } check })
        {
            CancelAndDispose(check.Cancellation);
            _pendingDirty = true;
            treeChanged = true;
        }
        else if (_reveal is { Refresh: { } refresh })
        {
            CancelAndDispose(refresh.Cancellation);
            _pendingDirty = true;
            treeChanged = true;
        }
        else if (_reveal is { OwnsExpansion: true, Directory: { } directory })
        {
            CancelSubtreeReads(directory);
            directory.Collapse();
            RebuildTreeRows(preserveSelection: true);
            treeChanged = true;
        }
        else if (_reveal is not null)
        {
            treeChanged = true;
        }

        _reveal = null;
        if (treeChanged)
            TreeVersion++;
    }

    public bool FocusTree()
    {
        CancelOpen();
        CancelReveal();
        if (Focus == SessionFocus.Tree)
            return false;

        CloseSearch();
        Flush(ActiveTab);
        ShowingChanges = false;
        Focus = SessionFocus.Tree;
        TreeVersion++;
        ContentVersion++;
        return true;
    }

    public bool MoveSelection(int direction) =>
        direction == 0 ? false : MoveSelectionBy(Math.Sign(direction));

    public bool MoveSelectionBy(int delta)
    {
        if (_reveal is not null || RevealError is not null)
            CancelReveal();

        if (delta == 0 || _treeRows.Count == 0)
            return false;

        if (SelectedIndex < 0)
        {
            if (DirectoryError != ReadError.NotFound)
                return false;

            DirectoryError = null;
            SelectedIndex = delta > 0 ? 0 : _treeRows.Count - 1;
            TreeVersion++;
            ContentVersion++;
            return true;
        }

        var index = Math.Clamp(SelectedIndex + delta, 0, _treeRows.Count - 1);
        if (index == SelectedIndex)
            return false;

        SelectedIndex = index;
        TreeVersion++;
        return true;
    }

    public bool MoveExpandedDirectory(int direction)
    {
        CancelReveal();
        if (SelectedIndex < 0 || direction == 0 || _expandedRows.Count == 0)
            return false;

        var pos = _expandedRows.BinarySearch(SelectedIndex);
        int target;
        if (direction < 0)
        {
            var insertAt = pos >= 0 ? pos : ~pos;
            if (insertAt > 0)
                target = _expandedRows[insertAt - 1];
            else if (_lastCollapsedBeforeFirstExpanded >= 0 && SelectedIndex > _lastCollapsedBeforeFirstExpanded)
                target = _lastCollapsedBeforeFirstExpanded;
            else
                return false;
        }
        else
        {
            var nextIndex = pos >= 0 ? pos + 1 : ~pos;
            if (nextIndex < _expandedRows.Count)
                target = _expandedRows[nextIndex];
            else if (_firstCollapsedAfterLastExpanded >= 0 && SelectedIndex < _firstCollapsedAfterLastExpanded)
                target = _firstCollapsedAfterLastExpanded;
            else
                return false;
        }

        if (target == SelectedIndex)
            return false;

        SelectedIndex = target;
        TreeVersion++;
        return true;
    }

    public bool ExpandOrEnterSelected()
    {
        var node = SelectedNode;
        ReleaseRevealForNode(node);
        if (node is not { Entry.IsDirectory: true })
            return false;

        if (node.State == TreeNodeState.Collapsed)
        {
            StartExpansion(node, ++_nextRequestId);
            return true;
        }

        if (node.State == TreeNodeState.Expanded && node.Children.Count > 0)
        {
            SelectedIndex = node.Children[0].RowIndex;
            TreeVersion++;
            return true;
        }

        return false;
    }

    private void StartExpansion(TreeNode node, long id)
    {
        var cts = new CancellationTokenSource();
        node.MarkLoading(id);
        var task = _reader.ReadDirectoryAsync(node.Entry.Path, cts.Token);
        _directoryReads.Add(new DirectoryRead(id, node, task, cts));
        _pendingDirty = true;
        RebuildTreeRows(preserveSelection: true);
        TreeVersion++;
    }

    public bool CollapseOrMoveToParent()
    {
        var node = SelectedNode;
        ReleaseRevealForNode(node);
        if (node is null)
            return false;

        if (node.Entry.IsDirectory && node.IsExpanded)
        {
            CancelSubtreeReads(node);
            node.Collapse();
            RebuildTreeRows(preserveSelection: true);
            TreeVersion++;
            return true;
        }

        if (node.Parent is { RowIndex: >= 0 } parent)
        {
            SelectedIndex = parent.RowIndex;
            TreeVersion++;
            return true;
        }

        return false;
    }

    public bool PreviewSelected()
    {
        CancelReveal();
        if (SelectedNode is not { Entry.IsDirectory: false } node)
            return false;

        CancelPreviewRead();

        var existingTab = FindTab(node.Entry.Path);
        if (existingTab is not null)
        {
            Preview = new DocumentPreview(node.Entry.Path, node.RelativePath, existingTab, BumpContentVersion);
        }
        else
        {
            var id = ++_nextRequestId;
            var preview = new DocumentPreview(node.Entry.Path, node.RelativePath, sourceTab: null, BumpContentVersion);
            preview.MarkLoading(id);
            var cts = new CancellationTokenSource();
            var task = _reader.ReadFileAsync(node.Entry.Path, cts.Token);
            _previewRead = new PreviewRead(id, preview, task, cts);
            _pendingDirty = true;
            Preview = preview;
        }

        ContentVersion++;
        return true;
    }

    public bool OpenSelected()
    {
        var node = SelectedNode;
        ReleaseRevealForNode(node);
        if (node is null)
            return false;

        if (node.Entry.IsDirectory)
            return node.IsExpanded ? CollapseOrMoveToParent() : ExpandOrEnterSelected();

        return OpenDocument(node.Entry.Name, node.Entry.Path, node.RelativePath, Preview);
    }

    private bool OpenDocument(string name, string path, string relativePath, DocumentPreview? reusePreview)
    {
        if (_close is not null)
            return false;
        if (ActiveTab?.Path != path)
            Flush(ActiveTab);
        // Transfer ownership of a ready preview before releasing its cache.
        OpenTab(name, path, relativePath, reusePreview);
        ClearPreview();
        Focus = SessionFocus.Document;
        TreeVersion++;
        ContentVersion++;
        return true;
    }

    public bool SwitchTab(int direction)
    {
        CancelOpen();
        CancelReveal();
        if (direction == 0 || _tabs.Count <= 1 || ActiveTab is null)
            return false;

        var currentIndex = _tabs.IndexOf(ActiveTab);
        if (currentIndex < 0)
            return false;

        var nextIndex = (currentIndex + Math.Sign(direction) + _tabs.Count) % _tabs.Count;
        ClearPreview();
        Flush(ActiveTab);
        ActiveTab = _tabs[nextIndex];
        if (Focus != SessionFocus.Document)
        {
            Focus = SessionFocus.Document;
            TreeVersion++;
        }

        ContentVersion++;
        return true;
    }

    public bool EscapeTree()
    {
        CancelReveal();
        var changed = ClearPreview();
        if (ActiveTab is not null && Focus != SessionFocus.Document)
        {
            Focus = SessionFocus.Document;
            TreeVersion++;
            changed = true;
        }

        if (changed)
            ContentVersion++;

        return changed;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        if (_git is not null)
            _git.Changed -= SignalGit;
        CancelAndDispose(_gitLifetime);
        CancelOpen();
        CancelSearch();
        _searchWork?.Cancellation.Dispose();
        _searchWork = null;
        CancelHighlight();
        _highlight?.Window.Dispose();
        _highlight?.Cancellation.Dispose();
        _highlight = null;
        if (Preview is { SourceTab: null, Snapshot: { } preview })
            ReleaseHighlights(preview.DocumentId);
        foreach (var tab in _tabs)
            ReleaseHighlights(tab.DocumentId);
        CancelReveal();
        if (_rootRead is not null)
        {
            CancelAndDispose(_rootRead.Cancellation);
            _rootRead = null;
        }

        CancelPreviewRead();

        foreach (var tabRead in _tabReads)
            CancelAndDispose(tabRead.Cancellation);
        _tabReads.Clear();

        foreach (var directoryRead in _directoryReads)
            CancelAndDispose(directoryRead.Cancellation);
        _directoryReads.Clear();

        _pendingRead = null;
        _pendingDirty = false;
    }

    private void OpenTab(string name, string path, string relativePath, DocumentPreview? reusePreview)
    {
        var existing = FindTab(path);
        if (existing is not null)
        {
            ActiveTab = existing;
            return;
        }

        var tab = new DocumentTab(name, path, relativePath, BumpContentVersion);
        _tabs.Add(tab);
        ActiveTab = tab;

        if (reusePreview?.Snapshot is { Content.Error: null } ready
            && string.Equals(reusePreview.Path, path, StringComparison.Ordinal))
        {
            tab.ApplyRead(ready.Content, ready.DocumentId);
            return;
        }

        StartTabRead(tab);
    }

    private void StartTabRead(DocumentTab tab)
    {
        var id = ++_nextRequestId;
        var cts = new CancellationTokenSource();
        tab.MarkLoading(id);
        var task = _reader.ReadFileAsync(tab.Path, cts.Token);
        _tabReads.Add(new TabRead(id, tab, task, cts));
        _pendingDirty = true;
    }

    private DocumentTab? FindTab(string fullPath)
    {
        for (var i = 0; i < _tabs.Count; i++)
        {
            if (string.Equals(_tabs[i].Path, fullPath, StringComparison.Ordinal))
                return _tabs[i];
        }

        return null;
    }

    private void CancelTabRead(DocumentTab tab)
    {
        tab.ClearPendingRead();
        for (var i = _tabReads.Count - 1; i >= 0; i--)
        {
            if (!ReferenceEquals(_tabReads[i].Tab, tab))
                continue;

            CancelAndDispose(_tabReads[i].Cancellation);
            _tabReads.RemoveAt(i);
            _pendingDirty = true;
        }
    }

    private void BumpContentVersion() => ContentVersion++;

    private bool ClearPreview()
    {
        var hadPreview = Preview is not null || _previewRead is not null;
        CancelPreviewRead();
        Preview = null;
        return hadPreview;
    }

    private void CancelPreviewRead()
    {
        if (_previewRead is null)
            return;

        CancelAndDispose(_previewRead.Cancellation);
        _previewRead = null;
        _pendingDirty = true;
    }

    private void CancelSubtreeReads(TreeNode root)
    {
        for (var i = _directoryReads.Count - 1; i >= 0; i--)
        {
            if (!IsSameOrDescendant(_directoryReads[i].Node, root))
                continue;

            CancelAndDispose(_directoryReads[i].Cancellation);
            _directoryReads.RemoveAt(i);
            _pendingDirty = true;
        }
    }

    private static bool IsSameOrDescendant(TreeNode node, TreeNode ancestor)
    {
        for (var current = node; current is not null; current = current.Parent)
        {
            if (ReferenceEquals(current, ancestor))
                return true;
        }

        return false;
    }

    private void RebuildTreeRows(bool preserveSelection)
    {
        var selected = preserveSelection ? SelectedNode : null;

        for (var i = 0; i < _treeRows.Count; i++)
            _treeRows[i].RowIndex = -1;

        _treeRows.Clear();
        _expandedRows.Clear();
        _lastCollapsedBeforeFirstExpanded = -1;
        _firstCollapsedAfterLastExpanded = -1;

        for (var i = 0; i < _rootNodes.Count; i++)
            AppendVisibleNodes(_rootNodes[i]);

        if (preserveSelection && selected is not null)
        {
            if (selected.RowIndex >= 0)
                SelectedIndex = selected.RowIndex;
            else if (_treeRows.Count > 0)
                SelectedIndex = Math.Clamp(SelectedIndex, 0, _treeRows.Count - 1);
            else
                SelectedIndex = -1;
        }
        else if (_treeRows.Count == 0)
        {
            SelectedIndex = -1;
        }
    }

    private void AppendVisibleNodes(TreeNode node)
    {
        var rowIndex = _treeRows.Count;
        node.RowIndex = rowIndex;
        _treeRows.Add(node);

        if (node.Entry.IsDirectory)
        {
            if (node.IsExpanded)
            {
                _expandedRows.Add(rowIndex);
                _firstCollapsedAfterLastExpanded = -1;
            }
            else if (_expandedRows.Count == 0)
            {
                _lastCollapsedBeforeFirstExpanded = rowIndex;
            }
            else if (_firstCollapsedAfterLastExpanded < 0)
            {
                _firstCollapsedAfterLastExpanded = rowIndex;
            }
        }

        if (node.State == TreeNodeState.Expanded)
        {
            var children = node.Children;
            for (var i = 0; i < children.Count; i++)
                AppendVisibleNodes(children[i]);
        }
    }

    private int FindInitialFile(string? requested)
    {
        var target = requested ?? "README.md";
        var first = -1;
        var ignoreCase = -1;
        for (var i = 0; i < _treeRows.Count; i++)
        {
            var entry = _treeRows[i].Entry;
            if (entry.IsDirectory)
                continue;
            if (entry.Name.Equals(target, StringComparison.Ordinal))
                return i;
            if (ignoreCase < 0 && entry.Name.Equals(target, StringComparison.OrdinalIgnoreCase))
                ignoreCase = i;
            if (first < 0)
                first = i;
        }

        return ignoreCase >= 0 ? ignoreCase : requested is null ? first : -1;
    }

    private Task? BuildPendingRead()
    {
        var check = _reveal?.Check;
        var refresh = _reveal?.Refresh;
        var git = _gitDelay ?? _gitRead;
        var count = (check is not null ? 1 : 0)
            + (git is null ? 0 : 1)
            + (_openCheck is null ? 0 : 1)
            + (refresh is not null ? 1 : 0)
            + (_rootRead is not null ? 1 : 0)
            + (_previewRead is not null ? 1 : 0)
            + (_highlight is null ? 0 : 1)
            + (_searchWork is null ? 0 : 1)
            + _tabReads.Count
            + _directoryReads.Count + _writes.Count;

        if (count == 0)
            return null;

        if (count == 1)
        {
            if (git is not null)
                return git;
            if (_openCheck is not null)
                return _openCheck.Task;
            if (_searchWork is not null)
                return _searchWork.Task;
            if (_highlight is not null)
                return _highlight.Task;
            if (_writes.Count > 0)
                return _writes.Values.First().Task;
            if (check is not null)
                return check.Task;
            if (refresh is not null)
                return refresh.Task;
            if (_rootRead is not null)
                return _rootRead.Task;
            if (_previewRead is not null)
                return _previewRead.Task;
            if (_tabReads.Count == 1)
                return _tabReads[0].Task;
            return _directoryReads[0].Task;
        }

        var tasks = new Task[count];
        var index = 0;
        if (git is not null)
            tasks[index++] = git;
        if (_openCheck is not null)
            tasks[index++] = _openCheck.Task;
        if (_searchWork is not null)
            tasks[index++] = _searchWork.Task;
        if (_highlight is not null)
            tasks[index++] = _highlight.Task;
        if (check is not null)
            tasks[index++] = check.Task;
        if (refresh is not null)
            tasks[index++] = refresh.Task;
        if (_rootRead is not null)
            tasks[index++] = _rootRead.Task;
        if (_previewRead is not null)
            tasks[index++] = _previewRead.Task;
        for (var i = 0; i < _tabReads.Count; i++)
            tasks[index++] = _tabReads[i].Task;
        for (var i = 0; i < _directoryReads.Count; i++)
            tasks[index++] = _directoryReads[i].Task;

        foreach (var write in _writes.Values)
            tasks[index++] = write.Task;
        return Task.WhenAny(tasks);
    }

    private static DirectoryListing? ExtractDirectoryListing(Task<DirectoryListing> task, string path)
    {
        if (task.IsCanceled)
            return null;

        if (task.IsFaulted)
        {
            _ = task.Exception;
            return new DirectoryListing(path, [], Error: ReadError.ReadFailed);
        }

        return task.Result;
    }

    private static FilePreview? ExtractFilePreview(Task<FilePreview> task)
    {
        if (task.IsCanceled)
            return null;

        if (task.IsFaulted)
        {
            _ = task.Exception;
            return new FilePreview([], ReadError.ReadFailed);
        }

        return task.Result;
    }

    private static void CancelAndDispose(CancellationTokenSource cancellation)
    {
        try
        {
            cancellation.Cancel();
        }
        finally
        {
            cancellation.Dispose();
        }
    }

    private sealed record RevealRequest(long Id, DocumentTab Tab, string[] Parts)
    {
        public TreeNode? Directory { get; init; }
        public bool OwnsExpansion { get; init; }
        public FileCheck? Check { get; init; }
        public RefreshRead? Refresh { get; init; }
        public IReadOnlyList<PendingMerge>? PendingMerges { get; init; }
        public bool Verified { get; init; }
    }

    private sealed record FileCheck(
        TreeNode? Target,
        TreeNode? RefreshParent,
        IReadOnlyList<PendingMerge>? PendingMerges,
        Task<ReadError?> Task,
        CancellationTokenSource Cancellation);

    private sealed record RefreshRead(
        TreeNode? Parent,
        string Path,
        int Depth,
        Task<DirectoryListing> Task,
        CancellationTokenSource Cancellation);

    private sealed record PendingMerge(
        TreeNode? Parent,
        string Path,
        IReadOnlyList<ProjectEntry> Entries);
    private sealed record RootDirectoryRead(Task<DirectoryListing> Task, CancellationTokenSource Cancellation);
    private sealed record DirectoryRead(long Id, TreeNode Node, Task<DirectoryListing> Task, CancellationTokenSource Cancellation);
    private sealed record TabRead(long Id, DocumentTab Tab, Task<FilePreview> Task, CancellationTokenSource Cancellation);
    private sealed record PreviewRead(long Id, DocumentPreview Preview, Task<FilePreview> Task, CancellationTokenSource Cancellation);
}
