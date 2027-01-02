using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Paelyx.Revi.Application;
using Wcwidth;

namespace Paelyx.Revi.Terminal;

internal sealed partial class MainWindow(ReadingSession session, IClipboard? clipboard = null)
{
    private readonly AnsiFrame _frame = new();
    private readonly TerminalText.LineMap _lineMap = new();
    private readonly TerminalText.LineMap _queryMap = new();
    private bool _wasSearching;
    private (int X, int Y)? _cursor;
    private int _width;
    private int _height;
    private int _treeFirst;
    private (string Name, int Indent, string Color, string Output)[] _fileRows = [];
    private int _tabBarWidth = -1;
    private SessionFocus _tabBarFocus;
    private DocumentTab? _tabBarActiveTab;
    private readonly List<(string Name, string RelativePath, string Suffix)> _tabBarTabs = [];
    private long? _loadingAt;
    // Retain a bounded set of rendered rows for vertical movement and edits elsewhere on screen.
    private readonly record struct RenderedLine(int Index, int Digits, int Offset, int From, int To, string Text,
        ImmutableArray<HighlightSpan> Spans, string BaseColor, long SearchId, int CurrentMatch, string Output);
    private RenderedLine[] _editorRows = [];
    private bool _hasContent;
    private bool _wasDialog;
    private IReadOnlyList<DocumentTab>? _shownClosePrompt;
    private bool _showingNotice;
    private int _statusSlotWidth;
    private long _renderedTreeVersion = -1;
    private long _renderedContentVersion = -1;

    private int Rows => Math.Max(1, _height - 3);
    public int NextRefresh(long now) => _loadingAt is { } due ? (int)Math.Max(0, due - now) : Timeout.Infinite;

    public string Render(int width, int height, long now = 0, bool changed = true)
    {
        _availableRows = int.MaxValue;
        ObserveSize(width, height);
        var resized = (_width, _height) != (width, height);
        // Navigation at a boundary can clear the reveal status without moving the cursor.
        if (!changed && !resized && _renderedTreeVersion == session.TreeVersion && NextRefresh(now) != 0)
            return "";

        if (resized)
        {
            (_width, _height) = (width, height);
            session.ActiveTab?.Scroll(0, Rows);
            session.Preview?.Scroll(0, Math.Max(1, Rows - 1));
            _loadingAt = null;
            _hasContent = false;
            _tabBarWidth = -1;
            _renderedTreeVersion = -1;
            _renderedContentVersion = -1;
            _fileRows = new (string, int, string, string)[Rows];
            _editorRows = [];
            _statusSlotWidth = 0;
            _frame.Clear();
        }

        if (InputBlocked)
        {
            _loadingAt = null;
            _shownDialogVersion = -1;
            _cursor = null;
            _tabBarWidth = -1;
            _renderedTreeVersion = -1;
            _renderedContentVersion = -1;
            var hint = Dialog || session.CloseBlockedBy is not null ? "Resize to continue" : "Ctrl+Q Quit";
            _frame.Write(0, 0, width, TerminalTheme.Text + TerminalText.Clip(hint, width));
            return _frame.Flush();
        }

        var left = Math.Max(10, width / 5);
        var right = width - left - 3;
        if (resized)
            DrawBorder(left, right);

        if (_shownClosePrompt != session.ClosePrompt)
        {
            _shownClosePrompt = session.ClosePrompt;
            _choice = _firstPath = 0;
            _pathOffset = null;
        }

        if (_wasDialog != Dialog)
        {
            _wasDialog = Dialog;
            _tabBarWidth = -1;
            _renderedTreeVersion = -1;
            _hasContent = false;
        }

        if (resized || _renderedTreeVersion != session.TreeVersion
            || (session.ShowingChanges && _renderedContentVersion != session.ContentVersion))
        {
            _renderedTreeVersion = session.TreeVersion;
            if (session.ShowingChanges)
                DrawChanges(left);
            else
                DrawTree(left);
            DrawStatus(width, height - 1);
        }

        if (!resized && _renderedContentVersion == session.ContentVersion && _loadingAt is null)
            return _frame.Flush(_cursor);

        // Move the selection immediately. Keep the last complete content and its
        // own header together until the next read is ready or a slow read needs feedback.
        var isPendingContent = !Dialog && session.DirectoryError is null
            && !session.IsLoadingDirectory
            && (session.Preview is { Content: null }
                || (session.Preview is null && session.ActiveTab is { Content: null }));

        if (_hasContent && isPendingContent && !_wasSearching)
        {
            _loadingAt ??= now + 40;
            if (now < _loadingAt)
                return _frame.Flush();
        }

        _loadingAt = null;
        _renderedContentVersion = session.ContentVersion;
        _hasContent = session.DisplayedContent is { Error: null, Lines.Count: > 0 };
        _cursor = null;
        if (session.Editor is null || session.Editor != _tabBarActiveTab)
            _editorRows = [];
        DrawTabs(left + 2, right);
        if (Dialog)
            DrawDialog(left + 2, right);
        else
            DrawContent(left + 2, right);
        if (session.Search is { } search)
            DrawSearch(search);
        else if (_wasSearching && !resized)
            DrawBottom(left, right);
        _wasSearching = session.Search is not null;
        DrawStatus(width, height - 1);
        return _frame.Flush(_cursor);
    }

    private bool HandleTree(ConsoleKeyInfo key)
    {
        if (key.Modifiers == ConsoleModifiers.Control)
        {
            return key.Key switch
            {
                ConsoleKey.UpArrow => session.MoveExpandedDirectory(-1),
                ConsoleKey.DownArrow => session.MoveExpandedDirectory(1),
                _ => false
            };
        }

        if (key.Modifiers != 0)
            return false;

        return key.Key switch
        {
            ConsoleKey.UpArrow => session.MoveSelection(-1),
            ConsoleKey.DownArrow => session.MoveSelection(1),
            ConsoleKey.RightArrow => session.ExpandOrEnterSelected(),
            ConsoleKey.LeftArrow => session.CollapseOrMoveToParent(),
            ConsoleKey.Spacebar => session.PreviewSelected(),
            ConsoleKey.Enter => session.OpenSelected(),
            ConsoleKey.Escape => session.EscapeTree(),
            ConsoleKey.PageUp => session.MoveSelectionBy(-Rows),
            ConsoleKey.PageDown => session.MoveSelectionBy(Rows),
            ConsoleKey.Home => session.MoveSelectionBy(session.SelectedIndex < 0 ? 1 : -session.SelectedIndex),
            ConsoleKey.End => session.MoveSelectionBy(session.SelectedIndex < 0 ? -1 : session.TreeRows.Count - 1 - session.SelectedIndex),
            _ => false
        };
    }

    private void DrawSearch(DocumentSearch search)
    {
        var counter = search.Pending ? "…" : search.Failed ? "Failed" : $"{search.Number}/{search.Count}";
        const string label = " Find ";
        var width = _width - label.Length - counter.Length - 2;
        var query = search.Query;
        var caret = search.Caret;
        if (query.Length > 0 && CharUnicodeInfo.GetUnicodeCategory(query, 0) is
            UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.SpacingCombiningMark)
        {
            query = "◌" + query;
            if (caret > 0)
                caret++;
        }
        var cell = _queryMap.Cell(query, caret);
        var size = TerminalText.CaretWidth(query, caret, cell);
        var offset = Math.Max(0, cell + size - width);
        var text = TerminalText.Slice(query, width, offset, out _, editor: true, map: _queryMap);
        var row = _height - 2;
        var color = search.Failed ? TerminalTheme.Error : TerminalTheme.Title;
        _frame.Write(0, row, _width, $"{TerminalTheme.Directory}{label}{TerminalTheme.Text}{text}{color} {counter}");
        _cursor = (label.Length + cell - offset, row);
    }

    private void DrawBottom(int left, int right)
    {
        var treeLine = new string('─', left);
        var codeLine = new string('─', right);
        _frame.Write(0, _height - 2, _width, $"{TerminalTheme.Frame}└{treeLine}┴{codeLine}┘");
    }

    private void DrawBorder(int left, int right)
    {
        DrawBottom(left, right);
        for (var y = 1; y <= Rows; y++)
        {
            _frame.Write(0, y, 1, TerminalTheme.Frame + "│");
            _frame.Write(left + 1, y, 1, TerminalTheme.Frame + "│");
            _frame.Write(_width - 1, y, 1, TerminalTheme.Frame + "│");
        }
    }

    private static string Title(string title, int width, string titleStyle)
    {
        var text = TerminalText.Clip(title, width - 4);
        var line = new string('─', Math.Max(0, width - UnicodeCalculator.GetWidth(text) - 3));
        return $"{TerminalTheme.Frame}─{titleStyle} {text} {TerminalTheme.Frame}{line}";
    }

    private void DrawTree(int width)
    {
        var name = Path.GetFileName(session.Root);
        var titleStyle = session.Focus == SessionFocus.Tree ? TerminalTheme.Directory : TerminalTheme.Title;
        _frame.Write(0, 0, width + 2, $"{TerminalTheme.Frame}┌{Title(name.Length == 0 ? session.Root : name, width, titleStyle)}┬");

        var rows = session.TreeRows;
        if (session.SelectedIndex < 0)
        {
            _treeFirst = 0;
        }
        else if (session.IsRevealing)
        {
            _treeFirst = Math.Clamp(_treeFirst, 0, Math.Max(0, rows.Count - Rows));
        }
        else
        {
            var selected = session.SelectedIndex;
            _treeFirst = Math.Clamp(_treeFirst, Math.Max(0, selected - Rows + 1), selected);
            _treeFirst = Math.Min(_treeFirst, Math.Max(0, rows.Count - Rows));
        }

        const int markerWidth = 2;
        const int minNameWidth = 5;
        var cursorWidth = width - 2;
        var maxIndent = Math.Max(0, cursorWidth - markerWidth - minNameWidth);
        for (var row = 0; row < Rows; row++)
        {
            var index = _treeFirst + row;
            if (index >= rows.Count)
            {
                _frame.Write(1, row + 1, width, "");
                continue;
            }

            var node = rows[index];
            var indentWidth = Math.Min(node.Depth * 2, maxIndent);
            var indent = indentWidth == 0 ? "" : new string(' ', indentWidth);
            var marker = !node.Entry.IsDirectory
                ? "  "
                : node.IsExpanded
                    ? "▾ "
                    : "▸ ";

            var (suffix, suffixStyle) = node.Entry.IsDirectory
                ? node.State switch
                {
                    TreeNodeState.Loading => (" (loading)", TerminalTheme.Muted),
                    TreeNodeState.Expanded when node.IsEmpty => (" (empty)", TerminalTheme.Muted),
                    TreeNodeState.Collapsed when node.Error is { } dirError => (FormatTreeError(dirError), TerminalTheme.Error),
                    _ => ("", "")
                }
                : ("", "");

            if (index == session.SelectedIndex)
            {
                var cursor = !Dialog && session.Focus == SessionFocus.Tree ? TerminalTheme.Cursor : TerminalTheme.InactiveCursor;
                var text = TerminalText.Clip(indent + marker + node.Entry.Name + suffix, cursorWidth);
                var pad = Math.Max(0, cursorWidth - UnicodeCalculator.GetWidth(text));
                _frame.Write(1, row + 1, width, cursor.Start + text + new string(' ', pad) + cursor.End);
                continue;
            }

            var baseStyle = node.Entry.IsDirectory ? TerminalTheme.Directory : TerminalTheme.Text;
            if (!node.IsExpanded && session.Changes.Snapshot is { } snapshot)
                baseStyle = TerminalTheme.GitColor(snapshot.Marker(node.Entry.Path), baseStyle);
            if (!node.Entry.IsDirectory)
            {
                // Key by tree index so scrolling can reuse the overlapping rows.
                ref var cached = ref _fileRows[index % _fileRows.Length];
                if (cached.Name != node.Entry.Name || cached.Indent != indentWidth || cached.Color != baseStyle)
                {
                    var label = TerminalText.Clip(" " + indent + marker + node.Entry.Name, width);
                    cached = (node.Entry.Name, indentWidth, baseStyle, baseStyle + label);
                }
                _frame.Write(1, row + 1, width, cached.Output);
                continue;
            }

            var mainText = TerminalText.Clip(" " + indent + marker + node.Entry.Name, width);
            if (suffix.Length == 0)
            {
                _frame.Write(1, row + 1, width, baseStyle + mainText);
            }
            else
            {
                var remaining = width - UnicodeCalculator.GetWidth(mainText);
                var suffixText = remaining > 0 ? TerminalText.Clip(suffix, remaining) : "";
                _frame.Write(
                    1,
                    row + 1,
                    width,
                    suffixText.Length > 0 ? baseStyle + mainText + suffixStyle + suffixText : baseStyle + mainText);
            }
        }
    }

    private void DrawTabs(int x, int width)
    {
        if (!IsTabBarDirty(width))
            return;

        UpdateTabBarCache(width);
        var tabs = session.Tabs;
        if (tabs.Count == 0)
        {
            _frame.Write(x, 0, width + 1, TerminalTheme.Frame + new string('─', width) + "┐");
            return;
        }

        var labels = BuildTabLabels(tabs);
        var activeIndex = 0;
        for (var i = 0; i < tabs.Count; i++)
        {
            if (ReferenceEquals(tabs[i], session.ActiveTab))
            {
                activeIndex = i;
                break;
            }
        }

        var maxTabsWidth = Math.Max(0, width - 2);
        var (start, end) = SelectVisibleTabRange(labels, activeIndex, maxTabsWidth);

        var builder = new StringBuilder(width + 64);
        builder.Append(TerminalTheme.Frame).Append('─');
        var used = 1;

        if (start > 0 && used + 2 <= width - 1)
        {
            builder.Append(Overflow(0, start)).Append(TerminalTheme.Frame).Append('─');
            used += 2;
        }

        var activeStyle = !Dialog && session.Focus == SessionFocus.Document ? TerminalTheme.Cursor : TerminalTheme.InactiveCursor;

        for (var i = start; i <= end; i++)
        {
            var reserveRight = end < tabs.Count - 1 ? 3 : 1;
            var available = width - used - reserveRight;
            if (available <= 2)
                break;

            var label = labels[i];
            var suffix = label.Suffix;
            var textBudget = available - 2 - suffix.Length;
            var clipped = textBudget > 0 ? TerminalText.Clip(label.Text, textBudget) + suffix : suffix;
            var cellWidth = UnicodeCalculator.GetWidth(clipped) + 2;
            var style = i == activeIndex ? activeStyle : TerminalTheme.InactiveTab;
            builder.Append(style.Start).Append(clipped).Append(style.End);

            used += cellWidth;
        }

        if (end < tabs.Count - 1 && used + 2 <= width)
        {
            builder.Append(TerminalTheme.Frame).Append('─').Append(Overflow(end + 1, tabs.Count));
            used += 2;
        }

        var trailing = Math.Max(0, width - used);
        builder.Append(TerminalTheme.Frame).Append('─', trailing).Append('┐');
        _frame.Write(x, 0, width + 1, builder.ToString());
    }

    private string Overflow(int start, int end)
    {
        for (var i = start; i < end; i++)
            if (session.Tabs[i].SaveError is not null)
                return TerminalTheme.Error + "!";
        return TerminalTheme.Muted + "…";
    }

    private bool IsTabBarDirty(int width)
    {
        var tabs = session.Tabs;
        if (_tabBarWidth != width
            || _tabBarFocus != session.Focus
            || !ReferenceEquals(_tabBarActiveTab, session.ActiveTab)
            || _tabBarTabs.Count != tabs.Count)
        {
            return true;
        }

        for (var i = 0; i < tabs.Count; i++)
        {
            var tab = tabs[i];
            var cached = _tabBarTabs[i];
            if (cached.Name != tab.Name || cached.RelativePath != tab.RelativePath || cached.Suffix != Suffix(tab))
                return true;
        }

        return false;
    }

    private void UpdateTabBarCache(int width)
    {
        var tabs = session.Tabs;
        _tabBarWidth = width;
        _tabBarFocus = session.Focus;
        _tabBarActiveTab = session.ActiveTab;
        _tabBarTabs.Clear();
        for (var i = 0; i < tabs.Count; i++)
        {
            var tab = tabs[i];
            _tabBarTabs.Add((tab.Name, tab.RelativePath, Suffix(tab)));
        }
    }

    private string Suffix(DocumentTab tab) =>
        (tab.IsPinned ? "+" : "") + (!session.Settings.AutoSave && tab.IsModified ? "*" : "") + (tab.SaveError is null ? "" : "!");

    private (string Text, string Suffix)[] BuildTabLabels(IReadOnlyList<DocumentTab> tabs)
    {
        if (tabs.Count == 1)
        {
            var single = tabs[0];
            return [(single.Name, Suffix(single))];
        }

        var duplicateNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < tabs.Count; i++)
        {
            if (!seen.Add(tabs[i].Name))
                duplicateNames.Add(tabs[i].Name);
        }

        var labels = new (string Text, string Suffix)[tabs.Count];
        for (var i = 0; i < tabs.Count; i++)
        {
            var tab = tabs[i];
            var baseName = duplicateNames.Contains(tab.Name) ? tab.RelativePath : tab.Name;
            labels[i] = (baseName, Suffix(tab));
        }

        return labels;
    }

    private static (int Start, int End) SelectVisibleTabRange((string Text, string Suffix)[] labels, int activeIndex, int maxWidth)
    {
        var widths = new int[labels.Length];
        var total = 0;
        for (var i = 0; i < labels.Length; i++)
        {
            widths[i] = UnicodeCalculator.GetWidth(labels[i].Text) + labels[i].Suffix.Length + 2;
            total += widths[i];
        }

        if (total <= maxWidth)
            return (0, labels.Length - 1);

        var start = activeIndex;
        var end = activeIndex;
        var used = widths[activeIndex];
        while (true)
        {
            var expanded = false;
            if (end + 1 < labels.Length)
            {
                var nextUsed = used + widths[end + 1];
                var overflow = (start > 0 ? 2 : 0) + (end + 1 < labels.Length - 1 ? 2 : 0);
                if (nextUsed + overflow <= maxWidth)
                {
                    end++;
                    used = nextUsed;
                    expanded = true;
                }
            }

            if (start - 1 >= 0)
            {
                var nextUsed = used + widths[start - 1];
                var overflow = (start - 1 > 0 ? 2 : 0) + (end < labels.Length - 1 ? 2 : 0);
                if (nextUsed + overflow <= maxWidth)
                {
                    start--;
                    used = nextUsed;
                    expanded = true;
                }
            }

            if (!expanded)
                break;
        }

        return (start, end);
    }

    private void DrawContent(int x, int width)
    {
        var textWidth = width - 2;
        var preview = session.Preview;
        var tab = session.ActiveTab;
        var content = session.DisplayedContent;
        var error = session.DirectoryError ?? content?.Error;

        var startRow = 0;
        if (session.DirectoryError is null && !session.IsLoadingDirectory && preview is not null)
        {
            var banner = TerminalText.Clip($"Preview · {preview.RelativePath}", textWidth);
            _frame.Write(x + 1, 1, textWidth, TerminalTheme.PreviewBanner + banner);
            startRow = 1;
        }

        var message = error switch
        {
            ReadError.NotFound => "Path not found.",
            ReadError.AccessDenied => "Access denied.",
            ReadError.ReadFailed => "Unable to read this path.",
            ReadError.Incomplete => "Read incomplete. File length changed.",
            ReadError.Binary => "Binary file or unsupported encoding.",
            ReadError.TooLarge => "File exceeds the 2 MiB preview limit.",
            _ when session.IsLoadingDirectory => "Loading…",
            _ when preview is null && tab is null => null,
            _ when content is null => "Loading…",
            _ when content.Lines.Count == 0 => "Empty file.",
            _ => null
        };

        var lines = content?.Lines ?? [];
        var hasDocument = session.DirectoryError is null && !session.IsLoadingDirectory && (preview is not null || tab is not null);
        var digits = Math.Max(2, lines.Count.ToString(CultureInfo.InvariantCulture).Length);
        var editor = session.Editor;
        var search = session.Search;
        var current = search?.Current;
        var searchId = current is null ? 0 : search!.RequestId;
        if (editor is not null && lines.Count > 0)
        {
            var line = lines[editor.Caret.Line];
            var cell = _lineMap.Cell(line, editor.Caret.Column);
            var caretWidth = TerminalText.CaretWidth(line, editor.Caret.Column, cell);
            if (current is { } match)
                caretWidth = Math.Max(caretWidth, _lineMap.Cell(line, match.Column + search!.Query.Length) - cell);
            editor.FollowCaret(Rows, textWidth - digits - 2, cell, caretWidth);
            _cursor = (x + 1 + digits + 2 + cell - editor.FirstColumn, 1 + editor.Caret.Line - editor.FirstLine);
        }

        var baseColor = session.IsCSharp ? TerminalTheme.Code : TerminalTheme.Text;
        var colors = message is null ? session.HighlightVisibleLines(Rows - startRow) : null;
        for (var row = startRow; row < Rows; row++)
        {
            var bodyRow = row - startRow;
            var lineText = "";
            if (message is not null)
            {
                if (bodyRow == 0)
                {
                    var style = error is null ? TerminalTheme.Muted : TerminalTheme.Error;
                    lineText = style + TerminalText.Clip(message, textWidth);
                }
            }
            else if (hasDocument)
            {
                var index = session.FirstLine + bodyRow;
                if (index < lines.Count)
                {
                    var from = -1;
                    var to = -1;
                    if (editor?.Selection is { } range && index >= range.Start.Line && index <= range.End.Line)
                    {
                        from = index == range.Start.Line ? range.Start.Column : 0;
                        to = index == range.End.Line ? range.End.Column : int.MaxValue;
                    }
                    var source = lines[index];
                    var spans = colors?[index] ?? [];
                    if (editor is null)
                    {
                        lineText = FormatLine(source, index, textWidth, digits, from, to, false, spans, baseColor);
                    }
                    else
                    {
                        if (_editorRows.Length == 0)
                            _editorRows = new RenderedLine[2 * Rows];
                        ref var cached = ref _editorRows[index % _editorRows.Length];
                        var active = current is { } hit && hit.Line == index ? hit.Column : -1;
                        if (cached.Index != index || cached.Digits != digits || cached.Offset != session.FirstColumn
                            || cached.From != from || cached.To != to || cached.Text != source || cached.Spans != spans
                            || cached.BaseColor != baseColor || cached.SearchId != searchId || cached.CurrentMatch != active)
                        {
                            cached = new(index, digits, session.FirstColumn, from, to, source, spans, baseColor, searchId, active,
                                FormatLine(source, index, textWidth, digits, from, to, true, spans, baseColor));
                        }
                        lineText = cached.Output;
                    }
                }
            }

            _frame.Write(x + 1, row + 1, textWidth, lineText, code: baseColor == TerminalTheme.Code);
        }
    }

    private string FormatLine(string source, int index, int width, int digits, int from, int to, bool editor,
        ImmutableArray<HighlightSpan> spans, string baseColor)
    {
        var number = (index + 1).ToString(CultureInfo.InvariantCulture).PadLeft(digits);
        var text = TerminalText.Slice(source, width - digits - 2, session.FirstColumn, out _, from, to, editor,
            _lineMap, spans.AsSpan(), baseColor, session.Search, index);
        return $"{TerminalTheme.Muted}{number}  {baseColor}{text}";
    }

    private void DrawDialog(int x, int width)
    {
        // Opening a prompt always advances ContentVersion, even if it directly
        // replaces another prompt in the same input batch.
        _shownDialogVersion = session.ContentVersion;
        var targets = session.ClosePrompt;
        var group = targets?.Count > 1;
        string[] actions = session.ConfirmReload ? ["Reload", "Cancel"] :
            session.ConfirmCloseConflict ? ["Close without saving", "Cancel"] :
            group ? ["Save All", "Discard All", "Cancel"] : ["Save", "Discard", "Cancel"];
        var choice = actions[_choice];
        var heading = session.ConfirmReload ? "Discard edits and reload?" :
            session.ConfirmCloseConflict ? "File conflict" : "Unsaved changes";
        var limit = width - 2;
        _maxPathOffset = 0;
        _pathStep = limit / 2;
        for (var row = 0; row < Rows; row++)
        {
            var text = "";
            if (row == Rows - 1)
            {
                var cursor = TerminalTheme.Cursor;
                var total = actions.Sum(action => action.Length + 2);
                if (total <= limit)
                    text = string.Concat(actions.Select(action => action == choice
                        ? cursor.Start + action + cursor.End
                        : TerminalTheme.Muted + " " + action + " "));
                else
                    text = cursor.Start + TerminalText.Clip(choice, limit - 2) + cursor.End;
            }
            else if (row == 0)
                text = TerminalTheme.Title + TerminalText.Clip(heading, limit);
            else if (_firstPath + row - 1 < (targets?.Count ?? 1))
            {
                var tab = targets?[_firstPath + row - 1] ?? session.ActiveTab!;
                var last = Math.Max(0, TerminalText.Cell(tab.Path, tab.Path.Length) - limit);
                _maxPathOffset = Math.Max(_maxPathOffset, last);
                text = TerminalTheme.Text + (_pathOffset is { } offset
                    ? TerminalText.Slice(tab.Path, limit, Math.Min(offset, last), out _)
                    : TerminalText.ClipPath(tab.RelativePath, limit));
            }
            _frame.Write(x + 1, row + 1, limit, text);
        }
    }

    private string? Notice()
    {
        if (Dialog)
            return "←→ Choose  Home Shift+←→ Path  End Names  PgUp/PgDn Files  Enter Confirm  Esc Cancel";
        if (_notice is not null)
            return _notice;
        if (session.CloseBlockedBy is { SaveError: { } blocked } failed && failed != session.Editor)
            return WithPath($"Alt+E  {SaveReason(blocked)}", failed.Path);
        if (session.ActiveTab is { SaveError: { } error } tab)
        {
            var message = SaveReason(error);
            const string actions = "Ctrl+C copy  Ctrl+R reload  Ctrl+S retry";
            var room = _width - 2 - message.Length - 2;
            var hints = room >= actions.Length ? actions :
                room >= "Ctrl+C Ctrl+R Ctrl+S".Length ? "Ctrl+C Ctrl+R Ctrl+S" : "Ctrl+C Ctrl+R";
            return WithPath($"{message}  {hints}", tab.Path);
        }
        if (session.Editor?.Content?.ReadOnlyReason is { } reason)
            return reason == ReadError.AccessDenied ? "Read-only. No write access." : "Read-only. Editing requires UTF-8.";
        if (session.OpenError is { } openError)
            return openError switch
            {
                ReadError.NotFound => "Working file not found.",
                ReadError.AccessDenied => "Access denied.",
                _ => "Cannot open working file."
            };
        return session.Settings.Warning;
    }

    private string WithPath(string message, string path)
    {
        var space = _width - 2 - message.Length - 2;
        if (space < 2)
            return message;
        return $"{message}  {TerminalText.ClipPath(path, space)}";
    }

    private static string SaveReason(SaveError error) => error switch
    {
        SaveError.Conflict => "File conflict",
        SaveError.AccessDenied => "Access denied",
        SaveError.ReloadFailed => "Reload failed",
        _ => "Save failed"
    };

    private void DrawStatus(int width, int y)
    {
        var innerWidth = width - 2;
        var notice = Notice();
        if (notice is not null || _showingNotice)
        {
            _frame.Write(1, y, innerWidth, notice is null ? "" : TerminalTheme.Error + TerminalText.Clip(notice, innerWidth));
            _clearNoticeOnInput = !Dialog && _notice is not null;
            _showingNotice = notice is not null;
            if (_showingNotice)
            {
                _frame.Forget(width - _statusSlotWidth - 1, y);
                return;
            }
        }
        var (hints, hintsSlotWidth) = session.Focus == SessionFocus.Changes
            ? ChangesHints(innerWidth) : SelectStatusHints(innerWidth);
        if (_statusSlotWidth != hintsSlotWidth)
        {
            _frame.Write(1, y, innerWidth, "");
            _frame.Forget(width - _statusSlotWidth - 1, y);
            _statusSlotWidth = hintsSlotWidth;
        }
        if (session.Search is not null)
            hints = hintsSlotWidth >= 50 ? "Enter/F3 Next   Shift+F3 Previous   Esc Close" :
                hintsSlotWidth >= 18 ? "F3 Next  Esc Close" : "Esc Close";
        var path = session.Focus == SessionFocus.Document
            ? session.ActiveTab?.Path ?? session.Selected?.Path ?? session.Root
            : session.Focus == SessionFocus.Changes ? ChangesPath()
            : session.Selected?.Path ?? session.Root;

        var pathWidth = Math.Max(0, innerWidth - hintsSlotWidth - 2);
        var status = session.RevealError switch
        {
            ReadError.NotFound => "File not found.",
            ReadError.AccessDenied => "Access denied.",
            ReadError.OutsideRoot => pathWidth >= 21 ? "Outside project root." : "Outside root.",
            null => null,
            _ => "Reveal failed."
        };
        var style = status is null ? TerminalTheme.Text : TerminalTheme.Error;
        if (status is null && session.Focus == SessionFocus.Changes && session.Changes.Selected is { } selected)
            style = TerminalTheme.GitColor(selected.Change.Marker);
        var text = status is null && session.Focus == SessionFocus.Changes
            ? TerminalText.ClipPath(path, pathWidth) : TerminalText.Clip(status ?? path, pathWidth);
        _frame.Write(1, y, pathWidth, style + text);

        var paddedHints = hints.Length < hintsSlotWidth
            ? new string(' ', hintsSlotWidth - hints.Length) + hints
            : hints;
        _frame.Write(width - hintsSlotWidth - 1, y, hintsSlotWidth, TerminalTheme.Muted + paddedHints);
    }

    private (string Hints, int SlotWidth) SelectStatusHints(int innerWidth)
    {
        const string treeFull = "↑↓ Move   Ctrl+↑↓ Branch   ←→ Fold   Space Preview   Enter Open   Alt+2 Changes   " +
            "Ctrl+Alt+←→ Tabs   Alt+W Close   Alt+X Close others   Alt+P Pin   Alt+F1 Reveal   Esc Back   Ctrl+Q Quit";
        const string treeMedium = "↑↓ Move   ←→ Fold   Space Preview   Enter Open   Alt+F1 Reveal   Ctrl+Q Quit";
        const string docFull = "Alt+1 Tree   Alt+2 Changes   Alt+F1 Reveal   Ctrl+Alt+←→ Tabs   Alt+W Close   Alt+X Close others   " +
            "Alt+P Pin   Ctrl+F Find   Ctrl+S Save   Ctrl+Z Undo   Ctrl+Shift+Z Redo   Ctrl+Q Quit";
        const string docMedium = "Alt+1 Tree   Alt+F1 Reveal   Ctrl+F Find   Ctrl+S Save   Ctrl+Q Quit";
        const string narrow = "Ctrl+Q Quit";

        var fullSlot = Math.Max(treeFull.Length, docFull.Length);
        if (innerWidth >= fullSlot + 17)
            return (session.Focus == SessionFocus.Tree ? treeFull : docFull, fullSlot);

        var mediumSlot = Math.Max(treeMedium.Length, docMedium.Length);
        if (innerWidth >= mediumSlot + 17)
            return (session.Focus == SessionFocus.Tree ? treeMedium : docMedium, mediumSlot);

        const string compact = "Alt+F1 Reveal   Ctrl+Q Quit";
        if (innerWidth >= compact.Length + 17)
            return (compact, compact.Length);

        return (narrow, narrow.Length);
    }

    private static string FormatTreeError(ReadError error) => error switch
    {
        ReadError.NotFound => " (not found)",
        ReadError.AccessDenied => " (access denied)",
        _ => " (read error)"
    };
}
