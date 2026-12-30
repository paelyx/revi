namespace Paelyx.Revi.Application;

public sealed class TreeNode
{
    private readonly List<TreeNode> _children = [];

    internal TreeNode(ProjectEntry entry, string relativePath, int depth, TreeNode? parent)
    {
        Entry = entry;
        RelativePath = relativePath;
        Depth = depth;
        Parent = parent;
    }

    public ProjectEntry Entry { get; }
    public string RelativePath { get; }
    public int Depth { get; }
    public TreeNode? Parent { get; }
    public TreeNodeState State { get; private set; } = TreeNodeState.Collapsed;
    public bool IsExpanded => State is TreeNodeState.Loading or TreeNodeState.Expanded;
    public bool IsEmpty => State == TreeNodeState.Expanded && _children.Count == 0;
    public ReadError? Error { get; private set; }
    public IReadOnlyList<TreeNode> Children => _children;

    internal int RowIndex { get; set; } = -1;
    internal long? PendingReadId { get; set; }

    internal void MarkLoading(long requestId)
    {
        Error = null;
        State = TreeNodeState.Loading;
        PendingReadId = requestId;
    }

    internal void ApplyChildren(IReadOnlyList<ProjectEntry> entries)
    {
        _children.Clear();
        foreach (var entry in entries)
        {
            var relativePath = Path.Combine(RelativePath, entry.Name);
            _children.Add(new TreeNode(entry, relativePath, Depth + 1, this));
        }

        Error = null;
        State = TreeNodeState.Expanded;
        PendingReadId = null;
    }

    internal void Fail(ReadError error)
    {
        _children.Clear();
        Error = error;
        State = TreeNodeState.Collapsed;
        PendingReadId = null;
    }

    internal void Collapse()
    {
        _children.Clear();
        Error = null;
        State = TreeNodeState.Collapsed;
        PendingReadId = null;
    }
}
