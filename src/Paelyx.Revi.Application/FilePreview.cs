namespace Paelyx.Revi.Application;

public sealed record FilePreview(
    IReadOnlyList<string> Lines,
    ReadError? Error = null,
    string? Version = null,
    bool HasBom = false,
    string NewLine = "\n",
    ReadError? ReadOnlyReason = null)
{
    public bool CanEdit => Version is not null && Error is null && ReadOnlyReason is null && Lines.Count > 0;

    public string Ending(int index) => Lines is ITextLines text
        ? text.Ending(index)
        : index + 1 == Lines.Count ? "" : NewLine;
}
