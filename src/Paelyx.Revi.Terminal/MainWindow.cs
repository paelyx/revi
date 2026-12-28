using System.Globalization;
using System.Text;
using Paelyx.Revi.Application;
using Terminal.Gui.Drawing;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;
using Attribute = Terminal.Gui.Drawing.Attribute;

namespace Paelyx.Revi.Terminal;

internal sealed class MainWindow : Runnable
{
    private readonly ReadingSession _session;

    public MainWindow(ReadingSession session)
    {
        _session = session;
        Title = "Revi";
        CanFocus = false;
        Arrangement = ViewArrangement.Fixed;
        KeyBindings.Clear();
        SetScheme(new Scheme { Normal = TerminalTheme.Text });
        ViewportChanged += (_, _) => session.Scroll(0, Rows);
    }

    public int Rows => Math.Max(1, Viewport.Height - 3);
    public bool CanScrollRight { get; private set; }

    protected override bool OnDrawingContent(DrawContext? context)
    {
        var width = Viewport.Width;
        var height = Viewport.Height;
        if (width < 32 || height < 4)
        {
            Write(0, 0, "Ctrl+Q Quit", width, TerminalTheme.Text);
            return true;
        }

        var left = Math.Max(10, width / 5);
        var right = width - left - 3;
        var treeLine = new string('─', left);
        var codeLine = new string('─', right);
        SetAttribute(TerminalTheme.Frame);
        AddStr(0, 0, $"┌{treeLine}┬{codeLine}┐");
        AddStr(0, height - 2, $"└{treeLine}┴{codeLine}┘");
        for (var y = 1; y <= Rows; y++)
        {
            AddRune(0, y, new Rune('│'));
            AddRune(left + 1, y, new Rune('│'));
            AddRune(width - 1, y, new Rune('│'));
        }

        var name = Path.GetFileName(_session.Root);
        DrawTitle(2, left, name.Length == 0 ? _session.Root : name);
        DrawTitle(left + 3, right, _session.Selected?.Name ?? "Preview");
        DrawTree(left);
        DrawPreview(left + 2, right);
        DrawStatus(width, height - 1);
        return true;
    }

    private void DrawTitle(int x, int width, string title)
    {
        SetAttribute(TerminalTheme.Title);
        AddStr(x, 0, $" {TerminalText.Clip(title, width - 4)} ");
    }

    private void DrawTree(int width)
    {
        var entries = _session.Entries;
        var first = Math.Max(0, _session.SelectedIndex - Rows + 1);
        for (var row = 0; row < Rows && first + row < entries.Count; row++)
        {
            var index = first + row;
            var entry = entries[index];
            var style = entry.IsDirectory ? TerminalTheme.Directory : TerminalTheme.Text;
            if (index == _session.SelectedIndex)
            {
                style = TerminalTheme.Cursor;
                SetAttribute(style);
                FillRect(new(1, row + 1, width, 1), new Rune(' '));
            }

            var prefix = entry.IsDirectory ? " ▸ " : "   ";
            Write(1, row + 1, prefix + entry.Name, width, style);
        }
    }

    private void DrawPreview(int x, int width)
    {
        CanScrollRight = false;
        var preview = _session.Preview;
        var error = _session.DirectoryError ?? preview?.Error;
        var message = error switch
        {
            ReadError.NotFound => "Path not found.",
            ReadError.AccessDenied => "Access denied.",
            ReadError.ReadFailed => "Unable to read this path.",
            ReadError.Binary => "Binary file or unsupported encoding.",
            ReadError.TooLarge => "File exceeds the 2 MiB preview limit.",
            _ when _session.IsLoadingDirectory => "Loading…",
            _ when _session.Selected is null => "No files in this directory.",
            _ when preview is null => "Loading…",
            _ when preview.Lines.Count == 0 => "Empty file.",
            _ => null
        };
        if (message is not null)
        {
            Write(x + 1, 1, message, width - 2, error is null ? TerminalTheme.Muted : TerminalTheme.Error);
            return;
        }

        var lines = preview!.Lines;
        var digits = Math.Max(2, lines.Count.ToString(CultureInfo.InvariantCulture).Length);
        for (var row = 0; row < Rows && _session.FirstLine + row < lines.Count; row++)
        {
            var index = _session.FirstLine + row;
            var number = (index + 1).ToString(CultureInfo.InvariantCulture).PadLeft(digits);
            Write(x + 1, row + 1, number, digits, TerminalTheme.Muted);
            var text = TerminalText.Slice(lines[index], width - digits - 4, _session.FirstColumn, out var clipped);
            CanScrollRight |= clipped;
            SetAttribute(TerminalTheme.Text);
            AddStr(x + digits + 3, row + 1, text);
        }
    }

    private void DrawStatus(int width, int y)
    {
        const string keys = "↑↓ Files   ←→ Pan   PgUp/PgDn Scroll   Ctrl+Q Quit";
        var hints = width >= keys.Length + 16 ? keys : "Ctrl+Q Quit";
        var path = _session.Selected?.Path ?? _session.Root;
        Write(1, y, path, width - hints.Length - 4, TerminalTheme.Text);
        Write(width - hints.Length - 1, y, hints, hints.Length, TerminalTheme.Text);
    }

    private void Write(int x, int y, string text, int width, Attribute style)
    {
        SetAttribute(style);
        AddStr(x, y, TerminalText.Clip(text, width));
    }
}
