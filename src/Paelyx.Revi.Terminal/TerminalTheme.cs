namespace Paelyx.Revi.Terminal;

internal static class TerminalTheme
{
    public const string Background = "\e[48;2;24;22;22m";
    public const string Selection = "\e[48;2;65;68;92m";
    public const string Frame = "\e[38;2;70;68;81m";
    public const string Title = "\e[38;2;168;172;188m";
    public const string Text = "\e[38;2;224;224;232m";
    public const string PreviewBanner = "\e[38;2;214;201;144m";
    public const string Directory = "\e[38;2;214;201;144m";
    public const string Muted = "\e[38;2;146;150;166m";
    public const string Error = "\e[38;2;228;104;118m";

    private static readonly bool UseMasks = Environment.GetEnvironmentVariable("TERM_PROGRAM") == "WezTerm";
    private static readonly string Left = UseMasks ? Mask("EdgeLeft.png") : "\uE0B6";
    private static readonly string Right = UseMasks ? Mask("EdgeRight.png") : "\uE0B4";

    public static readonly (string Start, string End) Cursor = Rounded("200;192;147");
    public static readonly (string Start, string End) InactiveCursor = Rounded("54;52;62", Text);
    public static readonly (string Start, string End) InactiveTab = Rounded("39;37;43", Muted);

    // Paint a cell, then overlay its corners in the pane background color (5 px radius at 10 x 22).
    private static string Mask(string name)
    {
        using var stream = typeof(TerminalTheme).Assembly.GetManifestResourceStream(typeof(TerminalTheme), name)
            ?? throw new InvalidOperationException($"Missing edge mask: {name}");
        var png = new byte[stream.Length];
        stream.ReadExactly(png);
        return $" \e[D\e]1337;File=inline=1;width=1;height=1;preserveAspectRatio=0:{Convert.ToBase64String(png)}\a";
    }

    private static (string Start, string End) Rounded(string fill, string? text = null)
    {
        var edge = $"\e[38;2;{fill}m";
        // Reverse video uses the pane background as the text color without resending both colors.
        if (text is null)
            return UseMasks ? (edge + "\e[7m" + Left, Right + "\e[27m") : (edge + Left + "\e[7m", "\e[27m" + Right);

        var start = $"{text}\e[48;2;{fill}m";
        return UseMasks ? (start + Left, Right + Background) : (edge + Left + start, Background + edge + Right);
    }
}
