using System.Security.Cryptography;
using System.Text;
using Paelyx.Revi.Application;

namespace Paelyx.Revi.FileSystem;

public sealed class ProjectWriter : IFileWriter
{
    public Task<SaveResult> SaveAsync(string path, FilePreview snapshot, string expectedVersion) =>
        Task.Run(() => Save(path, snapshot, expectedVersion));

    private static SaveResult Save(string path, FilePreview snapshot, string expectedVersion)
    {
        if (!snapshot.CanEdit)
            return new(Error: SaveError.AccessDenied);

        string? owned = null;
        try
        {
            var temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, $".revi-{Guid.NewGuid():N}.tmp");
            string version;
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536))
            {
                owned = temp;
                using (var writer = new StreamWriter(stream, new UTF8Encoding(snapshot.HasBom, true), 16384, leaveOpen: true))
                {
                    for (var i = 0; i < snapshot.Lines.Count; i++)
                    {
                        writer.Write(snapshot.Lines[i]);
                        writer.Write(snapshot.Ending(i));
                    }
                }
                stream.Flush(flushToDisk: true);
                stream.Position = 0;
                version = Convert.ToHexString(SHA256.HashData(stream));
            }

            // Deny concurrent writers through the last comparison. Replace requires an existing target.
            if ((File.GetAttributes(path) & (FileAttributes.ReadOnly | FileAttributes.ReparsePoint)) != 0)
                return new(Error: SaveError.AccessDenied);
            using (var current = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read | FileShare.Delete))
            {
                if (Convert.ToHexString(SHA256.HashData(current)) != expectedVersion)
                    return new(Error: SaveError.Conflict);
            }
            File.Replace(temp, path, null);
            owned = null;
            return new(version);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new(Error: SaveError.Conflict);
        }
        catch (UnauthorizedAccessException)
        {
            return new(Error: SaveError.AccessDenied);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException)
        {
            return new(Error: SaveError.WriteFailed);
        }
        finally
        {
            if (owned is not null)
            {
                try { File.Delete(owned); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }
}
