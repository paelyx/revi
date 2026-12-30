namespace Paelyx.Revi.Application;

public sealed class DocumentPreview
{
    private readonly Action _onViewChanged;

    internal DocumentPreview(
        string name,
        string path,
        string relativePath,
        FilePreview? content,
        DocumentTab? sourceTab,
        Action onViewChanged)
    {
        Name = name;
        Path = path;
        RelativePath = relativePath;
        Content = content;
        SourceTab = sourceTab;
        _onViewChanged = onViewChanged;
    }

    public string Name { get; }
    public string Path { get; }
    public string RelativePath { get; }
    public FilePreview? Content { get; private set; }
    public bool IsLoading => Content is null;
    public int FirstLine { get; private set; }
    public int FirstColumn { get; private set; }

    internal long? PendingReadId { get; private set; }
    internal DocumentTab? SourceTab { get; private set; }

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
        PendingReadId = null;
        SourceTab = null;
    }
}
