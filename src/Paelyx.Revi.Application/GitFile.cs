namespace Paelyx.Revi.Application;

public sealed record GitFile(string Root, long Generation, GitChange Change, string FullPath, string Label);
