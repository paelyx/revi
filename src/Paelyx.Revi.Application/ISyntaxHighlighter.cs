namespace Paelyx.Revi.Application;

// Only one background request runs at a time. UI calls must not wait for that worker.
public interface ISyntaxHighlighter
{
    Task<HighlightLines> HighlightAsync(HighlightRequest request, CancellationToken token);

    // Return null unless the entire window remains valid after this edit.
    HighlightLines? TryEdit(HighlightLines colors, DocumentChange change, string updatedLine) => null;

    void Release(Guid documentId) { }
}
