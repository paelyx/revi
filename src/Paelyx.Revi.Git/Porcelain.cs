using Paelyx.Revi.Application;

namespace Paelyx.Revi.Git;

internal static class Porcelain
{
    public static GitStatus Parse(string root, long generation, string output, Func<string, string>? resolvePath = null)
    {
        if (!output.EndsWith('\0'))
            throw new InvalidDataException();

        var records = output.Split('\0');
        string? branch = null;
        string? oid = null;
        var entries = new List<GitChange>();
        for (var i = 0; i < records.Length - 1; i++)
        {
            var record = records[i];
            if (record.Length < 3 || record[1] != ' ')
                throw new InvalidDataException();

            switch (record[0])
            {
                case '#':
                    if (record.StartsWith("# branch.head ", StringComparison.Ordinal))
                        branch = record[14..];
                    if (record.StartsWith("# branch.oid ", StringComparison.Ordinal))
                        oid = record[13..];
                    break;
                case '?':
                case '!':
                    entries.Add(new(CheckPath(record[2..].TrimEnd('/')), '.', record[0]));
                    break;
                case '1':
                case '2':
                case 'u':
                    var count = record[0] switch { '1' => 9, '2' => 10, _ => 11 };
                    var fields = record.Split(' ', count);
                    if (fields.Length != count || fields[1].Length != 2 || fields.Any(string.IsNullOrEmpty))
                        throw new InvalidDataException();

                    var original = record[0] == '2' ? CheckPath(records[++i]) : null;
                    entries.Add(new(CheckPath(fields[^1]), fields[1][0], fields[1][1], original, record[0] == 'u'));
                    break;
                default:
                    throw new InvalidDataException();
            }
        }

        if (string.IsNullOrEmpty(branch) || string.IsNullOrEmpty(oid))
            throw new InvalidDataException();
        var snapshot = new GitSnapshot(root, generation, branch == "(detached)" ? null : branch, oid == "(initial)" ? null : oid, entries, resolvePath);
        return new(snapshot.Count == 0 ? GitState.Clean : GitState.Ready, snapshot, snapshot.Root);
    }

    private static string CheckPath(string path)
    {
        if (path.Length == 0 || Path.IsPathRooted(path) || path.Contains('\\') || path.Split('/').Any(part => part is "." or ".."))
            throw new InvalidDataException();
        return path;
    }
}
