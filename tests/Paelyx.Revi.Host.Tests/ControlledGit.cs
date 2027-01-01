using Paelyx.Revi.Application;

namespace Paelyx.Revi.Host.Tests;

internal sealed class ControlledGit : IGitStatusReader
{
    private readonly List<TaskCompletionSource<GitStatus>> _reads = [];

    public event Action? Changed;
    public void Signal() => Changed?.Invoke();
    public int Count => _reads.Count;
    public CancellationToken LastToken { get; private set; }

    public Task<GitStatus> ReadAsync(string projectRoot, long generation, CancellationToken token)
    {
        LastToken = token;
        var source = new TaskCompletionSource<GitStatus>();
        _reads.Add(source);
        return source.Task;
    }

    public void Finish(string root, params GitChange[] changes) =>
        _reads[^1].SetResult(new(GitState.Ready, new(root, Count, $"branch-{Count}", null, changes)));

    public void Fail() => _reads[^1].SetResult(new(GitState.Failed));
}
