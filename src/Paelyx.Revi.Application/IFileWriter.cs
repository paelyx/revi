namespace Paelyx.Revi.Application;

public interface IFileWriter
{
    Task<SaveResult> SaveAsync(string path, FilePreview snapshot, string expectedVersion);
}
