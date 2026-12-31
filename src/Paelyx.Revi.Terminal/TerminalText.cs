using System.Globalization;
using System.Text;
using Paelyx.Revi.Application;
using Wcwidth;

namespace Paelyx.Revi.Terminal;

internal static class TerminalText
{
    // Both caret placement and clipping can resume at the same grapheme boundary.
    // Keep both sides of a jump so Slice can also repaint the previous match.
    internal sealed class LineMap
    {
        private sealed class Index
        {
            public string? Line { get; set; }
            public List<int> Columns { get; } = [0];
            public List<int> Cells { get; } = [0];
        }

        private Index _current = new();
        private Index _previous = new();

        public int Cell(string text, int column)
        {
            if (column < 4096)
                return TerminalText.Cell(text, column);

            if (!ReferenceEquals(_current.Line, text))
            {
                (_current, _previous) = (_previous, _current);
                if (!ReferenceEquals(_current.Line, text))
                {
                    _current.Line = text;
                    _current.Columns.RemoveRange(1, _current.Columns.Count - 1);
                    _current.Cells.RemoveRange(1, _current.Cells.Count - 1);
                }
            }
            var columns = _current.Columns;
            var positions = _current.Cells;
            if (columns.Count == 1 && IsAsciiPrefix(text, column))
                return column;

            var index = Floor(columns, column);
            var i = columns[index];
            var cells = positions[index];
            while (i < column)
            {
                var element = text.AsSpan(i, StringInfo.GetNextTextElementLength(text.AsSpan(i)));
                cells += ElementWidth(element, cells);
                i += element.Length;
                if (i - columns[^1] >= 256)
                {
                    columns.Add(i);
                    positions.Add(cells);
                }
            }
            return cells;
        }

        public (int Column, int Cell) Start(string text, int offset)
        {
            var map = ReferenceEquals(text, _current.Line) ? _current : _previous;
            if (!ReferenceEquals(text, map.Line) || map.Cells.Count == 1)
                return default;
            var index = Floor(map.Cells, offset);
            return (map.Columns[index], map.Cells[index]);
        }

        private static int Floor(List<int> values, int target)
        {
            var index = values.BinarySearch(target);
            return index < 0 ? ~index - 1 : index;
        }
    }

    // A literal match can end inside a grapheme. Measure the entire last element.
    private static bool IsAsciiPrefix(string text, int column) =>
        !text.AsSpan(0, Math.Min(text.Length, column + 1)).ContainsAnyExceptInRange(' ', '~');

    public static int Cell(string text, int column) => Measure(text, column, int.MaxValue, out _);

    public static int CaretWidth(string text, int column, int cell)
    {
        var rest = text.AsSpan(column);
        return rest.IsEmpty ? 1 : Math.Max(1, ElementWidth(rest[..StringInfo.GetNextTextElementLength(rest)], cell));
    }

    public static int Column(string text, int cell)
    {
        Measure(text, text.Length, cell, out var column);
        return column;
    }

    private static int Measure(string text, int end, int limit, out int column)
    {
        if (IsAsciiPrefix(text, end))
            return column = Math.Min(limit, end);
        column = 0;
        var cells = 0;
        while (column < end && cells < limit)
        {
            var element = text.AsSpan(column, StringInfo.GetNextTextElementLength(text.AsSpan(column)));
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
        int selectFrom = -1, int selectTo = -1, bool editor = false, LineMap? map = null,
        ReadOnlySpan<HighlightSpan> spans = default, string baseColor = TerminalTheme.Text,
        DocumentSearch? search = null, int line = 0)
    {
        clipped = false;
        if (width <= 0)
            return "";

        // Include one more character to catch a combining mark at the right edge.
        var prefix = (int)Math.Min(text.Length, (long)offset + width + 1);
        var ascii = !text.AsSpan(0, prefix).ContainsAnyExceptInRange(' ', '~');
        var (start, columns) = map?.Start(text, offset) ?? default;
        if (offset > 0 && ascii)
            start = columns = Math.Min(offset, text.Length);
        ReadOnlySpan<TextPosition> matches = search is { Count: > 0 } ? search.MatchesOnLine(line, start) : [];
        if (selectFrom < 0 && spans.IsEmpty && matches.IsEmpty && ascii)
        {
            if (offset >= text.Length)
                return "";
            clipped = text.Length - offset > width;
            return clipped ? editor ? text.Substring(offset, width) : string.Concat(text.AsSpan(offset, width - 1), "…") : text[offset..];
        }

        var result = new StringBuilder(Math.Min(width, text.Length));
        var last = 0;
        var background = TerminalTheme.Background;
        var foreground = baseColor;
        var lastForeground = foreground;
        var lastBackground = background;
        var ellipsis = false;
        if (start > 0 && !spans.IsEmpty)
        {
            var low = 0;
            var high = spans.Length;
            while (low < high)
            {
                var mid = (low + high) / 2;
                if (spans[mid].End > start)
                    high = mid;
                else
                    low = mid + 1;
            }
            spans = spans[low..];
        }
        var remaining = text.AsSpan(start);
        while (!remaining.IsEmpty)
        {
            var index = text.Length - remaining.Length;
            var length = ascii ? 1 : StringInfo.GetNextTextElementLength(remaining);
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
                {
                    result.Length = last;
                    foreground = lastForeground;
                    background = lastBackground;
                }
                ellipsis = true;
                break;
            }

            last = result.Length;
            lastForeground = foreground;
            lastBackground = background;
            while (!spans.IsEmpty && index >= spans[0].End)
                spans = spans[1..];
            var color = !spans.IsEmpty && index >= spans[0].Start ? TerminalTheme.Foreground(spans[0].Kind) : baseColor;
            if (foreground != color)
                result.Append(color);
            foreground = color;
            var fill = index >= selectFrom && index < selectTo ? TerminalTheme.Selection : TerminalTheme.Background;
            while (!matches.IsEmpty && matches[0].Column + search!.Query.Length <= index)
                matches = matches[1..];
            if (!matches.IsEmpty && matches[0].Column < index + length)
            {
                var active = search!.Current;
                fill = active is { } hit && hit.Line == line && hit.Column < index + length && hit.Column + search.Query.Length > index
                    ? TerminalTheme.CurrentMatch : TerminalTheme.Match;
            }
            if (fill != background)
                result.Append(fill);
            background = fill;
            result.Append(element);
        }
        if (foreground != baseColor)
            result.Append(baseColor);
        if (!clipped && selectTo > text.Length && columns - offset < width && columns >= offset)
        {
            result.Append(TerminalTheme.Selection).Append(' ');
            background = TerminalTheme.Selection;
        }
        if (background != TerminalTheme.Background)
            result.Append(TerminalTheme.Background);
        return ellipsis ? result.Append('…').ToString() : result.ToString();
    }
}
