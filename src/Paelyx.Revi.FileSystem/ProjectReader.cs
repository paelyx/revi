using System.Security.Cryptography;
using System.Text;
using Paelyx.Revi.Application;

namespace Paelyx.Revi.FileSystem;

public sealed class ProjectReader : IProjectReader
{
    private static readonly UnicodeEncoding Utf16Le = new(false, false, true);
    private static readonly UnicodeEncoding Utf16Be = new(true, false, true);
    private static readonly UTF32Encoding Utf32Le = new(false, false, true);
    private static readonly UTF32Encoding Utf32Be = new(true, false, true);

    public Task<DirectoryListing> ReadRootAsync(string startPath, CancellationToken token) =>
        Task.Run(() => ReadDirectory(startPath, resolveRoot: true, token), token);

    public Task<DirectoryListing> ReadDirectoryAsync(string startPath, CancellationToken token) =>
        Task.Run(() => ReadDirectory(startPath, resolveRoot: false, token), token);

    public Task<FilePreview> ReadFileAsync(string path, CancellationToken token) =>
        Task.Run(() => ReadFile(path, token), token);

    public Task<ReadError?> CheckFileAsync(string path, CancellationToken token) =>
        Task.Run<ReadError?>(() =>
        {
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.Directory) != 0)
                    return ReadError.NotFound;

                using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                return null;
            }
            catch (Exception ex) when (MapError(ex) is { } error)
            {
                return error;
            }
        }, token);

    private static DirectoryListing ReadDirectory(string startPath, bool resolveRoot, CancellationToken token)
    {
        try
        {
            var path = Path.GetFullPath(startPath);
            var isDirectory = (File.GetAttributes(path) & FileAttributes.Directory) != 0;
            var root = isDirectory ? Path.TrimEndingDirectorySeparator(path) : Path.GetDirectoryName(path)!;
            if (resolveRoot && OperatingSystem.IsWindows())
                root = MatchDirectoryCase(root, token);
            var entries = new List<ProjectEntry>();
            foreach (var item in new DirectoryInfo(root).EnumerateFileSystemInfos())
            {
                token.ThrowIfCancellationRequested();
                entries.Add(new(item.Name, item.FullName, item is DirectoryInfo));
            }

            var sorted = entries.OrderByDescending(entry => entry.IsDirectory)
                .ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(entry => entry.Name, StringComparer.Ordinal)
                .ToArray();
            return new(root, sorted, isDirectory ? null : Path.GetFileName(path));
        }
        catch (Exception ex) when (MapError(ex) is { } error)
        {
            return new(startPath, [], Error: error);
        }
    }

    // Use the spelling on disk for the shared prefix of tree, tab and Git paths.
    // Keep junctions intact and prefer exact matches in case-sensitive directories.
    private static string MatchDirectoryCase(string path, CancellationToken token)
    {
        var root = Path.GetPathRoot(path)!;
        if (root.Length == 3 && root[1] == ':')
            root = root.ToUpperInvariant();
        foreach (var name in path[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            token.ThrowIfCancellationRequested();
            var requested = Path.Combine(root, name);
            var next = requested;
            try
            {
                foreach (var match in Directory.EnumerateDirectories(root, name))
                {
                    if (match.Equals(requested, StringComparison.OrdinalIgnoreCase))
                        next = match;
                    if (match == requested)
                        break;
                }
            }
            catch (Exception ex) when (MapError(ex) is not null)
            {
                // A traversable parent may not grant directory listing access.
            }
            root = next;
        }
        return root;
    }

    private static FilePreview ReadFile(string path, CancellationToken token)
    {
        try
        {
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var length = stream.Length;
            if (length > FilePreview.MaxBytes)
                return new([], ReadError.TooLarge);

            // Limit the snapshot even if another process keeps appending to the file.
            var bytes = new byte[length];
            var count = 0;
            while (count < bytes.Length)
            {
                token.ThrowIfCancellationRequested();
                var read = stream.Read(bytes, count, Math.Min(bytes.Length - count, 64 * 1024));
                if (read == 0)
                    break;
                count += read;
            }

            token.ThrowIfCancellationRequested();
            if (count != length || stream.Length != length)
                return new([], ReadError.Incomplete);
            var data = bytes.AsMemory();
            // Both little-endian BOMs start with FF FE, so check UTF-32 before UTF-16.
            // NULs are normal in UTF-16/32.
            Encoding? encoding = data.Span switch
            {
                [0xFF, 0xFE, 0x00, 0x00, ..] => Utf32Le,
                [0x00, 0x00, 0xFE, 0xFF, ..] => Utf32Be,
                [0xFF, 0xFE, ..] => Utf16Le,
                [0xFE, 0xFF, ..] => Utf16Be,
                _ => null
            };
            var offset = encoding switch
            {
                UTF32Encoding => 4,
                UnicodeEncoding => 2,
                _ => 0
            };
            if (encoding is null)
            {
                if (data.Span.Contains((byte)0) || !System.Text.Unicode.Utf8.IsValid(data.Span))
                    return new([], ReadError.Binary);
                if (data.Span.StartsWith(Encoding.UTF8.Preamble))
                    offset = Encoding.UTF8.Preamble.Length;
                var indexed = new Utf8Lines(data[offset..], token);
                var version = Convert.ToHexString(SHA256.HashData(bytes));
                return new(indexed, Version: version, HasBom: offset > 0, NewLine: indexed.NewLine,
                    ReadOnlyReason: CheckWriteAccess(path)) { Utf8ByteCount = count };
            }

            // Decode BOM-marked UTF-16/32 on the worker.
            using var reader = new StreamReader(
                new MemoryStream(bytes, offset, count - offset, writable: false),
                encoding,
                detectEncodingFromByteOrderMarks: false);
            var lines = new List<string>();
            while (reader.ReadLine() is { } line)
            {
                token.ThrowIfCancellationRequested();
                if (line.Contains('\0'))
                    return new([], ReadError.Binary);
                lines.Add(line);
            }

            return new(lines, ReadOnlyReason: ReadError.UnsupportedEncoding);
        }
        catch (Exception ex) when (MapError(ex) is { } error)
        {
            return new([], error);
        }
    }

    private static ReadError? CheckWriteAccess(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & (FileAttributes.ReadOnly | FileAttributes.ReparsePoint)) != 0)
                return ReadError.AccessDenied;
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            return null;
        }
        catch (Exception ex) when (MapError(ex) is not null)
        {
            return ReadError.AccessDenied;
        }
    }

    private static ReadError? MapError(Exception exception) => exception switch
    {
        FileNotFoundException or DirectoryNotFoundException or DriveNotFoundException => ReadError.NotFound,
        UnauthorizedAccessException or System.Security.SecurityException => ReadError.AccessDenied,
        DecoderFallbackException => ReadError.Binary,
        IOException or ArgumentException or NotSupportedException => ReadError.ReadFailed,
        _ => null
    };
}
