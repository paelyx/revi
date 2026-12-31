using System.Collections.Immutable;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Paelyx.Revi.Application;

namespace Paelyx.Revi.Highlighting;

public sealed class CSharpHighlighter : ISyntaxHighlighter
{
    // The session owns the slot. A late worker can only update the slot it captured.
    private sealed class Cache(Guid id)
    {
        public Guid Id => id;
        public ParsedDocument? Document { get; set; }
    }

    // Binding a delegate with Roslyn types at startup loads CodeAnalysis even for plain text.
    internal interface IParser
    {
        SyntaxTree Parse(SourceText text, CancellationToken token);
    }

    private sealed class RoslynParser : IParser
    {
        public SyntaxTree Parse(SourceText text, CancellationToken token) =>
            CSharpSyntaxTree.ParseText(text, cancellationToken: token);
    }

    private Cache? _cache;
    private readonly IParser _parser;

    public CSharpHighlighter() : this(new RoslynParser()) { }

    internal CSharpHighlighter(IParser parser) => _parser = parser;

    public void Release(Guid documentId)
    {
        if (_cache?.Id == documentId)
            _cache = null;
    }

    public HighlightLines? TryEdit(HighlightLines colors, DocumentChange change, string updatedLine) =>
        TokenRanges.TryEdit(colors, change, updatedLine);

    public Task<HighlightLines> HighlightAsync(HighlightRequest request, CancellationToken token)
    {
        var id = request.Snapshot.DocumentId;
        if (_cache?.Id != id)
            _cache = new(id);
        var cache = _cache;
        return Task.Run(() => Highlight(cache, request, token), token);
    }

    private HighlightLines Highlight(Cache cache, HighlightRequest request, CancellationToken token)
    {
        if (cache.Document?.Revision != request.Snapshot.Revision)
            cache.Document = UpdateTree(cache.Document, request, token);

        var window = request.WindowCancellation;
        return cache.Document.GetLines(request.FirstLine, request.LineCount, window.CanBeCanceled ? window : token);
    }

    private ParsedDocument UpdateTree(ParsedDocument? document, HighlightRequest request, CancellationToken token)
    {
        var snapshot = request.Snapshot;
        if (document?.TryApply(request.Changes, snapshot.Revision, token) is { } updated)
            return updated;

        var file = snapshot.Content;
        var source = new StringBuilder(file.Utf8ByteCount ?? 0);
        for (var line = 0; line < file.Lines.Count; line++)
        {
            token.ThrowIfCancellationRequested();
            source.Append(file.Lines[line]).Append(file.Ending(line));
        }

        var text = SourceText.From(source.ToString());
        return new(snapshot.Revision, _parser.Parse(text, token), file.Lines.Count);
    }

    private sealed class ParsedDocument(long revision, SyntaxTree tree, int lineCount)
    {
        private readonly SourceLines _lines = new(tree.GetText(), lineCount);
        private HighlightLines? _cached;
        public long Revision => revision;

        public ParsedDocument? TryApply(ImmutableArray<DocumentChange> changes, long target, CancellationToken token)
        {
            // The worker may have finished an intermediate tree after cancellation.
            // Start at its latest occurrence and update the tree once for the whole batch.
            var index = changes.Length - 1;
            while (index >= 0 && changes[index].Before != revision)
                index--;
            if (index < 0)
                return null;

            var current = revision;
            var lines = _lines;
            for (; index < changes.Length; index++)
            {
                token.ThrowIfCancellationRequested();
                var change = changes[index];
                if (change.Before != current)
                    return null;
                var span = TextSpan.FromBounds(lines.Offset(change.Start), lines.Offset(change.End));
                var text = lines.Text.WithChanges(new TextChange(span, change.Inserted));
                lines = new(text, lines.Count + change.LineDelta);
                current = change.After;
            }

            return current == target ? new(current, tree.WithChangedText(lines.Text), lines.Count) : null;
        }

        public HighlightLines GetLines(int first, int count, CancellationToken token)
        {
            var rows = new ImmutableArray<HighlightSpan>[count];
            var end = first + count;
            var index = first;
            while (index < end)
            {
                token.ThrowIfCancellationRequested();
                if (_cached is not null && index >= _cached.FirstLine && index < _cached.FirstLine + _cached.Lines.Length)
                {
                    rows[index - first] = _cached[index++];
                    continue;
                }

                var stop = _cached is not null && index < _cached.FirstLine ? Math.Min(end, _cached.FirstLine) : end;
                var bounds = new TextSpan[stop - index];
                for (var i = index; i < stop; i++)
                {
                    var start = _lines.Offset(new(i, 0));
                    var limit = i + 1 == lineCount ? _lines.Text.Length : _lines.Offset(new(i + 1, 0));
                    while (limit > start && _lines.Text[limit - 1] is '\r' or '\n')
                        limit--;
                    bounds[i - index] = TextSpan.FromBounds(start, limit);
                }
                TokenRanges.Extract(tree.GetRoot(token), bounds, rows.AsSpan(index - first, bounds.Length), token);
                index = stop;
            }

            return _cached = new(first, ImmutableArray.Create(rows));
        }
    }

    private sealed class SourceLines(SourceText text, int count)
    {
        private int[]? _starts;
        public SourceText Text => text;
        public int Count => count;

        // Roslyn also treats NEL, LS and PS as line breaks. Revi splits only at CR/LF.
        public int Offset(TextPosition position)
        {
            if (text.Lines.Count == count)
                return text.Lines[position.Line].Start + position.Column;

            if (_starts is null)
            {
                _starts = new int[count];
                var next = 1;
                foreach (var line in text.Lines)
                    if (line.Start > 0 && text[line.Start - 1] is '\r' or '\n')
                        _starts[next++] = line.Start;
            }
            return _starts[position.Line] + position.Column;
        }
    }
}
