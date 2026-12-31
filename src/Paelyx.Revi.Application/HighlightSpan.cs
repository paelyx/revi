namespace Paelyx.Revi.Application;

// Zero-based, half-open UTF-16 offsets within a line, excluding its terminator.
public readonly record struct HighlightSpan(int Start, int End, HighlightKind Kind);
