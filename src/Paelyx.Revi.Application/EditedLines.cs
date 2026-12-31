using System.Collections;
using System.Collections.Immutable;

namespace Paelyx.Revi.Application;

// Untouched runs reference the lazy source. A save holds a stable view even as typing continues.
internal sealed class EditedLines : ITextLines
{
    private readonly record struct Run(int Start, int Length, int Offset, FilePreview? Source,
        ImmutableArray<(string Text, string Ending)> Inserted);
    private readonly ImmutableList<Run> _runs;

    private EditedLines(ImmutableList<Run> runs)
    {
        _runs = runs;
        Count = runs[^1].Start + runs[^1].Length;
    }

    public int Count { get; }

    private int Find(int line)
    {
        var index = _runs.BinarySearch(new Run(line, 0, 0, null, default), ByStart);
        return index >= 0 ? index : ~index - 1;
    }

    private static readonly IComparer<Run> ByStart = Comparer<Run>.Create((a, b) => a.Start.CompareTo(b.Start));

    public string this[int index]
    {
        get
        {
            var run = _runs[Find(index)];
            var offset = run.Offset + index - run.Start;
            return run.Source?.Lines[offset] ?? run.Inserted[offset].Text;
        }
    }

    public string Ending(int index)
    {
        var run = _runs[Find(index)];
        var offset = run.Offset + index - run.Start;
        return run.Source?.Ending(offset) ?? run.Inserted[offset].Ending;
    }

    public static EditedLines Replace(FilePreview file, int first, int last, IReadOnlyList<(string Text, string Ending)> lines)
    {
        var previous = file.Lines as EditedLines ?? new EditedLines([new(0, file.Lines.Count, 0, file, default)]);
        var runs = previous._runs;
        var left = previous.Find(first);
        var right = previous.Find(last);
        var head = runs[left];
        var tail = runs[right];
        // A multiline paste stays one immutable run. Splitting it only adjusts offsets.
        var inserted = new Run(first, lines.Count, 0, null, [.. lines]);
        if (head.Length == 1 && first == last && lines.Count == 1)
            return new(runs.SetItem(left, inserted));

        var replacement = new List<Run>();
        if (head.Start < first)
            replacement.Add(head with { Length = first - head.Start });
        replacement.Add(inserted);
        var skipped = last + 1 - tail.Start;
        if (skipped < tail.Length)
            replacement.Add(tail with { Start = first + lines.Count, Offset = tail.Offset + skipped, Length = tail.Length - skipped });

        var result = runs.RemoveRange(left, right - left + 1).InsertRange(left, replacement).ToBuilder();
        var delta = lines.Count - (last - first + 1);
        if (delta != 0)
        {
            for (var i = left + replacement.Count; i < result.Count; i++)
                result[i] = result[i] with { Start = result[i].Start + delta };
        }
        return new(result.ToImmutable());
    }

    public IEnumerator<string> GetEnumerator()
    {
        for (var i = 0; i < Count; i++)
            yield return this[i];
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
