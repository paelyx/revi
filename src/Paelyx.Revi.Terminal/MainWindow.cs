using System.Globalization;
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
    private long? _loadingAt;
    private bool _hasContent;

    private int Rows => Math.Max(1, _height - 3);

    public bool Handle(ConsoleKey key)
    {
        switch (key)
        {
            case ConsoleKey.UpArrow:
            case ConsoleKey.DownArrow:
                return session.MoveFile(key == ConsoleKey.UpArrow ? -1 : 1);
            case ConsoleKey.PageUp:
            case ConsoleKey.PageDown:
                var previous = session.FirstLine;
                session.Scroll(key == ConsoleKey.PageUp ? -Rows : Rows, Rows);
                return session.FirstLine != previous;
            case ConsoleKey.LeftArrow when session.FirstColumn > 0:
                session.ScrollHorizontally(-8);
                return true;
            case ConsoleKey.RightArrow when _canScrollRight && session.Preview is not null:
                session.ScrollHorizontally(8);
                return true;
            default:
                return false;
        }
    }

    public int NextRefresh(long now) => _loadingAt is { } due ? (int)Math.Max(0, due - now) : Timeout.Infinite;

    public string Render(int width, int height, long now = 0, bool changed = true)
    {
        var resized = (_width, _height) != (width, height);
        if (!changed && !resized && NextRefresh(now) != 0)
            return "";

        if (resized)
        {
            (_width, _height) = (width, height);
            session.Scroll(0, Rows);
            _loadingAt = null;
            _hasContent = false;
            _frame.Clear();
        }

        if (width < 32 || height < 4)
        {
            _canScrollRight = false;
            _frame.Write(0, 0, width, TerminalTheme.Text + TerminalText.Clip("Ctrl+Q Quit", width));
            return _frame.Flush();
        }

        var left = Math.Max(10, width / 5);
        var right = width - left - 3;
        if (resized)
            DrawBorder(left, right);

        DrawTree(left);
        DrawStatus(width, height - 1);

        // Move the selection immediately. Keep the last complete preview and its own
        // title together until the next file is ready or a slow read needs feedback.
        if (_hasContent && session.Preview is null && session.Selected is not null)
        {
            _loadingAt ??= now + 40;
            if (now < _loadingAt)
                return _frame.Flush();
        }

        _loadingAt = null;
        _hasContent = session.Preview is { Error: null, Lines.Count: > 0 };
        DrawPreview(left + 2, right);
        return _frame.Flush();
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

    private static string Title(string title, int width)
    {
        var text = TerminalText.Clip(title, width - 4);
        var line = new string('─', width - UnicodeCalculator.GetWidth(text) - 3);
        return $"{TerminalTheme.Frame}─{TerminalTheme.Title} {text} {TerminalTheme.Frame}{line}";
    }

    private void DrawTree(int width)
    {
        var name = Path.GetFileName(session.Root);
        _frame.Write(0, 0, width + 2, $"{TerminalTheme.Frame}┌{Title(name.Length == 0 ? session.Root : name, width)}┬");
        var selected = Math.Max(0, session.SelectedIndex);
        _treeFirst = Math.Clamp(_treeFirst, Math.Max(0, selected - Rows + 1), selected);
        _treeFirst = Math.Min(_treeFirst, Math.Max(0, session.Entries.Count - Rows));
        for (var row = 0; row < Rows; row++)
        {
            var index = _treeFirst + row;
            if (index >= session.Entries.Count)
            {
                _frame.Write(1, row + 1, width, "");
                continue;
            }

            var entry = session.Entries[index];
            var style = entry.IsDirectory ? TerminalTheme.Directory : TerminalTheme.Text;
            var text = TerminalText.Clip((entry.IsDirectory ? " ▸ " : "   ") + entry.Name, width);
            if (index == session.SelectedIndex)
            {
                style = TerminalTheme.Cursor;
                text += new string(' ', width - UnicodeCalculator.GetWidth(text)) + TerminalTheme.Background;
            }

            _frame.Write(1, row + 1, width, style + text);
        }
    }

    private void DrawPreview(int x, int width)
    {
        _frame.Write(x, 0, width + 1, Title(session.Selected?.Name ?? "Preview", width) + "┐");
        _canScrollRight = false;
        var preview = session.Preview;
        var error = session.DirectoryError ?? preview?.Error;
        var message = error switch
        {
            ReadError.NotFound => "Path not found.",
            ReadError.AccessDenied => "Access denied.",
            ReadError.ReadFailed => "Unable to read this path.",
            ReadError.Binary => "Binary file or unsupported encoding.",
            ReadError.TooLarge => "File exceeds the 2 MiB preview limit.",
            _ when session.IsLoadingDirectory => "Loading…",
            _ when session.Selected is null => "No files in this directory.",
            _ when preview is null => "Loading…",
            _ when preview.Lines.Count == 0 => "Empty file.",
            _ => null
        };

        var lines = preview?.Lines ?? [];
        var digits = Math.Max(2, lines.Count.ToString(CultureInfo.InvariantCulture).Length);
        for (var row = 0; row < Rows; row++)
        {
            var content = "";
            var index = session.FirstLine + row;
            if (message is not null && row == 0)
            {
                var style = error is null ? TerminalTheme.Muted : TerminalTheme.Error;
                content = style + TerminalText.Clip(message, width - 2);
            }
            else if (message is null && index < lines.Count)
            {
                var number = (index + 1).ToString(CultureInfo.InvariantCulture).PadLeft(digits);
                var text = TerminalText.Slice(lines[index], width - digits - 4, session.FirstColumn, out var clipped);
                _canScrollRight |= clipped;
                content = $"{TerminalTheme.Muted}{number}  {TerminalTheme.Text}{text}";
            }

            _frame.Write(x + 1, row + 1, width - 2, content);
        }
    }

    private void DrawStatus(int width, int y)
    {
        const string keys = "↑↓ Files   ←→ Pan   PgUp/PgDn Scroll   Ctrl+Q Quit";
        var hints = width >= keys.Length + 16 ? keys : "Ctrl+Q Quit";
        var path = session.Selected?.Path ?? session.Root;
        _frame.Write(1, y, width - hints.Length - 4, TerminalTheme.Text + TerminalText.Clip(path, width - hints.Length - 4));
        _frame.Write(width - hints.Length - 1, y, hints.Length, TerminalTheme.Text + hints);
    }
}
