namespace Paelyx.Revi.Application;

public sealed record GitStatus(GitState State, GitSnapshot? Snapshot = null, string? Root = null);
