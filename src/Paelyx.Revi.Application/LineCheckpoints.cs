namespace Paelyx.Revi.Application;

// Each index tracks one kind of boundary (words or graphemes) in one immutable line.
internal sealed class LineCheckpoints
{
    private string? _line;
    private readonly List<int> _starts = [];

    public int Before(string line, int column)
    {
        if (!ReferenceEquals(line, _line))
        {
            _line = line;
            _starts.Clear();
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
