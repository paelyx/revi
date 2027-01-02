namespace Paelyx.Revi.Application;

public sealed class DocumentPreview
{
    private readonly Action _onViewChanged;

    internal DocumentPreview(
        string path,
        string relativePath,
        DocumentTab? sourceTab,
        Action onViewChanged)
    {
        Path = path;
        RelativePath = relativePath;
        SourceTab = sourceTab;
        _onViewChanged = onViewChanged;
    }

    public string Path { get; private set; }
    public string RelativePath { get; private set; }
    private DocumentSnapshot? _snapshot;
    internal DocumentSnapshot? Snapshot => SourceTab?.Snapshot ?? _snapshot;
    public FilePreview? Content => Snapshot?.Content;
    public int FirstLine { get; private set; }

    internal long? PendingReadId { get; private set; }
    internal DocumentTab? SourceTab { get; }

    public bool Scroll(int delta, int rows)
    {
        var last = Math.Max(0, (Content?.Lines.Count ?? 0) - Math.Max(1, rows));
        var line = Math.Clamp(FirstLine + delta, 0, last);
        if (line == FirstLine)
            return false;

        FirstLine = line;
        _onViewChanged();
        return true;
    }

    internal void MarkLoading(long requestId) => PendingReadId = requestId;

    internal void ApplyRead(FilePreview content)
    {
        PendingReadId = null;
        _snapshot = new(Guid.NewGuid(), 1, content);
    }

    internal void UpdatePath(string path, string relativePath)
    {
        Path = path;
        RelativePath = relativePath;
    }
}
