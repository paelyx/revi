using System.Collections;
using System.Text;
using Paelyx.Revi.Application;

namespace Paelyx.Revi.FileSystem;

// The last line has no terminator, even when it is an empty line at EOF.
internal sealed class Utf8Lines : ITextLines
{
    private readonly ReadOnlyMemory<byte> _data;
    private readonly List<int> _starts;
    private readonly Dictionary<int, string>? _longLines;

    public Utf8Lines(ReadOnlyMemory<byte> data, CancellationToken token)
    {
        _data = data;
        var bytes = data.Span;
        _starts = new(bytes.Count((byte)'\n') + 1);
        Span<int> counts = stackalloc int[3];
        Span<int> first = stackalloc int[3];
        counts.Clear();
        var preferred = 0;
        var start = 0;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            _starts.Add(start);
            var length = bytes[start..].IndexOfAny((byte)'\r', (byte)'\n');
            var end = length < 0 ? bytes.Length : start + length;
            if (end - start > 4096)
                (_longLines ??= []).Add(_starts.Count - 1, Encoding.UTF8.GetString(bytes[start..end]));
            if (length < 0)
                break;

            var kind = bytes[end] == '\n' ? 0 : end + 1 < bytes.Length && bytes[end + 1] == '\n' ? 1 : 2;
            if (++counts[kind] == 1)
                first[kind] = end;
            if (counts[kind] > counts[preferred] || (counts[kind] == counts[preferred] && first[kind] < first[preferred]))
                preferred = kind;
            start = end + (kind == 1 ? 2 : 1);
        }
        NewLine = preferred switch { 1 => "\r\n", 2 => "\r", _ => "\n" };
    }

    public string NewLine { get; }
    public int Count => _starts.Count;

    public string Ending(int index)
    {
        if (index + 1 == Count)
            return "";
        var end = _starts[index + 1];
        var bytes = _data.Span;
        return bytes[end - 1] == '\r' ? "\r" : end >= 2 && bytes[end - 2] == '\r' ? "\r\n" : "\n";
    }

    public string this[int index]
    {
        get
        {
            if (_longLines?.TryGetValue(index, out var line) == true)
                return line;
            var end = index + 1 < Count ? _starts[index + 1] : _data.Length;
            return Encoding.UTF8.GetString(_data.Span[_starts[index]..end].TrimEnd("\r\n"u8));
        }
    }

    public IEnumerator<string> GetEnumerator()
    {
        for (var i = 0; i < Count; i++)
            yield return this[i];
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
