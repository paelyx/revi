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

        if (!text.AsSpan().ContainsAnyExceptInRange(' ', '~'))
        {
            if (offset >= text.Length)
                return "";
            clipped = text.Length - offset > width;
            return clipped ? string.Concat(text.AsSpan(offset, width - 1), "…") : text[offset..];
        }

        var result = new StringBuilder();
        var columns = 0;
        var last = 0;
        var elements = StringInfo.GetTextElementEnumerator(text);
        while (elements.MoveNext())
        {
            var element = elements.GetTextElement();
            if (element == "\t")
                element = new string(' ', 4 - columns % 4);
            else if (char.IsControl(element[0]))
                element = "�";

            var size = UnicodeCalculator.GetWidth(element);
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
