using System.Collections.Immutable;

namespace Paelyx.Revi.Application;

public sealed record HighlightRequest(DocumentSnapshot Snapshot, int FirstLine, int LineCount, ImmutableArray<DocumentChange> Changes);
