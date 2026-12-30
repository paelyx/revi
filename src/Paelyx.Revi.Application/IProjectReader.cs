namespace Paelyx.Revi.Application;

public interface IProjectReader
{
    Task<DirectoryListing> ReadDirectoryAsync(string startPath, CancellationToken token);

    Task<FilePreview> ReadFileAsync(string path, CancellationToken token);
}
