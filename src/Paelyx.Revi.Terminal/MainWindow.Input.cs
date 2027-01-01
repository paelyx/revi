using Paelyx.Revi.Application;

namespace Paelyx.Revi.Terminal;

internal sealed partial class MainWindow
{
    private readonly IClipboard _clipboard = clipboard ?? new WindowsClipboard();
    private char? _highSurrogate;
    private string? _notice;
    private bool _clearNoticeOnInput;
    private int _choice;
    private int _firstPath;
    private int? _pathOffset;
    private int _maxPathOffset;
    private int _pathStep;
    private long _shownDialogVersion = -1;
    private bool Dialog => session.ConfirmReload || session.ClosePrompt is not null;
    private int _availableRows = int.MaxValue;
    private bool InputBlocked => _availableRows < (Dialog ? 6 : 4);

    // A resize and keystrokes may arrive in the same batch. Only a visible frame
    // can re-enable input after a shrink, even if the next event enlarges the window.
    public void ObserveSize(int width, int height)
    {
        _availableRows = width < 32 ? 0 : Math.Min(_availableRows, height);
        if (InputBlocked)
            _highSurrogate = null;
    }

    public bool HandleRepeated(ConsoleKeyInfo key, int repeat)
    {
        // A single console record must never dismiss two prompts or type into
        // the document that the prompt was covering.
        if (Dialog && key.Key is ConsoleKey.Enter or ConsoleKey.Escape)
            return Handle(key);

        var changed = false;
        for (var i = 0; i < repeat && !session.ShouldQuit; i++)
            changed |= Handle(key);
        return changed;
    }

    public bool Handle(ConsoleKeyInfo key)
    {
        if (InputBlocked)
            return !Dialog && key is { Key: ConsoleKey.Q, Modifiers: ConsoleModifiers.Control } && session.Quit();

        if (Dialog)
            return _shownDialogVersion == session.ContentVersion && HandleDialog(key);

        if (!char.IsLowSurrogate(key.KeyChar))
            _highSurrogate = null;

        // Several input records can arrive before the first frame showing a rejection.
        if (_clearNoticeOnInput)
            _notice = null;
        var changed = Dispatch(key);
        if (_clearNoticeOnInput || _notice is not null)
        {
            _clearNoticeOnInput = false;
            _renderedContentVersion = -1;
            return true;
        }
        return changed;
    }

    private bool Dispatch(ConsoleKeyInfo key)
    {
        if (key is { Key: ConsoleKey.Q, Modifiers: ConsoleModifiers.Control })
            return session.Quit();

        if (key.Modifiers == ConsoleModifiers.Alt)
        {
            return key.Key switch
            {
                ConsoleKey.F1 => session.RevealActiveFile(),
                ConsoleKey.D1 => session.FocusTree(),
                ConsoleKey.D2 => session.FocusChanges(),
                ConsoleKey.E => session.FocusCloseError(),
                ConsoleKey.W => session.CloseActiveTab(),
                ConsoleKey.X => session.CloseOthers(),
                ConsoleKey.P => session.TogglePin(),
                _ => false
            };
        }

        if (key.Modifiers == (ConsoleModifiers.Control | ConsoleModifiers.Alt)
            && key.Key is ConsoleKey.LeftArrow or ConsoleKey.RightArrow)
            return session.SwitchTab(key.Key == ConsoleKey.LeftArrow ? -1 : 1);

        return session.Focus switch
        {
            SessionFocus.Tree => HandleTree(key),
            SessionFocus.Changes => HandleChanges(key),
            _ => HandleDocument(key)
        };
    }

    private bool HandleDialog(ConsoleKeyInfo key)
    {
        var count = session.ConfirmReload || session.ConfirmCloseConflict ? 2 : 3;
        switch (key.Key)
        {
            case ConsoleKey.Home:
                _pathOffset = 0;
                break;
            case ConsoleKey.End:
                _pathOffset = null;
                break;
            case ConsoleKey.LeftArrow or ConsoleKey.RightArrow when key.Modifiers == ConsoleModifiers.Shift:
                var delta = key.Key == ConsoleKey.LeftArrow ? -_pathStep : _pathStep;
                _pathOffset = Math.Clamp((_pathOffset ?? _maxPathOffset) + delta, 0, _maxPathOffset);
                break;
            case ConsoleKey.UpArrow or ConsoleKey.LeftArrow:
                _choice = (_choice + count - 1) % count;
                break;
            case ConsoleKey.DownArrow or ConsoleKey.RightArrow:
                _choice = (_choice + 1) % count;
                break;
            case ConsoleKey.PageDown:
                _pathOffset = null;
                _firstPath = Math.Min((session.ClosePrompt?.Count ?? 1) - 1, _firstPath + Math.Max(1, Rows - 2));
                break;
            case ConsoleKey.PageUp:
                _pathOffset = null;
                _firstPath = Math.Max(0, _firstPath - Math.Max(1, Rows - 2));
                break;
            case ConsoleKey.Escape or ConsoleKey.Enter:
                var cancel = key.Key == ConsoleKey.Escape || _choice == count - 1;
                if (session.ConfirmReload)
                    session.ResolveReload(!cancel);
                else if (cancel)
                    session.CancelClose();
                else if (session.ConfirmCloseConflict)
                    session.CloseWithoutSaving();
                else
                    session.ResolveClose(_choice == 0);
                _choice = _firstPath = 0;
                _pathOffset = null;
                break;
            default:
                return false;
        }
        _renderedContentVersion = -1;
        return true;
    }

    private bool HandleDocument(ConsoleKeyInfo key)
    {
        if (key is { Key: ConsoleKey.F, Modifiers: ConsoleModifiers.Control })
            return session.OpenSearch();
        if (session.Search is not null)
            return HandleSearch(key);

        if (session.Editor is not { Content: { Error: null, Lines.Count: > 0 } content } tab)
            return false;

        if (key.Key is ConsoleKey.LeftArrow or ConsoleKey.RightArrow
            && key.Modifiers is ConsoleModifiers.Control or (ConsoleModifiers.Control | ConsoleModifiers.Shift))
            return session.MoveWord(key.Key == ConsoleKey.RightArrow, extend: key.Modifiers != ConsoleModifiers.Control);

        if (key.Modifiers == ConsoleModifiers.Control)
        {
            return key.Key switch
            {
                ConsoleKey.S => session.SaveActive(),
                ConsoleKey.R => session.RequestReload(),
                ConsoleKey.Z => session.Undo(),
                ConsoleKey.C => Copy(tab, false),
                ConsoleKey.X => content.CanEdit && Copy(tab, true),
                ConsoleKey.V => content.CanEdit && Paste(),
                _ => false
            };
        }
        if (key.Modifiers == (ConsoleModifiers.Control | ConsoleModifiers.Shift) && key.Key == ConsoleKey.Z)
            return session.Undo(redo: true);

        if (key.Modifiers is 0 or ConsoleModifiers.Shift)
        {
            var extend = key.Modifiers != 0;
            switch (key.Key)
            {
                case ConsoleKey.LeftArrow or ConsoleKey.RightArrow:
                    return session.MoveHorizontal(key.Key == ConsoleKey.RightArrow, extend);
                case ConsoleKey.Home or ConsoleKey.End:
                    var col = key.Key == ConsoleKey.Home ? 0 : content.Lines[tab.Caret.Line].Length;
                    return session.MoveCaret(new(tab.Caret.Line, col), extend);
                case ConsoleKey.UpArrow or ConsoleKey.DownArrow or ConsoleKey.PageDown or ConsoleKey.PageUp:
                    var delta = key.Key is ConsoleKey.UpArrow or ConsoleKey.PageUp ? -1 : 1;
                    var page = key.Key is ConsoleKey.PageDown or ConsoleKey.PageUp;
                    var line = Math.Clamp(tab.Caret.Line + delta * (page ? Rows : 1), 0, content.Lines.Count - 1);
                    var cell = tab.PreferredColumn ?? _lineMap.Cell(content.Lines[tab.Caret.Line], tab.Caret.Column);
                    if (page)
                        tab.Scroll(delta * Rows, Rows);
                    return session.MoveCaret(new(line, TerminalText.Column(content.Lines[line], cell)), extend, cell);
                case ConsoleKey.Backspace or ConsoleKey.Delete:
                    return session.Delete(key.Key == ConsoleKey.Delete);
                case ConsoleKey.Enter:
                    return Insert("\n");
                case ConsoleKey.Tab:
                    return Insert("\t");
                case ConsoleKey.Spacebar:
                    return Insert(" ");
            }
        }

        return content.CanEdit && TypeCharacter(key);
    }

    private bool HandleSearch(ConsoleKeyInfo key) => (key.Key, key.Modifiers) switch
    {
        (ConsoleKey.Enter or ConsoleKey.F3, 0) => session.MoveMatch(true),
        (ConsoleKey.Enter or ConsoleKey.F3, ConsoleModifiers.Shift) => session.MoveMatch(false),
        (ConsoleKey.Escape, 0) => session.CloseSearch(),
        (ConsoleKey.C, ConsoleModifiers.Control) => Copy(session.Editor!, false),
        (ConsoleKey.V, ConsoleModifiers.Control) => Paste(),
        (ConsoleKey.R, ConsoleModifiers.Control) => session.RequestReload(),
        (ConsoleKey.S, ConsoleModifiers.Control) => session.SaveActive(),
        (ConsoleKey.LeftArrow or ConsoleKey.RightArrow, 0) => session.MoveSearchCaret(key.Key == ConsoleKey.RightArrow),
        (ConsoleKey.Home or ConsoleKey.End, 0) => session.MoveSearchCaret(key.Key == ConsoleKey.End, edge: true),
        (ConsoleKey.Backspace or ConsoleKey.Delete, 0) => session.DeleteSearchText(key.Key == ConsoleKey.Delete),
        (ConsoleKey.Spacebar, 0 or ConsoleModifiers.Shift) => Insert(" "),
        _ => TypeCharacter(key)
    };

    private bool TypeCharacter(ConsoleKeyInfo key)
    {
        if ((key.Modifiers & ~ConsoleModifiers.Shift) is not (0 or (ConsoleModifiers.Control | ConsoleModifiers.Alt))
            || char.IsControl(key.KeyChar))
            return false;
        var previous = _highSurrogate;
        _highSurrogate = null;
        if (char.IsHighSurrogate(key.KeyChar))
        {
            _highSurrogate = key.KeyChar;
            return false;
        }
        if (char.IsLowSurrogate(key.KeyChar))
            return previous.HasValue && Insert(new string([previous.Value, key.KeyChar]));
        return Insert(key.KeyChar.ToString());
    }

    private bool Insert(string text)
    {
        if (session.Search is not null)
        {
            if (text.AsSpan().ContainsAny('\r', '\n'))
                _notice = "Find accepts one line only.";
            return session.InsertSearchText(text);
        }
        var changed = session.Insert(text);
        if (!changed && session.Editor?.EditTooLarge == true)
            _notice = "Edit exceeds 2 MiB limit.";
        return changed;
    }

    private bool Copy(DocumentTab tab, bool cut)
    {
        if (tab.Selection is null)
            return false;
        if (!_clipboard.Copy(tab.SelectedText))
        {
            _notice ??= "Cannot copy to the clipboard.";
            return false;
        }
        return cut && session.Delete(false);
    }

    private bool Paste()
    {
        if (_clipboard.Paste() is { } text)
            return Insert(text);
        _notice ??= "Cannot read text from the clipboard.";
        return false;
    }
}
