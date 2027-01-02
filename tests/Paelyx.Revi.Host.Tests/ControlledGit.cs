using Paelyx.Revi.Application;

namespace Paelyx.Revi.Host.Tests;

internal sealed class ControlledGit : IGitStatusReader
{
    private readonly List<TaskCompletionSource<GitStatus>> _reads = [];

    public event Action<GitSignalKind>? Changed;
    public void Signal(GitSignalKind kind = GitSignalKind.Content) => Changed?.Invoke(kind);
    public int Count => _reads.Count;
    public CancellationToken LastToken { get; private set; }
    public Func<string, string>? LastResolvePath { get; private set; }

    public Task<GitStatus> ReadAsync(
        string projectRoot,
        long generation,
        Func<string, string>? resolvePath,
        CancellationToken token)
    {
        LastResolvePath = resolvePath;
        LastToken = token;
        var source = new TaskCompletionSource<GitStatus>();
        _reads.Add(source);
        return source.Task;
    }

    public void Finish(string root, params GitChange[] changes) =>
        _reads[^1].SetResult(new(GitState.Ready, new(root, Count, $"branch-{Count}", null, changes, LastResolvePath), root));

    public void Fail(string? root = null) => _reads[^1].SetResult(new(GitState.Failed, Root: root));
}
