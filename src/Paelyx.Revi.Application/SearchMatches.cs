using System.Runtime.InteropServices;

namespace Paelyx.Revi.Application;

// Positions are sorted by line and UTF-16 offset. Every match has the same length.
internal sealed class SearchMatches
{
    private readonly List<TextPosition> _starts = [];

    public int Count => _starts.Count;
    public TextPosition this[int index] => _starts[index];

    public static SearchMatches Find(DocumentSnapshot snapshot, string query, CancellationToken token)
    {
        var result = new SearchMatches();
        if (query.Length == 0)
            return result;

        var lines = snapshot.Content.Lines;
        for (var line = 0; line < lines.Count; line++)
        {
            token.ThrowIfCancellationRequested();
            var text = lines[line].AsSpan();
            var start = 0;
            while (start <= text.Length - query.Length)
            {
                // Bound the number of candidate starts between cancellation checks.
                // Include the tail of a match crossing the block boundary.
                token.ThrowIfCancellationRequested();
                var end = Math.Min(text.Length, start + 4096 + query.Length - 1);
                var offset = text[start..end].IndexOf(query, StringComparison.OrdinalIgnoreCase);
                if (offset < 0)
                {
                    start += 4096;
                    continue;
                }

                start += offset;
                result._starts.Add(new(line, start));
                start += query.Length;
            }
        }
        return result;
    }

    public int LowerBound(TextPosition position)
    {
        var low = 0;
        var high = Count;
        while (low < high)
        {
            var mid = (low + high) / 2;
            var item = _starts[mid];
            if (item.Line < position.Line || (item.Line == position.Line && item.Column < position.Column))
                low = mid + 1;
            else
                high = mid;
        }
        return low;
    }

    public ReadOnlySpan<TextPosition> OnLine(int line, int firstColumn)
    {
        var start = LowerBound(new(line, firstColumn));
        if (start == Count || _starts[start].Line != line)
            return [];
        return CollectionsMarshal.AsSpan(_starts)[start..LowerBound(new(line + 1, 0))];
    }
}
