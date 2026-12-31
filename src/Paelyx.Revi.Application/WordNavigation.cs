using System.Globalization;
using System.Text;

namespace Paelyx.Revi.Application;

internal sealed class WordNavigation
{
    private string? _line;
    private readonly List<int> _starts = [];

    public TextPosition Step(IReadOnlyList<string> lines, TextPosition caret, bool forward)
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

    // Keep sparse token starts for the last long line. A reverse step must start
    // strictly before the caret, even when it lands exactly on a checkpoint.
    private int? FindBoundary(string line, int start, int end, bool forward)
    {
        var indexStarts = !forward && end > 4096;
        if (indexStarts)
        {
            if (!ReferenceEquals(line, _line))
            {
                _line = line;
                _starts.Clear();
            }
            var index = _starts.BinarySearch(end);
            var before = index < 0 ? ~index : index;
            if (before > 0)
                start = _starts[before - 1];
        }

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
            if (indexStarts && (_starts.Count == 0 || token - _starts[^1] >= 256))
                _starts.Add(token);
            lastStart = token;
        }
        return lastStart;
    }

    private static bool IsWordCharacter(string line, int index)
    {
        if (char.IsAsciiDigit(line[index]))
        {
            var suffix = line.AsSpan(index + 1);
            return !suffix.StartsWith("\u20E3", StringComparison.Ordinal)
                && !suffix.StartsWith("\uFE0F\u20E3", StringComparison.Ordinal);
        }
        return line[index] == '_' || Rune.TryGetRuneAt(line, index, out var rune) && Rune.IsLetterOrDigit(rune);
    }
}
