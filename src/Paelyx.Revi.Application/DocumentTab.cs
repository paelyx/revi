namespace Paelyx.Revi.Application;

public sealed partial class DocumentTab
{
    private readonly Action _onViewChanged;

    internal DocumentTab(
        string name,
        string path,
        string relativePath,
        Action onViewChanged)
    {
        Name = name;
        Path = path;
        RelativePath = relativePath;
        _onViewChanged = onViewChanged;
    }

    public string Name { get; }
    public string Path { get; }
    public string RelativePath { get; }
    public FilePreview? Content { get; private set; }
    public TextPosition Caret { get; internal set; }
    public TextSelection? Selection { get; internal set; }
    public int FirstLine { get; private set; }
    public int FirstColumn { get; private set; }

    internal long? PendingReadId { get; private set; }

    public bool Scroll(int delta, int rows)
    {
        var last = Math.Max(0, (Content?.Lines.Count ?? 0) - Math.Max(1, rows));
        var line = Math.Clamp(FirstLine + delta, 0, last);
        if (line == FirstLine)
            return false;

        FirstLine = line;
        FirstColumn = 0;
        _onViewChanged();
        return true;
    }

    public bool ScrollHorizontally(int columns)
    {
        var next = Math.Max(0, FirstColumn + columns);
        if (next == FirstColumn)
            return false;

        FirstColumn = next;
        _onViewChanged();
        return true;
    }

    internal void MarkLoading(long requestId) => PendingReadId = requestId;

    internal void ApplyRead(FilePreview content)
    {
        Content = content;
        DiskVersion = content.Version;
        Revision = SavedRevision = ++_nextRevision;
        _undo = _redo = null;
        Caret = default;
        FirstLine = FirstColumn = 0;
        PreferredColumn = null;
        Selection = null;
        SaveError = null;
        SaveDue = null;
        PendingReadId = null;
    }

    internal void ClearPendingRead() => PendingReadId = null;
}
