using System.Diagnostics;
using Xunit;

namespace Paelyx.Revi.IntegrationTests;

public sealed class HostStartupTests
{
    [Fact]
    public async Task StartWithoutArguments_PrintsBannerAndExitsSuccessfully()
    {
        var startInfo = new ProcessStartInfo("dotnet")
        {
            ArgumentList = { Path.Combine(AppContext.BaseDirectory, "Paelyx.Revi.Host.dll") },
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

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

        Assert.True(host.ExitCode == 0, await error);
        Assert.Equal("Revi - Terminal code reader", (await output).TrimEnd());
    }
}
