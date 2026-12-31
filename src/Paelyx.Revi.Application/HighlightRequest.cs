using System.Collections.Immutable;

namespace Paelyx.Revi.Application;

public sealed record HighlightRequest(DocumentSnapshot Snapshot, int FirstLine, int LineCount, ImmutableArray<DocumentChange> Changes)
{
    // Scrolling can supersede these rows while the snapshot is still being parsed.
    public CancellationToken WindowCancellation { get; init; }
}
