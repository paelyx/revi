using System.Globalization;
using System.Text;
using Wcwidth;

namespace Paelyx.Revi.Terminal;

internal static class TerminalText
{
    public static string Clip(string text, int width) => Slice(text, width, 0, out _);

    public static string Slice(string text, int width, int offset, out bool clipped)
    {
        clipped = false;
        if (width <= 0)
            return "";

        // Include one more character to catch a combining mark at the right edge.
        var prefix = (int)Math.Min(text.Length, (long)offset + width + 1);
        if (!text.AsSpan(0, prefix).ContainsAnyExceptInRange(' ', '~'))
        {
            if (offset >= text.Length)
                return "";
            clipped = text.Length - offset > width;
            return clipped ? string.Concat(text.AsSpan(offset, width - 1), "…") : text[offset..];
        }

        var result = new StringBuilder(Math.Min(width, text.Length));
        var columns = 0;
        var last = 0;
        var remaining = text.AsSpan();
        while (!remaining.IsEmpty)
        {
            var length = StringInfo.GetNextTextElementLength(remaining);
            var element = remaining[..length];
            remaining = remaining[length..];
            if (element[0] == '\t')
                element = "    ".AsSpan(columns % 4);
            else if (char.IsControl(element[0]))
                element = "�";

            var size = element.Length == 1 && element[0] is >= ' ' and <= '~' ? 1 : UnicodeCalculator.GetWidth(element);
            columns += size;
            if (columns <= offset)
                continue;
            if (columns - size < offset)
                element = new string(' ', columns - offset);
            if (columns - offset > width)
            {
                clipped = true;
                if (columns - size - offset == width)
                    result.Length = last;
                return result.Append('…').ToString();
            }

            last = result.Length;
            result.Append(element);
        }
        return result.ToString();
    }
}
