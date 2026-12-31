using System.Globalization;
using System.Text;

namespace Paelyx.Revi.Application;

internal static class WordNavigation
{
    public static TextPosition Step(IReadOnlyList<string> lines, TextPosition caret, bool forward)
    {
        var index = caret.Line;
        while (true)
        {
            var line = lines[index];
            var start = forward && index == caret.Line ? caret.Column : 0;
            var end = !forward && index == caret.Line ? caret.Column : line.Length;
            if (FindBoundary(line, start, end, forward) is { } column)
                return new(index, column);

            var next = index + (forward ? 1 : -1);
            if (next < 0 || next >= lines.Count)
                return new(index, forward ? line.Length : 0);
            index = next;
        }
    }

    // Scan graphemes in text order even when moving left. Keep the last token's start
    // instead of repeatedly walking the line to find the previous grapheme.
    private static int? FindBoundary(string line, int start, int end, bool forward)
    {
        int? lastStart = null;
        var i = start;
        while (i < end)
        {
            var token = i;
            i += StringInfo.GetNextTextElementLength(line.AsSpan(i));
            if (char.IsWhiteSpace(line[token]))
                continue;

            if (IsWordCharacter(line, token))
                while (i < end && IsWordCharacter(line, i))
                    i += StringInfo.GetNextTextElementLength(line.AsSpan(i));

            if (forward)
                return i;
            lastStart = token;
        }
        return lastStart;
    }

    private static bool IsWordCharacter(string line, int index) =>
        line[index] == '_' || Rune.TryGetRuneAt(line, index, out var rune) && Rune.IsLetterOrDigit(rune);
}
