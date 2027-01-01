using Paelyx.Revi.Application;

namespace Paelyx.Revi.Terminal;

internal static class TerminalTheme
{
    public const string Background = "\e[48;2;24;22;22m";
    public const string Selection = "\e[48;2;65;68;92m";
    public const string Match = "\e[48;2;34;63;67m";
    public const string CurrentMatch = "\e[48;2;98;65;25m";
    public const string Frame = "\e[38;2;70;68;81m";
    public const string Title = "\e[38;2;168;172;188m";
    public const string Text = "\e[38;2;224;224;232m";
    public const string PreviewBanner = "\e[38;2;214;201;144m";
    public const string Directory = "\e[38;2;214;201;144m";
    public const string Muted = "\e[38;2;146;150;166m";
    public const string Error = "\e[38;2;228;104;118m";

    public const string Code = "\e[38;2;188;190;196m";

    public static string GitColor(char marker, string fallback = Text) => marker switch
    {
        'M' or 'T' => "\e[38;2;102;172;246m",
        'A' => "\e[38;2;145;212;119m",
        '?' => "\e[38;2;209;121;126m",
        'D' => "\e[38;2;163;161;172m",
        'R' or 'C' => "\e[38;2;74;200;184m",
        '!' => "\e[38;2;255;85;91m",
        'I' => Muted,
        _ => fallback
    };

    public static string Foreground(HighlightKind kind) => kind switch
    {
        HighlightKind.Keyword or HighlightKind.Directive => "\e[38;2;207;142;109m",
        HighlightKind.Comment or HighlightKind.LineComment => "\e[38;2;122;126;133m",
        HighlightKind.StringLiteral or HighlightKind.Character => "\e[38;2;106;171;115m",
        HighlightKind.Number => "\e[38;2;42;172;184m",
        HighlightKind.Method => "\e[38;2;87;170;247m",
        HighlightKind.Member => "\e[38;2;199;125;187m",
        HighlightKind.Local => Code,
        _ => Code
    };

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
