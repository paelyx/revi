using Paelyx.Revi.Application;
using Paelyx.Revi.FileSystem;
using Paelyx.Revi.Git;
using Paelyx.Revi.Highlighting;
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
            output.WriteLine("Enter opens the editor. Autosave is on by default. Ctrl+S saves immediately.");
            output.WriteLine("Alt+P pin, Alt+W close, Alt+X close other unpinned tabs, Ctrl+Q quit.");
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
        var settings = SettingsLoader.Load(AppContext.BaseDirectory, Environment.GetEnvironmentVariable("REVI_CONFIG_DIR"),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
        using var git = new GitStatusReader();
        using var session = new ReadingSession(path, new ProjectReader(), new ProjectWriter(), settings,
            highlighter: new CSharpHighlighter(), git: git);
        TerminalApp.Run(session);
    }
}
