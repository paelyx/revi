namespace Paelyx.Revi.Application;

// Reserve at most one document's worth of long lines, regardless of visit order.
// At one checkpoint per 256 UTF-16 units this bounds both the lists and their keys.
internal sealed class LineCheckpoints
{
    private readonly Dictionary<string, List<int>> _lines = new(ReferenceEqualityComparer.Instance);
    private int _indexedLength;
    private List<int> _starts = [];

    public int Before(string line, int column)
    {
        if (!_lines.TryGetValue(line, out var starts))
        {
            if (line.Length > FilePreview.MaxBytes - _indexedLength)
            {
                _lines.Clear();
                _indexedLength = 0;
            }
            starts = [];
            _lines.Add(line, starts);
            _indexedLength += line.Length;
        }
        _starts = starts;
        var index = _starts.BinarySearch(column);
        var before = index < 0 ? ~index : index;
        return before > 0 ? _starts[before - 1] : 0;
    }

    public void Record(int start)
    {
        if (_starts.Count == 0 || start - _starts[^1] >= 256)
            _starts.Add(start);
    }
}
