using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Paelyx.Revi.Highlighting;

namespace Paelyx.Revi.Host.Tests;

internal sealed class RecordingParser(bool paused = false) : CSharpHighlighter.IParser, IDisposable
{
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ManualResetEventSlim _resume = new(!paused);

    public static TimeSpan Timeout => TimeSpan.FromSeconds(10);
    public Task WaitForStartAsync() => _started.Task.WaitAsync(Timeout);
    public void Resume() => _resume.Set();
    public void Dispose() => _resume.Dispose();

    public int Started { get; private set; }
    public int Completed { get; private set; }
    public int Canceled { get; private set; }

    public SyntaxTree Parse(SourceText text, CancellationToken token)
    {
        Started++;
        try
        {
            _started.TrySetResult();
            if (!_resume.Wait(Timeout, token))
                throw new TimeoutException();
            var tree = CSharpSyntaxTree.ParseText(text, cancellationToken: token);
            Completed++;
            return tree;
        }
        catch (OperationCanceledException)
        {
            Canceled++;
            throw;
        }
    }
}
