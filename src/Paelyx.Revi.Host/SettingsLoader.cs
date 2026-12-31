using System.Text.Json;
using Paelyx.Revi.Application;

namespace Paelyx.Revi.Host;

internal static class SettingsLoader
{
    internal static EditorSettings Load(string executableDirectory, string? configDirectory, string appData)
    {
        try
        {
            var directory = File.Exists(Path.Combine(executableDirectory, "portable"))
                ? executableDirectory
                : configDirectory ?? Path.Combine(appData, "Paelyx", "Revi");
            if (!Path.IsPathFullyQualified(directory))
                throw new ArgumentException("Expected an absolute configuration path.");
            return Parse(File.ReadAllText(Path.Combine(directory, "settings.json")));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return Invalid();
        }
    }

    internal static EditorSettings Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var defaults = new EditorSettings();
            if (!document.RootElement.TryGetProperty("editor", out var editor))
                return defaults;
            var auto = editor.TryGetProperty("autoSave", out var enabled) ? enabled.GetBoolean() : defaults.AutoSave;
            var delay = editor.TryGetProperty("autoSaveDelayMs", out var ms) ? ms.GetInt32() : defaults.AutoSaveDelayMs;
            return delay > 0 ? new(auto, delay) : Invalid();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return Invalid();
        }
    }

    private static EditorSettings Invalid() => new(false, Warning: "Invalid or inaccessible settings.json. Autosave disabled.");
}
