namespace Paelyx.Revi.Application;

public interface IGitStatusReader
{
    event Action<GitSignalKind>? Changed;

    Task<GitStatus> ReadAsync(string projectRoot, long generation, CancellationToken token);
}
