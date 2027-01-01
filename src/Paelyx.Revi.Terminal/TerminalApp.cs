using Paelyx.Revi.Application;

namespace Paelyx.Revi.Terminal;

public static class TerminalApp
{
    public static void Run(ReadingSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        using var console = new WindowsConsole();
        var window = new MainWindow(session);
        while (!session.ShouldQuit)
        {
            var (changed, width, height) = console.ReadInput(window, session);
            if (session.ShouldQuit)
                break;
            changed |= session.UpdateReads();
            if (session.ShouldQuit)
                break;
            console.Write(window.Render(width, height, Environment.TickCount64, changed));
            var delay = window.NextRefresh(Environment.TickCount64);
            var save = session.NextSaveDelay;
            console.Wait(session.PendingRead, session.GitSignal, delay < 0 ? save : save < 0 ? delay : Math.Min(delay, save));
        }
    }
}
