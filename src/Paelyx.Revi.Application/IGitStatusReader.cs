namespace Paelyx.Revi.Application;

public interface IGitStatusReader
{
    event Action<GitSignalKind>? Changed;

    Task<GitStatus> ReadAsync(string projectRoot, long generation, CancellationToken token);

    Task<GitStatus> ReadAsync(
        string projectRoot,
        long generation,
        Func<string, string>? resolvePath,
        CancellationToken token) => ReadAsync(projectRoot, generation, token);
}
