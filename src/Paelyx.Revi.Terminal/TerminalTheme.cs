namespace Paelyx.Revi.Terminal;

internal static class TerminalTheme
{
    public const string Background = "\e[48;2;24;22;22m";
    public const string Frame = "\e[38;2;70;68;81m";
    public const string Title = "\e[38;2;168;172;188m";
    public const string Text = "\e[38;2;224;224;232m";
    public const string PreviewBanner = "\e[38;2;214;201;144m";
    public const string Directory = "\e[38;2;214;201;144m";
    public const string Muted = "\e[38;2;146;150;166m";
    public const string Error = "\e[38;2;228;104;118m";

    public static readonly (string Start, string End) Cursor = Rounded("200;192;147");
    public static readonly (string Start, string End) InactiveCursor = Rounded("54;52;62", Text);
    public static readonly (string Start, string End) InactiveTab = Rounded("39;37;43", Muted);

    // Each Powerline end occupies one cell on the surrounding background.
    private static (string Start, string End) Rounded(string fill, string? text = null)
    {
        // Reverse video uses the pane background as the text color without resending both colors.
        var edge = $"\e[38;2;{fill}m";
        var start = text is null ? "\e[7m" : $"{text}\e[48;2;{fill}m";
        var end = text is null ? "\e[27m" : Background + edge;
        return ($"{edge}\uE0B6{start}", $"{end}\uE0B4");
    }
}
