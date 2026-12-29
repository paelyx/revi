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
            while (Console.KeyAvailable)
            {
                var key = Console.ReadKey(intercept: true);
                if (key is { Key: ConsoleKey.Q, Modifiers: ConsoleModifiers.Control })
                    return;
                if (key.Modifiers == 0)
                    window.Handle(key.Key);
            }

            session.UpdateReads();
            var frame = window.Render(Console.WindowWidth, Console.WindowHeight);
            if (frame.Length > 0)
                Console.Write(frame);

            console.Wait(session.PendingRead);
        }
    }
}
