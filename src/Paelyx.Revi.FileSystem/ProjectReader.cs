using System.Text;
using Paelyx.Revi.Application;

namespace Paelyx.Revi.FileSystem;

public sealed class ProjectReader : IProjectReader
{
    private const int MaxPreviewBytes = 2 * 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public Task<DirectoryListing> ReadDirectoryAsync(string startPath, CancellationToken token) =>
        Task.Run(() => ReadDirectory(startPath, token), token);

    public Task<FilePreview> ReadFileAsync(string path, CancellationToken token) =>
        Task.Run(() => ReadFile(path, token), token);

    private static DirectoryListing ReadDirectory(string startPath, CancellationToken token)
    {
        try
        {
            var path = Path.GetFullPath(startPath);
            var isDirectory = (File.GetAttributes(path) & FileAttributes.Directory) != 0;
            var root = isDirectory ? Path.TrimEndingDirectorySeparator(path) : Path.GetDirectoryName(path)!;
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

    private static FilePreview ReadFile(string path, CancellationToken token)
    {
        try
        {
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var length = stream.Length;
            if (length > MaxPreviewBytes)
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
            var data = bytes.AsMemory(0, count);
            // Both little-endian BOMs start with FF FE. NULs are normal in UTF-16/32.
            var wide = data.Span is [0xFF, 0xFE, ..] or [0xFE, 0xFF, ..] or [0, 0, 0xFE, 0xFF, ..];
            if (!wide)
            {
                if (data.Span.Contains((byte)0) || !System.Text.Unicode.Utf8.IsValid(data.Span))
                    return new([], ReadError.Binary);
                if (data.Span.StartsWith(Encoding.UTF8.Preamble))
                    data = data[Encoding.UTF8.Preamble.Length..];
                if (Utf8Lines.TryCreate(data, token) is { } indexed)
                    return new(indexed);
            }

            // Decode BOM-marked UTF-16/32 and unusually long lines on the worker.
            using var reader = new StreamReader(new MemoryStream(bytes, 0, count), Utf8, detectEncodingFromByteOrderMarks: true);
            var lines = new List<string>();
            while (reader.ReadLine() is { } line)
            {
                token.ThrowIfCancellationRequested();
                if (line.Contains('\0'))
                    return new([], ReadError.Binary);
                lines.Add(line);
            }

            return new(lines);
        }
        catch (Exception ex) when (MapError(ex) is { } error)
        {
            return new([], error);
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
