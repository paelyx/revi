namespace Paelyx.Revi.Application;

public sealed class GitSnapshot
{
    private readonly Dictionary<string, char> _markers = new(StringComparer.Ordinal);
    private readonly HashSet<string> _ignored = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (GitGroup Group, int Index)> _locations = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (GitGroup Group, int Index)> _renames = new(StringComparer.Ordinal);
    private readonly Dictionary<GitGroup, List<GitFile>> _groups = [];

    public GitSnapshot(
        string root,
        long generation,
        string? branch,
        string? head,
        IEnumerable<GitChange> changes,
        Func<string, string>? resolvePath = null)
    {
        ArgumentNullException.ThrowIfNull(changes);
        Root = resolvePath is null ? root : resolvePath(root);
        Generation = generation;
        Branch = branch;
        Head = head;

        var entries = new Dictionary<string, GitChange>(StringComparer.Ordinal);
        foreach (var change in changes)
        {
            if (change.WorkTree == '!' && !change.Conflict)
            {
                _ignored.Add(FullPath(change.Path.TrimEnd('/'), resolvePath));
                continue;
            }

            // A staged deletion followed by a new file at the same path yields two records.
            if (entries.TryGetValue(change.Path, out var existing))
            {
                var tracked = change.Group == GitGroup.Unversioned || existing.Conflict ? existing : change;
                entries[change.Path] = tracked.Index == 'D' && (existing.WorkTree == '?' || change.WorkTree == '?')
                    ? tracked with { WorkTree = '?' } : tracked;
            }
            else
                entries.Add(change.Path, change);
        }

        // Count suffixes only as far as needed to disambiguate each name.
        var suffixes = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var path in entries.Keys)
        {
            var name = Path.GetFileName(path);
            suffixes[name] = suffixes.GetValueOrDefault(name) + 1;
        }
        foreach (var path in entries.Keys)
        {
            if (suffixes[Path.GetFileName(path)] == 1)
                continue;
            for (var i = path.LastIndexOf('/'); i >= 0; i = path.LastIndexOf('/', i - 1))
            {
                var suffix = path[(path.LastIndexOf('/', i - 1) + 1)..];
                suffixes[suffix] = suffixes.GetValueOrDefault(suffix) + 1;
            }
        }

        foreach (var change in entries.Values.OrderBy(c => c.Path, StringComparer.Ordinal))
        {
            var path = change.Path;
            var start = path.LastIndexOf('/') + 1;
            while (start > 0 && suffixes[path[start..]] > 1)
                start = path.LastIndexOf('/', start - 2) + 1;
            var label = path[start..];
            if (!_groups.TryGetValue(change.Group, out var files))
                _groups.Add(change.Group, files = []);
            var location = (change.Group, files.Count);
            _locations.Add(path, location);
            if (change.OriginalPath is { } origin)
            {
                label = $"{origin} → {path}";
                _renames[origin] = location;
                Mark(FullPath(origin, resolvePath), change.Marker);
            }

            var fullPath = FullPath(path, resolvePath, resolveLeaf: change.Group != GitGroup.Unversioned);
            files.Add(new(Root, generation, change, fullPath, label));
            Mark(fullPath, change.Marker);
        }
    }

    public string Root { get; }
    public long Generation { get; }
    public string? Branch { get; }
    public string? Head { get; }
    public int Count => _locations.Count;
    public IReadOnlyList<GitFile> Files(GitGroup group) => _groups.TryGetValue(group, out var files) ? files : [];

    internal bool Locate(string path, out (GitGroup Group, int Index) location) =>
        _locations.TryGetValue(path, out location) || _renames.TryGetValue(path, out location);

    internal bool ContainsExactPath(string fullPath) =>
        _markers.ContainsKey(fullPath) || _ignored.Contains(fullPath);

    internal HashSet<string>? CreateCaseInsensitivePaths()
    {
        if (_markers.Count == 0 && _ignored.Count == 0)
            return null;
        var paths = new HashSet<string>(_markers.Count + _ignored.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var key in _markers.Keys)
            paths.Add(key);
        foreach (var key in _ignored)
            paths.Add(key);
        return paths;
    }

    private string FullPath(string path, Func<string, string>? resolvePath, bool resolveLeaf = true)
    {
        var full = Path.Combine(Root, path.Replace('/', Path.DirectorySeparatorChar));
        if (resolvePath is null)
            return full;
        if (resolveLeaf)
            return resolvePath(full);
        if (!path.Contains('/'))
            return full;
        var parent = Path.GetDirectoryName(full)!;
        return Path.Combine(resolvePath(parent), Path.GetFileName(full));
    }

    private void Mark(string path, char marker)
    {
        const string priority = "?DAMTCR!";
        for (string? current = path; current is not null && current != Root; current = Path.GetDirectoryName(current))
        {
            if (_markers.TryGetValue(current, out var old) && priority.IndexOf(old) >= priority.IndexOf(marker))
                break;
            _markers[current] = marker;
        }
    }

    public char Marker(string fullPath)
    {
        if (_markers.TryGetValue(fullPath, out var marker))
            return marker;
        if (_ignored.Count != 0)
        {
            for (string? path = fullPath; path is not null && path != Root; path = Path.GetDirectoryName(path))
                if (_ignored.Contains(path))
                    return 'I';
        }
        return '.';
    }
}
