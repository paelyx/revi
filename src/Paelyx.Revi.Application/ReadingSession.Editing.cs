namespace Paelyx.Revi.Application;

public sealed partial class ReadingSession
{
    private readonly Dictionary<DocumentTab, Write> _writes = [];
    private readonly IFileWriter? _writer;
    private readonly TimeProvider _clock;
    private readonly WordNavigation _words = new();
    private Reload? _reload;

    private sealed record Snapshot(FilePreview Content, long Revision);
    private sealed record Write(Snapshot Snapshot, Task<SaveResult> Task)
    {
        public Snapshot? Next { get; set; }
    }

    private sealed record Reload(DocumentTab Tab, FilePreview? Original, Task<FilePreview> Task, CancellationTokenSource Cancellation);

    public EditorSettings Settings { get; }
    public DocumentTab? Editor => Focus == SessionFocus.Document && Preview is null ? ActiveTab : null;
    public bool ConfirmReload { get; private set; }

    public bool MoveHorizontal(bool forward, bool extend)
    {
        if (Editor is not { Content.Lines.Count: > 0 } tab)
            return false;
        var target = !extend && tab.Selection is { } range ? forward ? range.End : range.Start : tab.Step(forward);
        return MoveCaret(target, extend);
    }

    public bool MoveWord(bool forward, bool extend)
    {
        if (Editor is not { Content.Lines.Count: > 0 } tab)
            return false;
        return MoveCaret(_words.Step(tab.Content.Lines, tab.Caret, forward), extend);
    }

    public bool MoveCaret(TextPosition target, bool extend, int? preferred = null)
    {
        CancelReveal();
        return Editor is { Content.Lines.Count: > 0 } tab && tab.Move(target, extend, preferred);
    }

    public bool Insert(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Length > 0 && Change(tab => tab.Replace(text));
    }

    public bool Delete(bool forward) => Change(tab => tab.Replace("", forward));
    public bool Undo(bool redo = false) => Change(tab => tab.Undo(redo));

    private bool Change(Func<DocumentTab, bool> edit)
    {
        if (Editor is not { Content.CanEdit: true } tab || ConfirmReload || ClosePrompt is not null)
            return false;
        CancelReveal();
        var revision = tab.Revision;
        if (!edit(tab))
            return false;
        if (tab.Revision == revision)
            return true;

        if (_close is { } close && close.Targets.Contains(tab) && !Settings.AutoSave)
            _close = null;

        var needsSave = _writes.TryGetValue(tab, out var write) ? tab.Revision != write.Snapshot.Revision : tab.IsModified;
        tab.SaveDue = Settings.AutoSave && needsSave && tab.SaveError is null ? _clock.GetTimestamp() : null;
        return true;
    }

    public int NextSaveDelay
    {
        get
        {
            var delay = Timeout.Infinite;
            foreach (var tab in _tabs)
            {
                if (tab.SaveDue is not { } since)
                    continue;
                var remaining = Math.Max(0, Settings.AutoSaveDelayMs - _clock.GetElapsedTime(since).TotalMilliseconds);
                if (delay < 0 || remaining < delay)
                    delay = (int)Math.Ceiling(remaining);
            }
            return delay;
        }
    }

    public bool SaveActive() => Editor is { } tab && RequestSave(tab, explicitSave: true);

    public void LostFocus()
    {
        if (Settings.AutoSave)
            foreach (var tab in _tabs)
                Flush(tab);
    }

    private void Flush(DocumentTab? tab)
    {
        if (Settings.AutoSave && tab is not null)
            RequestSave(tab, explicitSave: false);
    }

    private bool RequestSave(DocumentTab tab, bool explicitSave)
    {
        if (tab.Content is not { CanEdit: true } content || (!explicitSave && tab.SaveError is not null)
            || _reload?.Tab == tab)
            return false;
        tab.SaveDue = null;
        if (_writes.TryGetValue(tab, out var pending))
        {
            pending.Next = tab.Revision == pending.Snapshot.Revision ? null : new(content, tab.Revision);
            return true;
        }

        if (!tab.IsModified)
            return false;
        StartWrite(tab, new(content, tab.Revision));
        return true;
    }

    private void StartWrite(DocumentTab tab, Snapshot snapshot)
    {
        var task = _writer?.SaveAsync(tab.Path, snapshot.Content, tab.DiskVersion!)
            ?? Task.FromResult(new SaveResult(Error: SaveError.WriteFailed));
        _writes.Add(tab, new(snapshot, task));
        _pendingDirty = true;
    }

    private bool UpdateWrites()
    {
        var changed = false;
        foreach (var tab in _tabs)
        {
            if (tab.SaveDue is { } since && _clock.GetElapsedTime(since).TotalMilliseconds >= Settings.AutoSaveDelayMs)
                Flush(tab);

            if (!_writes.TryGetValue(tab, out var write) || !write.Task.IsCompleted)
                continue;
            _writes.Remove(tab);
            _pendingDirty = true;
            changed = true;
            ContentVersion++;
            if (write.Task.IsFaulted)
                _ = write.Task.Exception;
            var result = write.Task.IsCompletedSuccessfully ? write.Task.Result : null;
            if (result is not { Version: { } version, Error: null })
            {
                tab.SaveError = result?.Error ?? SaveError.WriteFailed;
                tab.SaveDue = null;
                if (tab.IsModified && _close?.Targets.Contains(tab) == true)
                    BlockClose(tab);
                continue;
            }

            tab.SavedRevision = write.Snapshot.Revision;
            tab.DiskVersion = version;
            tab.SaveError = null;
            if (CloseBlockedBy == tab)
                CloseBlockedBy = null;
            if (Settings.AutoSave)
            {
                if (!tab.IsModified)
                    tab.SaveDue = null;
                else if (write.Next is not null || tab.SaveDue is null)
                    Flush(tab);
            }
            else if (write.Next is { } next)
            {
                StartWrite(tab, next);
            }
        }

        if (_reload is { Task.IsCompleted: true } reload)
        {
            _reload = null;
            _pendingDirty = true;
            reload.Cancellation.Dispose();
            var content = ExtractFilePreview(reload.Task);
            var tab = reload.Tab;
            if (ReferenceEquals(tab.Content, reload.Original) && _tabs.Contains(tab))
            {
                if (content is { CanEdit: true })
                {
                    tab.ApplyRead(content);
                    if (CloseBlockedBy == tab)
                        CloseBlockedBy = null;
                    if (Preview?.Path == tab.Path)
                        Preview.ApplyRead(content);
                }
                else
                    tab.SaveError = SaveError.ReloadFailed;
                ContentVersion++;
                changed = true;
            }
        }

        if (_close is not null && ClosePrompt is null)
            changed |= FinishClose();
        return changed;
    }

    public bool RequestReload()
    {
        if (Editor is not { SaveError: not null } tab || _reload is not null || _writes.ContainsKey(tab) || _close is not null)
            return false;
        CancelReveal();
        ConfirmReload = true;
        ContentVersion++;
        return true;
    }

    public bool ResolveReload(bool discard)
    {
        if (!ConfirmReload || Editor is not { } tab)
            return false;
        ConfirmReload = false;
        ContentVersion++;
        if (discard)
        {
            var cts = new CancellationTokenSource();
            _reload = new(tab, tab.Content, _reader.ReadFileAsync(tab.Path, cts.Token), cts);
            _pendingDirty = true;
        }
        return true;
    }
}
