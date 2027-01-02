namespace Paelyx.Revi.Application;

public sealed class GitChanges
{
    private static readonly GitGroup[] Groups = Enum.GetValues<GitGroup>();
    private readonly HashSet<GitGroup> _collapsed = [];

    public GitState State { get; private set; } = GitState.Loading;
    public GitSnapshot? Snapshot { get; private set; }
    public bool IsStale => State == GitState.Failed && Snapshot is not null;
    public bool IsRefreshing { get; private set; }
    public int SelectedIndex { get; private set; } = -1;
    public int RowCount { get; private set; }
    public GitFile? Selected => SelectedIndex < 0 ? null : Row(SelectedIndex).File;
    public bool Expanded(GitGroup group) => !_collapsed.Contains(group);

    public (GitGroup Group, GitFile? File) Row(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        foreach (var group in Groups)
        {
            var files = Snapshot?.Files(group);
            if (files is not { Count: > 0 })
                continue;
            if (index-- == 0)
                return (group, null);
            if (!Expanded(group))
                continue;
            if (index < files.Count)
                return (group, files[index]);
            index -= files.Count;
        }
        throw new ArgumentOutOfRangeException(nameof(index));
    }

    internal void Apply(GitStatus status, bool refreshing = false, bool resetOnFailure = false)
    {
        State = status.State;
        IsRefreshing = refreshing && status.Snapshot is not null;
        if (State == GitState.Failed)
        {
            if (Snapshot is not null && (resetOnFailure || (status.Root is { } root && Snapshot.Root != root)))
            {
                Snapshot = null;
                SelectedIndex = -1;
                RowCount = 0;
                _collapsed.Clear();
            }
            return;
        }

        var selection = SelectedIndex < 0 ? default : Row(SelectedIndex);
        if (Snapshot?.Root != status.Snapshot?.Root)
        {
            SelectedIndex = -1;
            _collapsed.Clear();
        }
        Snapshot = status.Snapshot;
        Rebuild(selection.Group, selection.File?.Change.Path);
    }

    private void Rebuild(GitGroup group, string? path)
    {
        RowCount = 0;
        if (Snapshot is null || Snapshot.Count == 0)
        {
            SelectedIndex = -1;
            return;
        }

        var target = -1;
        var offset = -1;
        var found = path is null;
        if (path is not null && Snapshot.Locate(path, out var location))
        {
            (group, offset) = location;
            found = true;
        }

        foreach (var key in Groups)
        {
            var count = Snapshot.Files(key).Count;
            if (count == 0)
                continue;
            if (SelectedIndex < 0 && target < 0 && Expanded(key))
                target = RowCount + 1;
            else if (SelectedIndex >= 0 && found && key == group)
                target = RowCount + (Expanded(key) ? offset + 1 : 0);
            RowCount += 1 + (Expanded(key) ? count : 0);
        }
        SelectedIndex = target >= 0 ? target : Math.Clamp(SelectedIndex, 0, RowCount - 1);
    }

    internal bool Move(int delta)
    {
        if (RowCount == 0)
            return false;
        var next = Math.Clamp(SelectedIndex + delta, 0, RowCount - 1);
        if (next == SelectedIndex)
            return false;
        SelectedIndex = next;
        return true;
    }

    internal bool Navigate(bool right)
    {
        if (SelectedIndex < 0)
            return false;
        var (group, file) = Row(SelectedIndex);
        if (file is not null)
        {
            if (right)
                return false;
        }
        else if (right)
        {
            if (!_collapsed.Remove(group))
                return Move(1);
        }
        else if (!_collapsed.Add(group))
            return false;
        Rebuild(group, null);
        return true;
    }
}
