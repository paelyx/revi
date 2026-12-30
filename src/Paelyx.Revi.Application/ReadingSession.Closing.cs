namespace Paelyx.Revi.Application;

public sealed partial class ReadingSession
{
    private sealed record CloseRequest(DocumentTab[] Targets, bool Quit, bool Discard = false);
    private CloseRequest? _close;
    public bool ShouldQuit { get; private set; }
    public IReadOnlyList<DocumentTab>? ClosePrompt { get; private set; }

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
        CancelReveal();
        _close = new(targets, quit);
        if (!Settings.AutoSave)
        {
            var dirty = targets.Where(t => t.IsModified || _writes.ContainsKey(t)).ToArray();
            if (dirty.Length > 0)
            {
                ClosePrompt = dirty;
                ContentVersion++;
                return true;
            }
        }
        else
        {
            foreach (var target in targets)
                Flush(target);
        }
        FinishClose();
        return true;
    }

    public bool ResolveClose(bool save)
    {
        if (_close is null || ClosePrompt is null)
            return false;
        var dirty = ClosePrompt;
        ClosePrompt = null;
        ContentVersion++;
        if (save)
        {
            foreach (var target in dirty)
                RequestSave(target, explicitSave: true);
        }
        else
        {
            _close = _close with { Discard = true };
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
        ContentVersion++;
        return true;
    }

    private bool FinishClose()
    {
        var request = _close!;
        foreach (var tab in request.Targets)
        {
            if (_writes.ContainsKey(tab))
                return false;
            if (request.Discard)
                continue;
            if (tab.SaveError is not null)
                return CancelClose();
            if (tab.IsModified)
            {
                if (!Settings.AutoSave)
                    return CancelClose();
                Flush(tab);
                return false;
            }
        }

        _close = null;
        ShouldQuit = request.Quit;
        foreach (var tab in request.Targets)
        {
            CancelTabRead(tab);
            tab.ClearPendingRead();
            var index = _tabs.IndexOf(tab);
            _tabs.RemoveAt(index);
            if (ActiveTab == tab)
                ActiveTab = _tabs.Count == 0 ? null : _tabs[Math.Min(index, _tabs.Count - 1)];
        }
        if (ActiveTab is null)
        {
            Focus = SessionFocus.Tree;
            TreeVersion++;
        }
        ContentVersion++;
        return true;
    }
}
