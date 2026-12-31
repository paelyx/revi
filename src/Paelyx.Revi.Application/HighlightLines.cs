using System.Collections.Immutable;

namespace Paelyx.Revi.Application;

public sealed record HighlightLines(int FirstLine, ImmutableArray<ImmutableArray<HighlightSpan>> Lines)
{
    internal HighlightLines? EditComment(DocumentChange change)
    {
        var line = change.Start.Line;
        var spans = this[line];
        if (line != change.End.Line || spans.IsEmpty || spans[^1] is not { Kind: HighlightKind.LineComment } comment
            || change.Start.Column < comment.Start + 2 || change.End.Column > comment.End
            || (change.Start.Column == comment.Start + 2 && (change.Inserted.StartsWith('/') || change.Inserted.Length == 0))
            || change.Inserted.AsSpan().ContainsAny("\r\n\u0085\u2028\u2029"))
            return null;

        var length = change.Inserted.Length - (change.End.Column - change.Start.Column);
        var edited = spans.SetItem(spans.Length - 1, comment with { End = comment.End + length });
        return new(FirstLine, Lines.SetItem(line - FirstLine, edited));
    }

    public ImmutableArray<HighlightSpan> this[int line] =>
        (uint)(line - FirstLine) < (uint)Lines.Length ? Lines[line - FirstLine] : [];
}
