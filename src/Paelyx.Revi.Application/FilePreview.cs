namespace Paelyx.Revi.Application;

public sealed record FilePreview(IReadOnlyList<string> Lines, ReadError? Error = null);
