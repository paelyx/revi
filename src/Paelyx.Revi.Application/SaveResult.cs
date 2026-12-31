namespace Paelyx.Revi.Application;

public sealed record SaveResult(string? Version = null, SaveError? Error = null);
