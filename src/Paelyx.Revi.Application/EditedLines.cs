using System.Collections;
using System.Collections.Immutable;

namespace Paelyx.Revi.Application;

// Untouched runs reference the lazy source. A save holds a stable view even as typing continues.
internal sealed class EditedLines : ITextLines
{
    private readonly record struct Run(int Start, int Length, FilePreview? Source, int Offset, string? Text, string Ending);
    private readonly ImmutableList<Run> _runs;

    private EditedLines(ImmutableList<Run> runs)
    {
        _runs = runs;
        Count = runs[^1].Start + runs[^1].Length;
    }

    public int Count { get; }

    private int Find(int line)
    {
        var index = _runs.BinarySearch(new Run(line, 0, null, 0, null, ""), ByStart);
        return index >= 0 ? index : ~index - 1;
    }

    private static readonly IComparer<Run> ByStart = Comparer<Run>.Create((a, b) => a.Start.CompareTo(b.Start));

    public string this[int index]
    {
        get
        {
            var run = _runs[Find(index)];
            return run.Text ?? run.Source!.Lines[run.Offset + index - run.Start];
        }
    }

    public string Ending(int index)
    {
        var run = _runs[Find(index)];
        return run.Source?.Ending(run.Offset + index - run.Start) ?? run.Ending;
    }

    public static EditedLines Replace(FilePreview file, int first, int last, IReadOnlyList<(string Text, string Ending)> lines)
    {
        var previous = file.Lines as EditedLines ?? new EditedLines([new(0, file.Lines.Count, file, 0, null, "")]);
        var runs = previous._runs;
        var left = previous.Find(first);
        var right = previous.Find(last);
        var head = runs[left];
        var tail = runs[right];
        if (head.Length == 1 && first == last && lines.Count == 1)
            return new(runs.SetItem(left, head with { Text = lines[0].Text, Ending = lines[0].Ending, Source = null }));

        var replacement = new List<Run>();
        if (head.Start < first)
            replacement.Add(head with { Length = first - head.Start });
        for (var i = 0; i < lines.Count; i++)
            replacement.Add(new(first + i, 1, null, 0, lines[i].Text, lines[i].Ending));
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
