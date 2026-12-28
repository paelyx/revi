using Paelyx.Revi.Application;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;
using GuiApplication = Terminal.Gui.App.Application;

namespace Paelyx.Revi.Terminal;

public static class TerminalApp
{
    public static void Run(ReadingSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        using var app = GuiApplication.Create();
        app.AnsiStartupGate = new();
        app.Init(DriverRegistry.Names.ANSI);
        if (app.Driver is { SupportsTrueColor: true } driver)
            driver.Force16Colors = false;

        using var window = new MainWindow(session);
        app.Keyboard.KeyBindings.Clear();
        app.Keyboard.KeyDown += (_, key) =>
        {
            if (key == Key.Q.WithCtrl)
                app.RequestStop();
            else if (key == Key.CursorUp || key == Key.CursorDown)
            {
                if (session.MoveFile(key == Key.CursorUp ? -1 : 1))
                    window.SetNeedsDraw();
            }
            else if (key == Key.PageUp || key == Key.PageDown)
            {
                session.Scroll(key == Key.PageUp ? -window.Rows : window.Rows, window.Rows);
                window.SetNeedsDraw();
            }
            else if (key == Key.CursorLeft || key == Key.CursorRight)
            {
                if (key == Key.CursorLeft || window.CanScrollRight)
                {
                    session.ScrollHorizontally(key == Key.CursorLeft ? -8 : 8);
                    window.SetNeedsDraw();
                }
            }
            else
                return;

            key.Handled = true;
        };

        app.Iteration += (_, _) =>
        {
            if (session.UpdateReads())
                window.SetNeedsDraw();
        };
        app.Run(window);
    }
}
