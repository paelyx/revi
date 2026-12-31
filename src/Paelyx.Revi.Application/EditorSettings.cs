namespace Paelyx.Revi.Application;

public sealed record EditorSettings(bool AutoSave = true, int AutoSaveDelayMs = 1000, string? Warning = null);
