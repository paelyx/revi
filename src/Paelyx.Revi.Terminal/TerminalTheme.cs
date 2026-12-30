namespace Paelyx.Revi.Terminal;

internal static class TerminalTheme
{
    public const string Background = "\e[48;2;24;22;22m";
    public const string Frame = "\e[38;2;70;68;81m";
    public const string Title = "\e[38;2;168;172;188m";
    public const string Text = "\e[38;2;224;224;232m";
    public const string Cursor = "\e[38;2;24;22;22m\e[48;2;200;192;147m";
    public const string InactiveCursor = "\e[38;2;224;224;232m\e[48;2;54;52;62m";
    public const string ActiveTab = "\e[38;2;24;22;22m\e[48;2;200;192;147m";
    public const string ActiveTabUnfocused = "\e[38;2;224;224;232m\e[48;2;54;52;62m";
    public const string PreviewBanner = "\e[38;2;214;201;144m";
    public const string Directory = "\e[38;2;214;201;144m";
    public const string Muted = "\e[38;2;146;150;166m";
    public const string Error = "\e[38;2;228;104;118m";
}
