namespace Paelyx.Revi.Application;

public sealed record GitChange(string Path, char Index, char WorkTree, string? OriginalPath = null, bool Conflict = false)
{
    public GitGroup Group => Conflict ? GitGroup.Conflicts :
        Index == '.' && WorkTree == '?' ? GitGroup.Unversioned : GitGroup.Changes;

    public char Marker => Conflict ? '!' : Index is 'R' or 'C' || WorkTree == '.' ? Index : WorkTree;
}
