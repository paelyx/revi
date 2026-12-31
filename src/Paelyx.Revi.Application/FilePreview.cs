using System.Text;

namespace Paelyx.Revi.Application;

public sealed record FilePreview(
    IReadOnlyList<string> Lines,
    ReadError? Error = null,
    string? Version = null,
    bool HasBom = false,
    string NewLine = "\n",
    ReadError? ReadOnlyReason = null)
{
    public const int MaxBytes = 2 * 1024 * 1024;
    public int? Utf8ByteCount { get; init; }

    internal int MeasureBytes()
    {
        if (Utf8ByteCount is { } known)
            return known;
        var bytes = HasBom ? Encoding.UTF8.Preamble.Length : 0;
        for (var i = 0; i < Lines.Count; i++)
            bytes += Encoding.UTF8.GetByteCount(Lines[i]) + Encoding.UTF8.GetByteCount(Ending(i));
        return bytes;
    }

    public bool CanEdit => Version is not null && Error is null && ReadOnlyReason is null && Lines.Count > 0;

    public string Ending(int index) => Lines is ITextLines text
        ? text.Ending(index)
        : index + 1 == Lines.Count ? "" : NewLine;
}
