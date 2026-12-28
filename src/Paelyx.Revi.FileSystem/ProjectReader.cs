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
            var count = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
            token.ThrowIfCancellationRequested();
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
