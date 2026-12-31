namespace Paelyx.Revi.Terminal;

internal interface IClipboard
{
    bool Copy(string text);
    string? Paste();
}
