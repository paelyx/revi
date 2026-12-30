using System.Globalization;
using System.Text;
using Wcwidth;

namespace Paelyx.Revi.Terminal;

internal static class TerminalText
{
    public static int Cell(string text, int column) => Measure(text.AsSpan(0, column), int.MaxValue, out _);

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
            var size = element[0] == '\t' ? 4 - cells % 4 : char.IsControl(element[0]) ? 1 : Width(element);
            if (cells + size > limit)
                break;
            column += element.Length;
            cells += size;
        }
        return cells;
    }

    private static int Width(ReadOnlySpan<char> element) =>
        element.Length == 1 && element[0] is >= ' ' and <= '~' ? 1 : UnicodeCalculator.GetWidth(element);

    public static string Clip(string text, int width) => Slice(text, width, 0, out _);

    public static string Slice(string text, int width, int offset, out bool clipped,
        int selectFrom = -1, int selectTo = -1, bool editor = false)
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
        var columns = 0;
        var last = 0;
        var highlighted = false;
        var remaining = text.AsSpan();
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
