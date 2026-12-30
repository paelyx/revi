namespace Paelyx.Revi.Application;

public sealed class DocumentTab
{
    private readonly Action<DocumentTab> _onBufferChanged;
    private readonly Action _onViewChanged;

    internal DocumentTab(
        string name,
        string path,
        string relativePath,
        Action<DocumentTab> onBufferChanged,
        Action onViewChanged)
    {
        Name = name;
        Path = path;
        RelativePath = relativePath;
        _onBufferChanged = onBufferChanged;
        _onViewChanged = onViewChanged;
    }

    public string Name { get; }
    public string Path { get; }
    public string RelativePath { get; }
    public FilePreview? Content { get; private set; }
    public bool IsModified { get; private set; }
    public bool IsLoading => PendingReadId is not null;
    public TextPosition Caret { get; private set; }
    public TextSelection? Selection { get; private set; }
    public int FirstLine { get; private set; }
    public int FirstColumn { get; private set; }

    internal long? PendingReadId { get; private set; }

    public void SetBuffer(IReadOnlyList<string> lines, bool isModified = true)
    {
        ArgumentNullException.ThrowIfNull(lines);
        Content = new FilePreview(lines);
        IsModified = isModified;
        PendingReadId = null;
        _onBufferChanged(this);
    }

    public void SetCaret(TextPosition caret)
    {
        if (Caret == caret)
            return;

        Caret = caret;
        _onViewChanged();
    }

    public void SetSelection(TextSelection? selection)
    {
        if (Selection == selection)
            return;

        Selection = selection;
        _onViewChanged();
    }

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
    }

    internal void ClearPendingRead() => PendingReadId = null;
}
