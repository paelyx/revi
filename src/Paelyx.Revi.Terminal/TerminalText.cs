using System.Globalization;
using System.Text;
using Wcwidth;

namespace Paelyx.Revi.Terminal;

internal static class TerminalText
{
    // Both caret placement and clipping can resume at the same grapheme boundary.
    // Only the active long line needs an index, and only up to the furthest visit.
    internal sealed class LineMap
    {
        private readonly List<int> _columns = [0];
        private readonly List<int> _cells = [0];
        private string? _line;

        public int Cell(string text, int column)
        {
            if (!ReferenceEquals(_line, text))
            {
                _line = text;
                _columns.RemoveRange(1, _columns.Count - 1);
                _cells.RemoveRange(1, _cells.Count - 1);
            }
            if (column < 4096)
                return TerminalText.Cell(text, column);
            if (_columns.Count == 1 && !text.AsSpan(0, column).ContainsAnyExceptInRange(' ', '~'))
                return column;

            var index = Floor(_columns, column);
            var i = _columns[index];
            var cells = _cells[index];
            while (i < column)
            {
                var element = text.AsSpan(i, StringInfo.GetNextTextElementLength(text.AsSpan(i)));
                cells += ElementWidth(element, cells);
                i += element.Length;
                if (i - _columns[^1] >= 256)
                {
                    _columns.Add(i);
                    _cells.Add(cells);
                }
            }
            return cells;
        }

        public (int Column, int Cell) Start(string text, int offset)
        {
            if (!ReferenceEquals(text, _line) || _cells.Count == 1)
                return default;
            var index = Floor(_cells, offset);
            return (_columns[index], _cells[index]);
        }

        private static int Floor(List<int> values, int target)
        {
            var index = values.BinarySearch(target);
            return index < 0 ? ~index - 1 : index;
        }
    }

    public static int Cell(string text, int column) => Measure(text.AsSpan(0, column), int.MaxValue, out _);

    public static int CaretWidth(string text, int column, int cell)
    {
        var rest = text.AsSpan(column);
        return rest.IsEmpty ? 1 : Math.Max(1, ElementWidth(rest[..StringInfo.GetNextTextElementLength(rest)], cell));
    }

    public static int Column(string text, int cell)
    {
        Measure(text, cell, out var column);
        return column;
    }

    private static int Measure(ReadOnlySpan<char> text, int limit, out int column)
    {
        if (!text.ContainsAnyExceptInRange(' ', '~'))
            return column = Math.Min(limit, text.Length);
        column = 0;
        var cells = 0;
        while (column < text.Length && cells < limit)
        {
            var element = text.Slice(column, StringInfo.GetNextTextElementLength(text[column..]));
            var size = ElementWidth(element, cells);
            if (cells + size > limit)
                break;
            column += element.Length;
            cells += size;
        }
        return cells;
    }

    private static int ElementWidth(ReadOnlySpan<char> element, int cells) =>
        element[0] == '\t' ? 4 - cells % 4 : char.IsControl(element[0]) ? 1 : Width(element);

    private static int Width(ReadOnlySpan<char> element) =>
        element.Length == 1 && element[0] is >= ' ' and <= '~' ? 1 : UnicodeCalculator.GetWidth(element);

    public static string Clip(string text, int width) => Slice(text, width, 0, out _);

    public static string ClipPath(string path, int width)
    {
        var cells = Cell(path, path.Length);
        return cells <= width ? path : "…" + Slice(path, width - 1, cells - width + 1, out _);
    }

    public static string Slice(string text, int width, int offset, out bool clipped,
        int selectFrom = -1, int selectTo = -1, bool editor = false, LineMap? map = null)
    {
        clipped = false;
        if (width <= 0)
            return "";

        // Include one more character to catch a combining mark at the right edge.
        var prefix = (int)Math.Min(text.Length, (long)offset + width + 1);
        if (selectFrom < 0 && !text.AsSpan(0, prefix).ContainsAnyExceptInRange(' ', '~'))
        {
            if (offset >= text.Length)
                return "";
            clipped = text.Length - offset > width;
            return clipped ? editor ? text.Substring(offset, width) : string.Concat(text.AsSpan(offset, width - 1), "…") : text[offset..];
        }

        var result = new StringBuilder(Math.Min(width, text.Length));
        var (start, columns) = map?.Start(text, offset) ?? default;
        if (selectFrom >= 0 && offset > 0 && !text.AsSpan(0, prefix).ContainsAnyExceptInRange(' ', '~'))
            start = columns = Math.Min(offset, text.Length);
        var last = 0;
        var highlighted = false;
        var remaining = text.AsSpan(start);
        while (!remaining.IsEmpty)
        {
            var index = text.Length - remaining.Length;
            var length = StringInfo.GetNextTextElementLength(remaining);
            var element = remaining[..length];
            remaining = remaining[length..];
            if (element[0] == '\t')
                element = "    ".AsSpan(columns % 4);
            else if (char.IsControl(element[0]))
                element = "�";

            var size = Width(element);
            columns += size;
            if (columns <= offset)
                continue;
            if (columns - size < offset)
                element = new string(' ', columns - offset);
            if (columns - offset > width)
            {
                clipped = true;
                if (editor)
                    break;
                if (columns - size - offset == width)
                    result.Length = last;
                return result.Append('…').ToString();
            }

            last = result.Length;
            var selected = index >= selectFrom && index < selectTo;
            if (selected != highlighted)
                result.Append(selected ? TerminalTheme.Selection : TerminalTheme.Background);
            highlighted = selected;
            result.Append(element);
        }
        if (!clipped && selectTo > text.Length && columns - offset < width && columns >= offset)
        {
            result.Append(TerminalTheme.Selection).Append(' ');
            highlighted = true;
        }
        if (highlighted)
            result.Append(TerminalTheme.Background);
        return result.ToString();
    }
}
