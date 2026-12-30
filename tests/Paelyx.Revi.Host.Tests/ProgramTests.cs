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
}
