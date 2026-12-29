using Paelyx.Revi.Application;

namespace Paelyx.Revi.Terminal;

public static class TerminalApp
{
    public static void Run(ReadingSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        using var console = new WindowsConsole();
        var window = new MainWindow(session);
        while (true)
        {
            var changed = false;
            while (Console.KeyAvailable)
            {
                var key = Console.ReadKey(intercept: true);
                if (key is { Key: ConsoleKey.Q, Modifiers: ConsoleModifiers.Control })
                    return;
                if (key.Modifiers == 0)
                    changed |= window.Handle(key.Key);
            }

            changed |= session.UpdateReads();
            console.Write(window.Render(Console.WindowWidth, Console.WindowHeight, Environment.TickCount64, changed));

            console.Wait(session.PendingRead, window.NextRefresh(Environment.TickCount64));
        }
    }
}
