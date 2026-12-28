using Xunit;

namespace Paelyx.Revi.Host.Tests;

public sealed class ProgramTests
{
    [Fact]
    public void Run_PrintsApplicationName()
    {
        using var output = new StringWriter();

        Program.Run(output);

        Assert.StartsWith("Revi", output.ToString());
    }
}
