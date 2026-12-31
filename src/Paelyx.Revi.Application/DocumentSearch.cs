using System.Globalization;

namespace Paelyx.Revi.Application;

public sealed class DocumentSearch
{
    internal DocumentSearch(DocumentTab owner)
        : this(owner, owner.Selection is { } selection && selection.Start.Line == selection.End.Line ? owner.SelectedText : "")
    {
    }

    internal DocumentSearch(DocumentTab owner, string query, int? caret = null)
    {
        Owner = owner;
        Origin = owner.CaptureView();
        Query = query;
        Caret = caret ?? query.Length;
    }

    internal DocumentTab Owner { get; }
    internal DocumentTab.View Origin { get; }
    internal SearchMatches? Matches { get; private set; }
    private long _offset;

    public string Query { get; private set; }
    public int Caret { get; internal set; }
    public long RequestId { get; private set; }
    public bool Pending { get; private set; }
    public bool Failed { get; private set; }
    public int Count => Matches?.Count ?? 0;
    public int Number { get; private set; }
    public TextPosition? Current => Number == 0 ? null : Matches![Number - 1];

    public ReadOnlySpan<TextPosition> MatchesOnLine(int line, int column) =>
        Matches is null ? [] : Matches.OnLine(line, Math.Max(0, column - Query.Length + 1));

    internal int Step(bool forward)
    {
        if (forward)
            return Caret == Query.Length ? Caret : Caret + StringInfo.GetNextTextElementLength(Query.AsSpan(Caret));
        return Caret == 0 ? 0 : TextElements.Start(Query, Caret - 1);
    }

    internal void Replace(int start, int end, string text)
    {
        Query = string.Concat(Query.AsSpan(0, start), text, Query.AsSpan(end));
        Caret = TextElements.SnapForward(Query, start + text.Length);
    }

    internal void Begin(long requestId)
    {
        RequestId = requestId;
        Pending = Query.Length > 0;
        Failed = false;
        Matches = null;
        Number = 0;
        _offset = 0;
        if (!Pending)
            Owner.RestoreView(Origin);
    }

    internal void Complete(SearchMatches? matches)
    {
        Pending = false;
        Failed = matches is null;
        Matches = matches;
        if (matches is not { Count: > 0 })
        {
            Owner.RestoreView(Origin);
            return;
        }

        Select(matches.LowerBound(Origin.Caret) + _offset);
    }

    internal void Navigate(int delta)
    {
        if (Pending)
            _offset += delta;
        else if (Count > 0)
            Select(Number - 1 + delta);
    }

    private void Select(long index)
    {
        Number = 1 + (int)((index % Count + Count) % Count);
        var position = Matches![Number - 1];
        // Literal searches can begin inside a combined character.
        Owner.Move(Owner.GraphemeStart(position), false);
    }
}
