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

    public string Name { get; private set; }
    public string Path { get; private set; }
    public string RelativePath { get; private set; }
    public FilePreview? Content { get; private set; }
    internal Guid DocumentId { get; private set; } = Guid.NewGuid();
    internal DocumentSnapshot? Snapshot => Content is null ? null : new(DocumentId, Revision, Content);
    public TextPosition Caret { get; internal set; }
    public TextSelection? Selection { get; internal set; }
    public int FirstLine { get; private set; }
    public int FirstColumn { get; private set; }

    internal long? PendingReadId { get; private set; }

    internal readonly record struct View(TextPosition Caret, TextSelection? Selection, int? PreferredColumn,
        int FirstLine, int FirstColumn);

    internal View CaptureView() => new(Caret, Selection, PreferredColumn, FirstLine, FirstColumn);

    internal void RestoreView(View view) =>
        (Caret, Selection, PreferredColumn, FirstLine, FirstColumn) = view;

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

    internal void MarkLoading(long requestId) => PendingReadId = requestId;

    internal void ApplyRead(FilePreview content, Guid? documentId = null)
    {
        if (documentId is { } id)
            DocumentId = id;
        Content = content;
        DiskVersion = content.Version;
        Revision = SavedRevision = ++_nextRevision;
        _undo = _redo = null;
        LastChange = default;
        _graphemes = null;
        EditTooLarge = false;
        Caret = default;
        FirstLine = FirstColumn = 0;
        PreferredColumn = null;
        Selection = null;
        SaveError = null;
        SaveDue = null;
        PendingReadId = null;
    }

    internal void ClearPendingRead() => PendingReadId = null;

    internal void UpdatePath(string name, string path, string relativePath)
    {
        Name = name;
        Path = path;
        RelativePath = relativePath;
    }
}
