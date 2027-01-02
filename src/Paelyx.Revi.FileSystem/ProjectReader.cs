using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Paelyx.Revi.Application;

namespace Paelyx.Revi.FileSystem;

public sealed class ProjectReader : IProjectReader
{
    private const int FindExInfoBasic = 1;
    private const int FindExSearchNameMatch = 0;
    private const uint DirectoryAttribute = 0x10;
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

    public Func<string, string>? CreatePathResolver(CancellationToken token)
    {
        if (!OperatingSystem.IsWindows())
            return null;
        var cache = new Dictionary<string, string>(StringComparer.Ordinal);
        return path => MatchPathCase(path, directoriesOnly: false, cache, token);
    }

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
                root = MatchPathCase(root, directoriesOnly: true, cache: null, token);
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
    // Keep junctions intact and preserve distinct names in case-sensitive directories.
    private static string MatchPathCase(string path, bool directoriesOnly, Dictionary<string, string>? cache, CancellationToken token)
    {
        if (cache is not null && cache.TryGetValue(path, out var whole))
            return whole;
        var root = Path.GetPathRoot(path);
        if (string.IsNullOrEmpty(root))
            return path;
        var current = root.Length == 3 && root[1] == ':' ? root.ToUpperInvariant() : root;
        foreach (var name in path[root.Length..].Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries))
        {
            token.ThrowIfCancellationRequested();
            var requested = Path.Combine(current, name);
            if (cache is not null && cache.TryGetValue(requested, out var cached))
            {
                current = cached;
                continue;
            }

            current = MatchSegmentCase(current, name, requested, directoriesOnly);
            if (cache is not null)
            {
                cache[requested] = current;
                cache[current] = current;
            }
        }
        return current;
    }

    private static string MatchSegmentCase(string parent, string name, string requested, bool directoriesOnly)
    {
        if (name.AsSpan().ContainsAny('*', '?'))
            return requested;

        var handle = FindFirstFileExW(ToExtendedPath(requested), FindExInfoBasic, out var data, FindExSearchNameMatch, 0, 0);
        if (handle == -1)
            return requested;
        try
        {
            if (directoriesOnly && (data.Attributes & DirectoryAttribute) == 0)
                return requested;
            return data.FileName.Equals(name, StringComparison.OrdinalIgnoreCase)
                ? Path.Combine(parent, data.FileName)
                : requested;
        }
        finally
        {
            FindClose(handle);
        }
    }

    private static string ToExtendedPath(string path) =>
        path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path
        : path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..]
        : @"\\?\" + path;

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

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FindData
    {
        public uint Attributes;
        public uint CreationTimeLow;
        public uint CreationTimeHigh;
        public uint LastAccessTimeLow;
        public uint LastAccessTimeHigh;
        public uint LastWriteTimeLow;
        public uint LastWriteTimeHigh;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint Reserved0;
        public uint Reserved1;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string FileName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)]
        public string AlternateFileName;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern nint FindFirstFileExW(
        string fileName,
        int infoLevelId,
        out FindData findFileData,
        int searchOp,
        nint searchFilter,
        int additionalFlags);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool FindClose(nint handle);
}
