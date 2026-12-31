using System.Globalization;
using System.Text;

namespace Paelyx.Revi.Application;

public sealed partial class DocumentTab
{
    private readonly record struct Position(TextPosition Caret, TextSelection? Selection, long Revision, int Bytes);
    private sealed record Edit(TextPosition Start, TextPosition End, string Removed, string Inserted,
        TextPosition InsertEnd, Position Before, Position After);

    private Stack<Edit>? _undo;
    private Stack<Edit>? _redo;
    private LineCheckpoints? _graphemes;
    private long _nextRevision;
    internal DocumentChange LastChange { get; private set; }
    internal long Revision { get; private set; }
    internal long SavedRevision { get; set; }
    public bool IsModified => Revision != SavedRevision;
    public bool EditTooLarge { get; private set; }
    public int? PreferredColumn { get; private set; }
    public bool IsPinned { get; internal set; }
    public SaveError? SaveError { get; internal set; }
    internal string? DiskVersion { get; set; }
    internal long? SaveDue { get; set; }

    public void FollowCaret(int rows, int columns, int cell, int width = 1)
    {
        FirstLine = Math.Clamp(FirstLine, Math.Max(0, Caret.Line - rows + 1), Caret.Line);
        FirstColumn = Math.Clamp(FirstColumn, Math.Max(0, cell - columns + Math.Min(width, columns)), cell);
    }

    internal bool Move(TextPosition target, bool extend, int? preferred = null)
    {
        var anchor = extend ? Selection?.Anchor ?? Caret : target;
        TextSelection? selection = anchor == target ? null : new(anchor, target);
        PreferredColumn = preferred;
        if (Caret == target && Selection == selection)
            return false;
        Caret = target;
        Selection = selection;
        _onViewChanged();
        return true;
    }

    internal TextPosition Step(bool forward)
    {
        var lines = Content!.Lines;
        var line = lines[Caret.Line];
        var column = Caret.Column;
        if (forward)
        {
            if (column < line.Length)
                return new(Caret.Line, column + StringInfo.GetNextTextElementLength(line.AsSpan(column)));
            return Caret.Line + 1 < lines.Count ? new(Caret.Line + 1, 0) : Caret;
        }

        if (column == 0)
            return Caret.Line == 0 ? Caret : new(Caret.Line - 1, lines[Caret.Line - 1].Length);
        if (line[column - 1] <= '~' && (column == 1 || line[column - 2] <= '~'))
            return new(Caret.Line, column - 1);
        var checkpoints = column > 4096 ? _graphemes ??= new() : null;
        var index = checkpoints?.Before(line, column) ?? 0;
        while (true)
        {
            checkpoints?.Record(index);
            var next = index + StringInfo.GetNextTextElementLength(line.AsSpan(index));
            if (next >= column)
                return new(Caret.Line, index);
            index = next;
        }
    }

    public string SelectedText => Selection is { } range ? Extract(range.Start, range.End) : "";

    private string Extract(TextPosition start, TextPosition end)
    {
        var file = Content!;
        if (start.Line == end.Line)
            return file.Lines[start.Line][start.Column..end.Column];

        var text = new StringBuilder();
        text.Append(file.Lines[start.Line].AsSpan(start.Column)).Append(file.Ending(start.Line));
        for (var i = start.Line + 1; i < end.Line; i++)
            text.Append(file.Lines[i]).Append(file.Ending(i));
        return text.Append(file.Lines[end.Line].AsSpan(0, end.Column)).ToString();
    }

    internal bool Replace(string text, bool? deleteForward = null)
    {
        EditTooLarge = false;
        if (Content is not { CanEdit: true } file || text.Contains('\0'))
            return false;
        var range = Selection ?? new TextSelection(Caret, deleteForward is { } forward ? Step(forward) : Caret);
        var start = range.Start;
        var end = range.End;
        text = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n')
            .Replace("\n", file.NewLine, StringComparison.Ordinal);

        var afterCr = start is { Line: > 0, Column: 0 } && file.Ending(start.Line - 1) == "\r";
        var beforeLf = (text.Length == 0 || text.EndsWith('\r'))
            && end.Column == file.Lines[end.Line].Length && file.Ending(end.Line) == "\n";
        if (text.Length == 0 && afterCr && beforeLf)
        {
            // Deletion joins two existing separators. Undo must replace the entire CRLF.
            start = new(start.Line - 1, file.Lines[start.Line - 1].Length);
            end = new(end.Line + 1, 0);
            text = "\r\n";
        }
        // An inserted break must stay separate from each adjacent separator.
        else if (afterCr && text.StartsWith('\n'))
            text = "\r" + text;
        else if (beforeLf && text.EndsWith('\r'))
            text += "\n";

        var removed = Extract(start, end);
        if (removed == text)
            return Move(end, false);

        var bytes = file.MeasureBytes();
        var retained = bytes - Encoding.UTF8.GetByteCount(removed);
        var newBytes = text.Length > FilePreview.MaxBytes ? text.Length : retained + Encoding.UTF8.GetByteCount(text);
        if (newBytes > FilePreview.MaxBytes)
        {
            EditTooLarge = true;
            return false;
        }
        var before = new Position(Caret, Selection, Revision, bytes);
        var insertEnd = Splice(start, end, text, newBytes, ++_nextRevision);
        // Joining across a boundary can create a single grapheme, e.g. a ZWJ sequence.
        var caret = SnapForward(insertEnd);
        var after = new Position(caret, null, _nextRevision, newBytes);
        (_undo ??= []).Push(new(start, end, removed, text, insertEnd, before, after));
        _redo?.Clear();
        Restore(after);
        return true;
    }

    private TextPosition SnapForward(TextPosition position)
    {
        var line = Content!.Lines[position.Line];
        var column = position.Column;
        if (column == 0 || column == line.Length || (line[column] < 128 && line[column - 1] < 128))
            return position;
        var offset = 0;
        while (offset < column)
            offset += StringInfo.GetNextTextElementLength(line.AsSpan(offset));
        return new(position.Line, offset);
    }

    internal bool Undo(bool redo)
    {
        if ((redo ? _redo : _undo) is not { } stack || !stack.TryPop(out var edit))
            return false;
        if (redo)
        {
            Splice(edit.Start, edit.End, edit.Inserted, edit.After.Bytes, edit.After.Revision);
            (_undo ??= []).Push(edit);
            Restore(edit.After);
        }
        else
        {
            Splice(edit.Start, edit.InsertEnd, edit.Removed, edit.Before.Bytes, edit.Before.Revision);
            (_redo ??= []).Push(edit);
            Restore(edit.Before);
        }
        return true;
    }

    private void Restore(Position state)
    {
        (Caret, Selection, Revision, _) = state;
        PreferredColumn = null;
        _onViewChanged();
    }

    private TextPosition Splice(TextPosition start, TextPosition end, string text, int bytes, long revision)
    {
        var file = Content!;
        var prefix = file.Lines[start.Line].AsSpan(0, start.Column);
        var suffix = file.Lines[end.Line].AsSpan(end.Column);
        var lines = new List<(string, string)>();
        var rest = text.AsSpan();
        while (true)
        {
            var index = rest.IndexOfAny('\r', '\n');
            if (index < 0)
                break;
            var ending = rest[index..].StartsWith("\r\n", StringComparison.Ordinal) ? "\r\n" : rest[index] == '\r' ? "\r" : "\n";
            lines.Add((string.Concat(prefix, rest[..index]), ending));
            prefix = [];
            rest = rest[(index + ending.Length)..];
        }
        var result = new TextPosition(start.Line + lines.Count, prefix.Length + rest.Length);
        lines.Add((string.Concat(prefix, rest, suffix), file.Ending(end.Line)));
        Content = file with { Lines = EditedLines.Replace(file, start.Line, end.Line, lines), Utf8ByteCount = bytes };
        LastChange = new(Revision, revision, start, end, text, result.Line - end.Line);
        _graphemes = null;
        return result;
    }
}
