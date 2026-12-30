using Paelyx.Revi.Application;
using Paelyx.Revi.FileSystem;
using Paelyx.Revi.Terminal;

namespace Paelyx.Revi.Host;

internal static class Program
{
    private static int Main(string[] args) =>
        Run(args, Console.Out, Console.Error, !Console.IsInputRedirected && !Console.IsOutputRedirected, Start);

    internal static int Run(string[] args, TextWriter output, TextWriter error, bool interactive, Action<string> start)
    {
        const string usage = "Usage: revi [directory|file]";
        if (args is ["--help" or "-h"])
        {
            output.WriteLine(usage);
            output.WriteLine("Press Ctrl+Q to quit.");
            return 0;
        }

        if (args.Length > 1 || args is [""])
        {
            error.WriteLine(usage);
            return 2;
        }

        if (!interactive)
        {
            error.WriteLine("Revi requires an interactive terminal.");
            return 1;
        }

        start(args.Length == 0 ? "." : args[0]);
        return 0;
    }

    private static void Start(string path)
    {
        using var session = new ReadingSession(path, new ProjectReader());
        TerminalApp.Run(session);
    }
}
