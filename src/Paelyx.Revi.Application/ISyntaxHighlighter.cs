namespace Paelyx.Revi.Application;

// A session calls its adapter serially. Return sorted, non-overlapping spans for the requested lines.
public interface ISyntaxHighlighter
{
    Task<HighlightLines> HighlightAsync(HighlightRequest request, CancellationToken token);
}
