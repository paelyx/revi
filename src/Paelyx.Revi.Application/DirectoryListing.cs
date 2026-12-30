namespace Paelyx.Revi.Application;

public sealed record DirectoryListing(
    string Root,
    IReadOnlyList<ProjectEntry> Entries,
    string? RequestedFile = null,
    ReadError? Error = null);
