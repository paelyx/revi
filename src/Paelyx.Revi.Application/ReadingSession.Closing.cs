namespace Paelyx.Revi.Application;

public sealed partial class ReadingSession
{
    private sealed record CloseRequest(DocumentTab[] Targets, bool Quit, bool AwaitingDecision, bool Discard = false);
    private CloseRequest? _close;
    public bool ShouldQuit { get; private set; }
    public IReadOnlyList<DocumentTab>? ClosePrompt { get; private set; }
    public bool ConfirmCloseConflict { get; private set; }
    public DocumentTab? CloseBlockedBy { get; private set; }

    public bool FocusCloseError()
    {
        if (CloseBlockedBy is not { SaveError: not null } tab)
            return false;
        CloseSearch();
        CancelOpen();
        CancelReveal();
        ClearPreview();
        if (ActiveTab != tab)
            Flush(ActiveTab);
        ActiveTab = tab;
        Focus = SessionFocus.Document;
        CloseBlockedBy = null;
        TreeVersion++;
        ContentVersion++;
        return true;
    }

    public bool TogglePin()
    {
        if (ActiveTab is not { } tab || Preview is not null || _close is not null)
            return false;
        tab.IsPinned = !tab.IsPinned;
        ContentVersion++;
        return true;
    }

    public bool CloseActiveTab() => Preview is null && ActiveTab is { } tab && BeginClose([tab], false);

    public bool CloseOthers() => Preview is null && ActiveTab is not null
        && BeginClose(_tabs.Where(tab => tab != ActiveTab && !tab.IsPinned).ToArray(), false);

    public bool Quit() => BeginClose([.. _tabs], true);

    private bool BeginClose(DocumentTab[] targets, bool quit)
    {
        if (_close is not null || ConfirmReload || (!quit && targets.Length == 0))
            return false;
        CloseSearch();
        CancelOpen();
        CancelReveal();
        CloseBlockedBy = null;
        _close = new(targets, quit, AwaitingDecision: !Settings.AutoSave);
        if (Settings.AutoSave)
        {
            foreach (var target in targets)
                Flush(target);
        }
        FinishClose();
        return true;
    }

    public bool ResolveClose(bool save)
    {
        if (_close is null || ClosePrompt is null || ConfirmCloseConflict)
            return false;
        var dirty = ClosePrompt;
        ClosePrompt = null;
        _close = _close with { AwaitingDecision = false, Discard = !save };
        ContentVersion++;
        if (save)
        {
            foreach (var target in dirty)
                RequestSave(target, explicitSave: true);
        }
        FinishClose();
        return true;
    }

    public bool CancelClose()
    {
        if (_close is null)
            return false;
        _close = null;
        ClosePrompt = null;
        ConfirmCloseConflict = false;
        ContentVersion++;
        return true;
    }

    public bool CloseWithoutSaving()
    {
        if (!ConfirmCloseConflict || _close is null)
            return false;
        ClosePrompt = null;
        ConfirmCloseConflict = false;
        return FinishClose(conflictsConfirmed: true);
    }

    private bool BlockClose(DocumentTab tab)
    {
        CloseBlockedBy = tab;
        return CancelClose();
    }

    private bool FinishClose(bool conflictsConfirmed = false)
    {
        var request = _close!;
        if (request.AwaitingDecision && !conflictsConfirmed)
        {
            // A pending Ctrl+S may already cover this revision. Wait before listing unsaved paths.
            foreach (var tab in request.Targets)
                if (_writes.TryGetValue(tab, out var write) && (write.Next ?? write.Snapshot).Revision == tab.Revision)
                    return false;

            var dirty = request.Targets.Where(t => t.IsModified || _writes.ContainsKey(t)).ToArray();
            if (dirty.Length > 0)
            {
                CloseSearch();
                ClosePrompt = dirty;
                ContentVersion++;
                return true;
            }
        }
        List<DocumentTab>? conflicts = null;
        foreach (var tab in request.Targets)
        {
            if (_writes.ContainsKey(tab))
                return false;
            if (!tab.IsModified)
            {
                if (!conflictsConfirmed && tab.SaveError is SaveError.Conflict or SaveError.ReloadFailed)
                    (conflicts ??= []).Add(tab);
                continue;
            }
            if (request.Discard)
                continue;
            if (tab.SaveError is not null)
                return BlockClose(tab);
            if (!Settings.AutoSave)
                return CancelClose();
            Flush(tab);
            return false;
        }

        if (conflicts is not null)
        {
            CloseSearch();
            ClosePrompt = conflicts;
            ConfirmCloseConflict = true;
            ContentVersion++;
            return true;
        }

        _close = null;
        ShouldQuit = request.Quit;
        if (ShouldQuit)
            CancelHighlight();
        foreach (var tab in request.Targets)
        {
            if (Preview?.Path == tab.Path)
                ClearPreview();
            CancelTabRead(tab);
            var index = _tabs.IndexOf(tab);
            _tabs.RemoveAt(index);
            if (ActiveTab == tab)
                ActiveTab = _tabs.Count == 0 ? null : _tabs[Math.Min(index, _tabs.Count - 1)];
            ReleaseHighlights(tab.DocumentId);
        }
        if (ActiveTab is null)
        {
            if (ShowingChanges && Focus == SessionFocus.Document)
                _returnTo = (SessionFocus.Tree, false);
            Focus = ShowingChanges ? SessionFocus.Changes : SessionFocus.Tree;
            TreeVersion++;
        }
        ContentVersion++;
        return true;
    }
}
