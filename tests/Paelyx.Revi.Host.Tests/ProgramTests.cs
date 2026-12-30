using Xunit;

namespace Paelyx.Revi.Host.Tests;

public sealed class ProgramTests
{
    [Theory]
    [InlineData(null, ".")]
    [InlineData("D:/My Project/файл.cs", "D:/My Project/файл.cs")]
    public void Run_StartsReaderAtRequestedPath(string? argument, string expected)
    {
        string? path = null;

        var exitCode = Program.Run(argument is null ? [] : [argument], TextWriter.Null, TextWriter.Null, true, value => path = value);

        Assert.Equal((0, expected), (exitCode, path));
    }

    [Theory]
    [InlineData("{}", true, 1000)]
    [InlineData("""{"editor":{"autoSave":false}}""", false, 1000)]
    [InlineData("""{"editor":{"autoSaveDelayMs":234}}""", true, 234)]
    public void Parse_SettingsInheritDefaults(string json, bool enabled, int delay)
    {
        var settings = SettingsLoader.Parse(json);
        Assert.Equal((enabled, delay, null), (settings.AutoSave, settings.AutoSaveDelayMs, settings.Warning));
    }

    [Theory]
    [InlineData("{")]
    [InlineData("""{"editor":null}""")]
    [InlineData("""{"editor":{"autoSave":"false"}}""")]
    [InlineData("""{"editor":{"autoSaveDelayMs":0}}""")]
    [InlineData("""{"editor":{"autoSaveDelayMs":-1}}""")]
    public void Parse_InvalidSettingsDisableAutosaveAndWarn(string json)
    {
        var settings = SettingsLoader.Parse(json);
        Assert.False(settings.AutoSave);
        Assert.Contains("Autosave disabled", settings.Warning);
    }
}
