using System.Globalization;
using System.Text;
using Paelyx.Revi.Application;
using Wcwidth;

namespace Paelyx.Revi.Terminal;

internal sealed class MainWindow(ReadingSession session)
{
    private readonly AnsiFrame _frame = new();
    private int _width;
    private int _height;
    private int _treeFirst;
    private bool _canScrollRight;
    private (long ContentVersion, int FirstLine, int FirstColumn, int Width, int Height)? _canScrollRightKey;
    private int _tabBarWidth = -1;
    private SessionFocus _tabBarFocus;
    private DocumentTab? _tabBarActiveTab;
    private readonly List<(DocumentTab Tab, bool IsModified)> _tabBarTabs = [];
    private long? _loadingAt;
    private bool _hasContent;
    private long _renderedTreeVersion = -1;
    private long _renderedContentVersion = -1;

    private int Rows => Math.Max(1, _height - 3);
    private int ContentRows => session.Preview is not null ? Math.Max(1, Rows - 1) : Rows;

    public bool Handle(ConsoleKeyInfo key)
    {
        if (key is { Key: ConsoleKey.F1, Modifiers: ConsoleModifiers.Alt })
            return session.RevealActiveFile();

        if (key is { Key: ConsoleKey.D1, Modifiers: ConsoleModifiers.Alt })
            return session.FocusTree();

        if (key is { Key: ConsoleKey.X, Modifiers: ConsoleModifiers.Alt })
            return session.CloseActiveTab();

        if (key.Modifiers == (ConsoleModifiers.Control | ConsoleModifiers.Alt))
        {
            return key.Key switch
            {
                ConsoleKey.LeftArrow => session.SwitchTab(-1),
                ConsoleKey.RightArrow => session.SwitchTab(1),
                _ => false
            };
        }

        if (session.Focus == SessionFocus.Tree)
            return HandleTree(key);

        return HandleDocument(key);
    }

    public int NextRefresh(long now) => _loadingAt is { } due ? (int)Math.Max(0, due - now) : Timeout.Infinite;

    public string Render(int width, int height, long now = 0, bool changed = true)
    {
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
            _canScrollRight = false;
            _canScrollRightKey = null;
            _tabBarWidth = -1;
            _renderedTreeVersion = -1;
            _renderedContentVersion = -1;
            _frame.Clear();
        }

        if (width < 32 || height < 4)
        {
            _canScrollRight = false;
            _canScrollRightKey = null;
            _tabBarWidth = -1;
            _renderedTreeVersion = -1;
            _renderedContentVersion = -1;
            _frame.Write(0, 0, width, TerminalTheme.Text + TerminalText.Clip("Ctrl+Q Quit", width));
            return _frame.Flush();
        }

        var left = Math.Max(10, width / 5);
        var right = width - left - 3;
        if (resized)
            DrawBorder(left, right);

        if (resized || _renderedTreeVersion != session.TreeVersion)
        {
            _renderedTreeVersion = session.TreeVersion;
            DrawTree(left);
            DrawStatus(width, height - 1);
        }

        if (!resized && _renderedContentVersion == session.ContentVersion && _loadingAt is null)
            return _frame.Flush();

        // Move the selection immediately. Keep the last complete content and its
        // own header together until the next read is ready or a slow read needs feedback.
        var isPendingContent = session.DirectoryError is null
            && !session.IsLoadingDirectory
            && (session.Preview is { Content: null }
                || (session.Preview is null && session.ActiveTab is { Content: null }));

        if (_hasContent && isPendingContent)
        {
            _loadingAt ??= now + 40;
            if (now < _loadingAt)
                return _frame.Flush();
        }

        _loadingAt = null;
        _renderedContentVersion = session.ContentVersion;
        _hasContent = session.DisplayedContent is { Error: null, Lines.Count: > 0 };
        DrawTabs(left + 2, right);
        DrawContent(left + 2, right);
        DrawStatus(width, height - 1);
        return _frame.Flush();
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
            _ => false
        };
    }

    private bool HandleDocument(ConsoleKeyInfo key)
    {
        if (key.Modifiers != 0)
            return false;

        return key.Key switch
        {
            ConsoleKey.UpArrow => session.Scroll(-1, ContentRows),
            ConsoleKey.DownArrow => session.Scroll(1, ContentRows),
            ConsoleKey.PageUp => session.Scroll(-ContentRows, ContentRows),
            ConsoleKey.PageDown => session.Scroll(ContentRows, ContentRows),
            ConsoleKey.LeftArrow => session.ScrollHorizontally(session.FirstColumn > 0 ? -HorizontalStep() : 0),
            ConsoleKey.RightArrow => session.ScrollHorizontally(CanScrollRight() ? HorizontalStep() : 0),
            _ => false
        };
    }

    private int HorizontalStep()
    {
        if (_width < 32 || _height < 4 || session.DisplayedContent is not { Error: null, Lines.Count: > 0 } content)
            return 8;

        return Math.Clamp(VisibleTextWidth(content.Lines.Count) - 2, 1, 8);
    }

    private int VisibleTextWidth(int lineCount)
    {
        var left = Math.Max(10, _width / 5);
        var textWidth = _width - left - 5;
        var digits = Math.Max(2, lineCount.ToString(CultureInfo.InvariantCulture).Length);
        return textWidth - digits - 2;
    }

    private bool CanScrollRight()
    {
        var key = (session.ContentVersion, session.FirstLine, session.FirstColumn, _width, _height);
        if (_canScrollRightKey == key)
            return _canScrollRight;

        var result = ComputeCanScrollRight();
        _canScrollRight = result;
        _canScrollRightKey = key;
        return result;
    }

    private bool ComputeCanScrollRight()
    {
        if (_width < 32 || _height < 4 || session.DirectoryError is not null || session.IsLoadingDirectory)
            return false;

        if (session.DisplayedContent is not { Error: null, Lines.Count: > 0 } content)
            return false;

        var lines = content.Lines;
        var visibleWidth = VisibleTextWidth(lines.Count);
        if (visibleWidth <= 0)
            return false;

        var last = Math.Min(lines.Count, session.FirstLine + ContentRows);
        for (var index = session.FirstLine; index < last; index++)
        {
            _ = TerminalText.Slice(lines[index], visibleWidth, session.FirstColumn, out var clipped);
            if (clipped)
                return true;
        }

        return false;
    }

    private void DrawBorder(int left, int right)
    {
        var treeLine = new string('─', left);
        var codeLine = new string('─', right);
        _frame.Write(0, _height - 2, _width, $"{TerminalTheme.Frame}└{treeLine}┴{codeLine}┘");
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
                var cursor = session.Focus == SessionFocus.Tree ? TerminalTheme.Cursor : TerminalTheme.InactiveCursor;
                var text = TerminalText.Clip(indent + marker + node.Entry.Name + suffix, cursorWidth);
                var pad = Math.Max(0, cursorWidth - UnicodeCalculator.GetWidth(text));
                _frame.Write(1, row + 1, width, cursor.Start + text + new string(' ', pad) + cursor.End);
                continue;
            }

            var baseStyle = node.Entry.IsDirectory ? TerminalTheme.Directory : TerminalTheme.Text;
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
            builder.Append(TerminalTheme.Muted).Append('…').Append(TerminalTheme.Frame).Append('─');
            used += 2;
        }

        var activeStyle = session.Focus == SessionFocus.Document ? TerminalTheme.Cursor : TerminalTheme.InactiveCursor;

        for (var i = start; i <= end; i++)
        {
            var reserveRight = end < tabs.Count - 1 ? 3 : 1;
            var available = width - used - reserveRight;
            if (available <= 2)
                break;

            var label = labels[i];
            var suffix = label.IsModified ? "*" : "";
            var textBudget = available - 2 - suffix.Length;
            var clipped = textBudget > 0 ? TerminalText.Clip(label.Text, textBudget) + suffix : suffix;
            var cellWidth = UnicodeCalculator.GetWidth(clipped) + 2;
            var style = i == activeIndex ? activeStyle : TerminalTheme.InactiveTab;
            builder.Append(style.Start).Append(clipped).Append(style.End);

            used += cellWidth;
        }

        if (end < tabs.Count - 1 && used + 2 <= width)
        {
            builder.Append(TerminalTheme.Frame).Append('─').Append(TerminalTheme.Muted).Append('…');
            used += 2;
        }

        var trailing = Math.Max(0, width - used);
        builder.Append(TerminalTheme.Frame).Append('─', trailing).Append('┐');
        _frame.Write(x, 0, width + 1, builder.ToString());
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
            if (!ReferenceEquals(_tabBarTabs[i].Tab, tabs[i]) || _tabBarTabs[i].IsModified != tabs[i].IsModified)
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
            _tabBarTabs.Add((tabs[i], tabs[i].IsModified));
    }

    private static (string Text, bool IsModified)[] BuildTabLabels(IReadOnlyList<DocumentTab> tabs)
    {
        if (tabs.Count == 1)
        {
            var single = tabs[0];
            return [(single.Name, single.IsModified)];
        }

        var duplicateNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < tabs.Count; i++)
        {
            if (!seen.Add(tabs[i].Name))
                duplicateNames.Add(tabs[i].Name);
        }

        var labels = new (string Text, bool IsModified)[tabs.Count];
        for (var i = 0; i < tabs.Count; i++)
        {
            var tab = tabs[i];
            var baseName = duplicateNames.Contains(tab.Name) ? tab.RelativePath : tab.Name;
            labels[i] = (baseName, tab.IsModified);
        }

        return labels;
    }

    private static (int Start, int End) SelectVisibleTabRange((string Text, bool IsModified)[] labels, int activeIndex, int maxWidth)
    {
        var widths = new int[labels.Length];
        var total = 0;
        for (var i = 0; i < labels.Length; i++)
        {
            widths[i] = UnicodeCalculator.GetWidth(labels[i].Text) + (labels[i].IsModified ? 1 : 0) + 2;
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
        var canScrollRight = false;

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
                    var number = (index + 1).ToString(CultureInfo.InvariantCulture).PadLeft(digits);
                    var text = TerminalText.Slice(lines[index], textWidth - digits - 2, session.FirstColumn, out var clipped);
                    canScrollRight |= clipped;
                    lineText = $"{TerminalTheme.Muted}{number}  {TerminalTheme.Text}{text}";
                }
            }

            _frame.Write(x + 1, row + 1, textWidth, lineText);
        }

        _canScrollRight = canScrollRight;
        _canScrollRightKey = (session.ContentVersion, session.FirstLine, session.FirstColumn, _width, _height);
    }

    private void DrawStatus(int width, int y)
    {
        var innerWidth = width - 2;
        var (hints, hintsSlotWidth) = SelectStatusHints(innerWidth);
        var path = session.Focus == SessionFocus.Document
            ? session.ActiveTab?.Path ?? session.Selected?.Path ?? session.Root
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
        _frame.Write(1, y, pathWidth, style + TerminalText.Clip(status ?? path, pathWidth));

        var paddedHints = hints.Length < hintsSlotWidth
            ? new string(' ', hintsSlotWidth - hints.Length) + hints
            : hints;
        _frame.Write(width - hintsSlotWidth - 1, y, hintsSlotWidth, TerminalTheme.Muted + paddedHints);
    }

    private (string Hints, int SlotWidth) SelectStatusHints(int innerWidth)
    {
        const string treeFull = "↑↓ Move   Ctrl+↑↓ Branch   ←→ Fold   Space Preview   Enter Open   " +
            "Ctrl+Alt+←→ Tabs   Alt+X Close   Alt+F1 Reveal   Esc Back   Ctrl+Q Quit";
        const string treeMedium = "↑↓ Move   ←→ Fold   Space Preview   Enter Open   Alt+F1 Reveal   Ctrl+Q Quit";
        const string docFull = "Alt+1 Tree   Alt+F1 Reveal   Ctrl+Alt+←→ Tabs   Alt+X Close   ↑↓/PgUp/PgDn Scroll   ←→ Pan   Ctrl+Q Quit";
        const string docMedium = "Alt+1 Tree   Alt+F1 Reveal   Ctrl+Alt+←→ Tabs   PgUp/PgDn Scroll   Ctrl+Q Quit";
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
