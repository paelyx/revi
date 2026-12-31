using System.Globalization;
using System.Text;

namespace Paelyx.Revi.Terminal;

// Each region owns a fixed run of columns until the next resize.
internal sealed class AnsiFrame
{
    private readonly Dictionary<(int X, int Y), string> _previous = [];
    private readonly StringBuilder _output = new();

    public void Clear()
    {
        _previous.Clear();
        _output.Append(TerminalTheme.Background).Append("\e[2J");
    }

    public void Write(int x, int y, int width, string content, bool code = false)
    {
        _previous.TryGetValue((x, y), out var old);
        if ((old ?? "") == content)
            return;

        _previous[(x, y)] = content;
        _output.Append(CultureInfo.InvariantCulture, $"\e[{y + 1};{x + 1}H");
        if (code && old is not null && TryWritePrefix(old, content))
            return;
        if (!string.IsNullOrEmpty(old))
            _output.Append(CultureInfo.InvariantCulture, $"\e[{width}X");
        _output.Append(content);
    }

    // Dense code can have kilobytes of SGR per row. Leave an identical suffix in place
    // only when every difference is an ASCII glyph at the same cell, with unchanged styles.
    private bool TryWritePrefix(string previous, string current)
    {
        if (current.Length < 256 || previous.Length != current.Length)
            return false;

        var end = current.Length;
        while (end > 0 && current[end - 1] == previous[end - 1])
            end--;
        if (current.Length - end < 96 || current.AsSpan().ContainsAnyExceptInRange('\0', '~'))
            return false;

        var escape = false;
        for (var i = 0; i < end; i++)
        {
            if (current[i] != previous[i]
                && (escape || current[i] is < ' ' or > '~' || previous[i] is < ' ' or > '~'))
                return false;
            if (current[i] == '\e')
                escape = true;
            else if (escape && current[i] == 'm')
                escape = false;
        }

        _output.Append(current.AsSpan(0, end)).Append(TerminalTheme.Code).Append(TerminalTheme.Background);
        return true;
    }

    private (int X, int Y)? _cursor;

    public void ForgetStatusHints(int y)
    {
        foreach (var key in _previous.Keys)
            if (key.Y == y && key.X != 1)
                _previous.Remove(key);
    }

    public string Flush((int X, int Y)? cursor = null)
    {
        if (_output.Length == 0 && _cursor == cursor)
            return "";

        if (cursor is { } position)
            _output.Append(CultureInfo.InvariantCulture, $"\e[{position.Y + 1};{position.X + 1}H\e[?25h");
        else if (_cursor is not null)
            _output.Append("\e[?25l");
        _cursor = cursor;
        var frame = $"\e[?2026h{_output}\e[?2026l";
        _output.Clear();
        return frame;
    }
}
