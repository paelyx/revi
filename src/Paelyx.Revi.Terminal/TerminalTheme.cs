using Terminal.Gui.Drawing;
using Attribute = Terminal.Gui.Drawing.Attribute;

namespace Paelyx.Revi.Terminal;

internal static class TerminalTheme
{
    private static readonly Color Background = new(0x18, 0x16, 0x16);
    public static readonly Attribute Frame = new(new Color(0x46, 0x44, 0x51), Background);
    public static readonly Attribute Title = new(new Color(0xA8, 0xAC, 0xBC), Background);
    public static readonly Attribute Text = new(new Color(0xE0, 0xE0, 0xE8), Background);
    public static readonly Attribute Cursor = new(Background, new Color(0xC8, 0xC0, 0x93));
    public static readonly Attribute Directory = new(new Color(0xD6, 0xC9, 0x90), Background);
    public static readonly Attribute Muted = new(new Color(0x92, 0x96, 0xA6), Background);
    public static readonly Attribute Error = new(new Color(0xE4, 0x68, 0x76), Background);
}
