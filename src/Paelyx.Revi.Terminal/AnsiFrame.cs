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

    public void Write(int x, int y, int width, string content)
    {
        _previous.TryGetValue((x, y), out var old);
        if ((old ?? "") == content)
            return;

        _previous[(x, y)] = content;
        _output.Append(CultureInfo.InvariantCulture, $"\e[{y + 1};{x + 1}H");
        if (!string.IsNullOrEmpty(old))
            _output.Append(CultureInfo.InvariantCulture, $"\e[{width}X");
        _output.Append(content);
    }

    public string Flush()
    {
        if (_output.Length == 0)
            return "";

        var frame = $"\e[?2026h{_output}\e[?2026l";
        _output.Clear();
        return frame;
    }
}
