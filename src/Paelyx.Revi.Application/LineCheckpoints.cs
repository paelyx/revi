namespace Paelyx.Revi.Application;

// Keep the previous immutable line too, so crossing back doesn't rescan its prefix.
internal sealed class LineCheckpoints
{
    private string? _line;
    private List<int> _starts = [];
    private string? _previousLine;
    private List<int> _previousStarts = [];

    public int Before(string line, int column)
    {
        if (!ReferenceEquals(line, _line))
        {
            if (!ReferenceEquals(line, _previousLine))
                _previousStarts.Clear();
            (_previousLine, _line) = (_line, line);
            (_previousStarts, _starts) = (_starts, _previousStarts);
        }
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
