using System.Collections;
using System.Text;

namespace Paelyx.Revi.FileSystem;

// Keep the validated snapshot and decode only lines requested by the viewport.
internal sealed class Utf8Lines : IReadOnlyList<string>
{
    private readonly ReadOnlyMemory<byte> _data;
    private readonly List<int> _starts;

    private Utf8Lines(ReadOnlyMemory<byte> data, List<int> starts)
    {
        _data = data;
        _starts = starts;
    }

    public static Utf8Lines? TryCreate(ReadOnlyMemory<byte> data, CancellationToken token)
    {
        var bytes = data.Span;
        var starts = new List<int>(bytes.Count((byte)'\n') + 1);
        var start = 0;
        while (start < bytes.Length)
        {
            token.ThrowIfCancellationRequested();
            starts.Add(start);
            var end = bytes[start..].IndexOfAny((byte)'\r', (byte)'\n');
            // Bound the decoding work per visible line on the UI thread.
            if ((end < 0 ? bytes.Length - start : end) > 4096)
                return null;
            if (end < 0)
                break;
            start += end + 1;
            if (bytes[start - 1] == '\r' && start < bytes.Length && bytes[start] == '\n')
                start++;
        }
        return new(data, starts);
    }

    public int Count => _starts.Count;

    public string this[int index]
    {
        get
        {
            var start = _starts[index];
            var end = index + 1 < Count ? _starts[index + 1] : _data.Length;
            return Encoding.UTF8.GetString(_data.Span[start..end].TrimEnd("\r\n"u8));
        }
    }

    public IEnumerator<string> GetEnumerator()
    {
        for (var i = 0; i < Count; i++)
            yield return this[i];
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
