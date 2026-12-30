using System.Diagnostics;
using Xunit;

namespace Paelyx.Revi.IntegrationTests;

public sealed class HostStartupTests
{
    [Theory]
    [InlineData(0, "Usage: revi [directory|file]", "--help")]
    [InlineData(1, "Revi requires an interactive terminal.")]
    [InlineData(2, "Usage: revi [directory|file]", "file1", "file2")]
    public async Task StartWithRedirectedOutput_ExitsWithoutEnteringTerminal(int expectedCode, string message, params string[] args)
    {
        var startInfo = new ProcessStartInfo("dotnet")
        {
            ArgumentList = { Path.Combine(AppContext.BaseDirectory, "Paelyx.Revi.Host.dll") },
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        foreach (var argument in args)
            startInfo.ArgumentList.Add(argument);

        using var host = Process.Start(startInfo)!;
        var output = host.StandardOutput.ReadToEndAsync();
        var error = host.StandardError.ReadToEndAsync();
        try
        {
            await host.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
        }
        finally
        {
            if (!host.HasExited)
                host.Kill(entireProcessTree: true);
        }

        Assert.Equal(expectedCode, host.ExitCode);
        var stdout = await output;
        var stderr = await error;
        Assert.StartsWith(message, expectedCode == 0 ? stdout : stderr);
        Assert.Empty(expectedCode == 0 ? stderr : stdout);
    }
}
