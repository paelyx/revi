using System.Globalization;

namespace Paelyx.Revi.Application;

internal static class TextElements
{
    public static int Start(string line, int column, LineCheckpoints? checkpoints = null)
    {
        if (column == 0 || column == line.Length || (line[column] < 128 && line[column - 1] < 128))
            return column;

        var index = checkpoints?.Before(line, column + 1) ?? 0;
        while (true)
        {
            checkpoints?.Record(index);
            var next = index + StringInfo.GetNextTextElementLength(line.AsSpan(index));
            if (next > column)
                return index;
            index = next;
        }
    }

    public static int SnapForward(string line, int column)
    {
        var start = Start(line, column);
        return start == column ? column : start + StringInfo.GetNextTextElementLength(line.AsSpan(start));
    }
}
