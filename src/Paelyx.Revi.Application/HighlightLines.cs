using System.Collections.Immutable;

namespace Paelyx.Revi.Application;

public sealed record HighlightLines(int FirstLine, ImmutableArray<ImmutableArray<HighlightSpan>> Lines)
{
    public ImmutableArray<HighlightSpan> this[int line] =>
        (uint)(line - FirstLine) < (uint)Lines.Length ? Lines[line - FirstLine] : [];
}
