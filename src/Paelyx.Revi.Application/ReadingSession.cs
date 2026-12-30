namespace Paelyx.Revi.Application;

public sealed class ReadingSession : IDisposable
{
    private readonly IProjectReader _reader;
    private CancellationTokenSource _cancellation = new();
    private Task<DirectoryListing>? _directory;
    private Task<FilePreview>? _preview;

    public ReadingSession(string startPath, IProjectReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        _reader = reader;
        Root = startPath;
        _directory = reader.ReadDirectoryAsync(startPath, _cancellation.Token);
    }

    public string Root { get; private set; }
    public bool IsLoadingDirectory => _directory is not null;
    public Task? PendingRead => (Task?)_directory ?? _preview;
    public ReadError? DirectoryError { get; private set; }
    public IReadOnlyList<ProjectEntry> Entries { get; private set; } = [];
    public int SelectedIndex { get; private set; } = -1;
    public ProjectEntry? Selected => SelectedIndex < 0 ? null : Entries[SelectedIndex];
    public FilePreview? Preview { get; private set; }
    public int FirstLine { get; private set; }
    public int FirstColumn { get; private set; }

    // Only the UI thread updates the session. Replacing the pending task also
    // discards late results when a file is selected again (A -> B -> A).
    public bool UpdateReads()
    {
        var changed = false;
        if (_directory is { IsCompleted: true })
        {
            var listing = _directory.GetAwaiter().GetResult();
            _directory = null;
            Root = listing.Root;
            Entries = listing.Entries;
            DirectoryError = listing.Error;
            var index = FindInitialFile(listing.RequestedFile);
            if (index >= 0)
                Select(index);
            else if (listing.RequestedFile is not null)
                DirectoryError = ReadError.NotFound;
            changed = true;
        }

        // A burst of movement between frames needs only the final file.
        if (_preview is null && Preview is null && Selected is { } file)
            _preview = _reader.ReadFileAsync(file.Path, _cancellation.Token);

        if (_preview is { IsCompleted: true })
        {
            Preview = _preview.GetAwaiter().GetResult();
            _preview = null;
            changed = true;
        }

        return changed;
    }

    public bool MoveFile(int direction)
    {
        if (SelectedIndex < 0)
            return false;

        var index = SelectedIndex + Math.Sign(direction);
        if (index < 0 || index >= Entries.Count || index == SelectedIndex || Entries[index].IsDirectory)
            return false;

        Select(index);
        return true;
    }

    public void Scroll(int delta, int rows)
    {
        var last = Math.Max(0, (Preview?.Lines.Count ?? 0) - rows);
        var line = Math.Clamp(FirstLine + delta, 0, last);
        if (line != FirstLine)
            FirstColumn = 0;
        FirstLine = line;
    }

    public void ScrollHorizontally(int columns) => FirstColumn = Math.Max(0, FirstColumn + columns);

    private int FindInitialFile(string? requested)
    {
        var target = requested ?? "README.md";
        var first = -1;
        var ignoreCase = -1;
        for (var i = 0; i < Entries.Count; i++)
        {
            var entry = Entries[i];
            if (entry.IsDirectory)
                continue;
            if (entry.Name.Equals(target, StringComparison.Ordinal))
                return i;
            if (ignoreCase < 0 && entry.Name.Equals(target, StringComparison.OrdinalIgnoreCase))
                ignoreCase = i;
            if (first < 0)
                first = i;
        }
        return ignoreCase >= 0 ? ignoreCase : requested is null ? first : -1;
    }

    private void Select(int index)
    {
        if (_preview is not null)
        {
            _cancellation.Cancel();
            _cancellation.Dispose();
            _cancellation = new();
            _preview = null;
        }

        SelectedIndex = index;
        FirstLine = 0;
        FirstColumn = 0;
        Preview = null;
    }

    public void Dispose()
    {
        _cancellation.Cancel();
        _cancellation.Dispose();
    }
}
