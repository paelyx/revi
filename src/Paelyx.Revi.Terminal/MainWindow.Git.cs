using Paelyx.Revi.Application;

namespace Paelyx.Revi.Terminal;

internal sealed partial class MainWindow
{
    private int _changesFirst;
    private int ChangesHeaderRows => session.Changes.Snapshot is not null && Rows > 1 ? 1 : 0;
    private int ChangesPageSize => Rows - ChangesHeaderRows;

    private bool HandleChanges(ConsoleKeyInfo key) => key.Modifiers == 0 && key.Key switch
    {
        ConsoleKey.UpArrow => session.MoveChange(-1),
        ConsoleKey.DownArrow => session.MoveChange(1),
        ConsoleKey.PageUp => session.MoveChange(-ChangesPageSize),
        ConsoleKey.PageDown => session.MoveChange(ChangesPageSize),
        ConsoleKey.LeftArrow => session.NavigateChange(false),
        ConsoleKey.RightArrow => session.NavigateChange(true),
        ConsoleKey.F4 => session.OpenChange(),
        ConsoleKey.Escape => session.EscapeChanges(),
        _ => false
    };

    private static string GroupName(GitGroup group) => group == GitGroup.Unversioned ? "Unversioned Files" : group.ToString();

    private string ChangesPath()
    {
        var list = session.Changes;
        if (list.Selected is { } file)
            return file.Change.OriginalPath is null ? file.Change.Path : file.Label;
        return list.SelectedIndex < 0 ? ChangesMessage() : GroupName(list.Row(list.SelectedIndex).Group);
    }

    private string ChangesHints(int width)
    {
        var list = session.Changes;
        var action = list.SelectedIndex < 0 ? "" : list.Selected is not null ? "F4 Edit" :
            list.Expanded(list.Row(list.SelectedIndex).Group) ? "← Collapse" : "→ Expand";
        var hints = action.Length == 0 ? "Alt+1 Tree   Esc Back" : $"↑↓ Move   {action}   Alt+1 Tree   Esc Back";
        if (hints.Length <= width)
            return hints;
        var shortHints = action + "   Esc Back";
        return action.Length != 0 && shortHints.Length <= width ? shortHints : "Esc Back";
    }

    private string ChangesMessage() => session.Changes.State switch
    {
        GitState.Loading => "Loading Git status…",
        GitState.Clean => "Working tree clean.",
        GitState.OutsideRepository => "Not a Git repository.",
        GitState.Unavailable => "Git unavailable.",
        GitState.Failed when session.Changes.IsStale => "Stale · Git refresh failed.",
        GitState.Failed => "Git refresh failed.",
        _ => ""
    };

    private void DrawChanges(int width)
    {
        var list = session.Changes;
        var title = width >= 23 ? "Git Changes   Alt+2" : width >= 15 ? "Git Changes" : "Git";
        var focused = !Dialog && session.Focus == SessionFocus.Changes;
        var style = focused ? TerminalTheme.Directory : TerminalTheme.Title;
        _frame.Write(0, 0, width + 2, $"{TerminalTheme.Frame}┌{Title(title, width, style)}┬");

        var header = ChangesHeaderRows;
        if (header != 0 && list.Snapshot is { } snapshot)
        {
            var branch = snapshot.Branch ?? $"HEAD detached at {snapshot.Head?[..Math.Min(8, snapshot.Head.Length)]}";
            if (snapshot.Head is null)
                branch += " (no commits)";
            if (list.IsStale)
                branch = ChangesMessage() + "  " + branch;
            var color = list.IsStale ? TerminalTheme.Error : TerminalTheme.Muted;
            _frame.Write(1, 1, width, color + TerminalText.Clip(" " + branch, width));
        }

        var height = ChangesPageSize;
        var selected = Math.Max(0, list.SelectedIndex);
        _changesFirst = Math.Clamp(_changesFirst, Math.Max(0, selected - height + 1), selected);
        _changesFirst = Math.Min(_changesFirst, Math.Max(0, list.RowCount - height));
        for (var row = 0; row < height; row++)
        {
            var index = _changesFirst + row;
            var output = "";
            if (index < list.RowCount)
                output = ChangeRow(index, width, focused);
            else if (index == 0)
                output = (list.State == GitState.Failed ? TerminalTheme.Error : TerminalTheme.Muted)
                    + TerminalText.Clip(" " + ChangesMessage(), width);
            _frame.Write(1, header + row + 1, width, output);
        }
    }

    private string ChangeRow(int index, int width, bool focused)
    {
        var list = session.Changes;
        var (group, file) = list.Row(index);
        var cells = width - 2;
        string text;
        string color;
        if (file is null)
        {
            var arrow = list.Expanded(group) ? "▾" : "▸";
            var count = $" ({list.Snapshot!.Files(group).Count})";
            text = TerminalText.Clip($"{arrow} {GroupName(group)}", cells - count.Length) + TerminalText.Clip(count, cells);
            color = TerminalTheme.Directory;
        }
        else
        {
            var change = file.Change;
            var marker = change.Conflict ? "! " : $"{StatusLetter(change.Index)}{StatusLetter(change.WorkTree)}";
            var prefix = marker + (session.IsModified(file.FullPath) ? '*' : ' ');
            text = prefix + TerminalText.ClipPath(file.Label, cells - prefix.Length);
            color = TerminalTheme.GitColor(change.Marker);
        }

        if (index != list.SelectedIndex)
            return color + " " + text;
        var cursor = focused ? TerminalTheme.Cursor : TerminalTheme.InactiveCursor;
        return cursor.Start + text + new string(' ', Math.Max(0, cells - TerminalText.Cell(text, text.Length))) + cursor.End;
    }

    private static char StatusLetter(char status) => status is '.' or 'M' or 'A' ? ' ' : status;
}
