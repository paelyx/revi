# Revi

Revi is a terminal code editor for Windows and WezTerm.
Browse the tree on the left and press Enter to edit an existing file on the right.
**Autosave is on by default.** Browsing and previewing files never change them.

## Getting started

Use PowerShell 7 and the .NET SDK specified in [global.json](global.json).
Local builds and CI accept newer stable patches in the same SDK feature band.
Run these commands from the repository root.

```powershell
./run.ps1 .
./run.ps1 .\src\Paelyx.Revi.Host\Program.cs
dotnet test Paelyx.Revi.slnx -c Release
```

With no argument Revi opens the current directory.
It selects `README.md` when present, otherwise the first file by name, opens it in a tab and keeps focus in the tree.
Pass a subdirectory or a file to open it directly.

| Key | Action |
| --- | --- |
| Alt+1 | Focus the file tree at its previous selection |
| Alt+2 | Show Git Changes and focus its previous selection |
| F4 in Git Changes | Open the working file or focus its existing tab |
| Esc in Git Changes | Return to the previous pane and focus |
| Alt+F1 | Expand the path to the active tab, select its file and focus the tree. Dismiss the preview on success |
| ↑ / ↓ | Move between visible files and directories in the tree, or move the caret vertically |
| Ctrl+↑ / Ctrl+↓ | Jump between expanded directories in the tree, stepping onto the adjacent collapsed folder at the edge |
| → | Expand a directory, or move to its first child; move the caret right in the document |
| ← | Collapse an expanded directory, or move to its parent; move the caret left in the document |
| Ctrl+← / Ctrl+→ | Move to the start of the word on the left or the end of the word on the right, skipping whitespace and line breaks |
| Ctrl+Shift+← / Ctrl+Shift+→ | Extend or shrink the selection by word from its original anchor |
| Space | Show a single temporary preview for the selected file while staying in the tree |
| Enter | Toggle expand or collapse on a directory; on a file, dismiss any preview, open or activate its tab and focus the document |
| Ctrl+Alt+← / Ctrl+Alt+→ | Switch to the previous or next open tab |
| Alt+P | Pin or unpin the active tab without moving it. A `+` marks pinned tabs |
| Alt+W | Close the active tab, including a pinned tab. Select its right neighbor if possible |
| Alt+X | Close the other unpinned tabs. Both close commands are disabled during preview |
| Esc | Dismiss any preview in the tree and return focus to the active document |
| PgUp / PgDn | Move one page in the file tree or Git Changes, or scroll the document by one page |
| Home / End | Jump to the top or bottom of the tree or Git Changes, or to the start or end of the current line in the editor |
| Shift + arrows, Home, End or paging keys | Extend or shrink a selection |
| Enter / Tab | Insert a line break or a tab in the editor |
| Backspace / Delete | Remove the selection or one grapheme before / after the caret. At line boundaries join lines |
| Ctrl+C / Ctrl+X / Ctrl+V | Copy or cut the selection, or paste clipboard text as one edit |
| Ctrl+F | Find text in the active document |
| Enter / F3, Shift+Enter / Shift+F3 | While Find is open, go to the next or previous match |
| Esc in Find | Close Find and return to the document |
| Ctrl+Z / Ctrl+Shift+Z | Undo / redo in this tab, including after saving |
| Ctrl+S | Save the active editor immediately, or retry a failed save |
| Ctrl+R | After a save failure, ask before discarding local edits and reloading |
| Alt+E | Go to the file whose save error blocked closing or quitting |
| Ctrl+Q | Close all tabs, including pinned tabs, and return to the shell |

Enter in the tree reuses a ready preview of the selected file. Space on an open file shows the current text,
including local edits. Esc returns to the editor with its own selection, scroll position and history.

Word movement keeps letters, digits and underscores together, including `user_id2` and `camelCase`.
Each punctuation mark or emoji is a separate step. Combining marks stay with their base character.

The editor needs at least 32 columns and 4 rows. Dialogs need 6 rows. When the window is too small,
Revi blocks editing and confirmation until you enlarge it. Ctrl+Q still exits a clean session.

## Find in the active document

Press Ctrl+F in an editor or a read-only text tab. Find uses the entire open document, including
unsaved changes. It never saves or rereads the file. The tree and temporary Space preview have no Find field.

A single-line selection fills the field. Type or paste one line with Ctrl+V. Use Left, Right, Home,
End, Backspace and Delete to edit the query. Find treats punctuation and spaces literally, ignores case
and counts non-overlapping matches. Changing the query starts at the original caret and wraps to the top.

The counter shows the current match and total. Enter or F3 moves forward, Shift+Enter or Shift+F3
moves backward. Both directions wrap. Esc leaves the caret at the start of the current match without
selecting it. An empty query or no matches shows `0/0` and restores the original position and selection.
Editing the query leaves the document's undo history intact.

Ctrl+C copies a visible document selection while Find is open. If a reload finishes while
you type, Find keeps the query and its cursor position and searches the reloaded text.
If a tab is waiting for a save before closing, opening Find in that tab cancels the close
request. The save continues. Other tabs can still close in the background.

## C# highlighting

Revi highlights `.cs` files (case-insensitive) in the editor and Space preview, including read-only files.
The preview of an open tab uses its current text, even during a save or after a save error.
You can read and edit immediately. Text appears in the base color while highlighting runs in the background
and stays readable if parsing fails.

The JetBrains Dark palette distinguishes keywords, directives, strings, characters, numbers and comments.
Method and local function declarations and calls appear in blue. Property and field declarations appear in purple.
Ambiguous references keep the base color. Revi uses the Roslyn C# syntax parser without loading projects
or resolving symbols. Other file types keep their usual colors.

## Saving

Revi edits completely loaded UTF-8 files up to 2 MiB, with or without a BOM.
An edit that would exceed 2 MiB is rejected in full. The limit includes the BOM and line endings.
Files without write access, reparse points and BOM-marked UTF-16/32 text are read-only.
Loading, incomplete, binary, unsupported and oversized files cannot be edited.
Revi preserves the BOM, mixed line endings and the final newline unless edited.
Inserted lines use the most frequent ending, with ties going to the first one encountered.
When an inserted break would merge with a neighboring CR or LF, Revi uses CRLF for that break.
The default for a single line is LF. Tabs occupy up to four cells.

Revi reads `settings.json` at startup. A `portable` file beside the executable selects that directory.
Otherwise set `REVI_CONFIG_DIR` to an absolute directory or use `%APPDATA%\Paelyx\Revi`.
Missing files and omitted fields use these defaults.

```json
{
  "editor": {
    "autoSave": true,
    "autoSaveDelayMs": 1000
  }
}
```

Use a positive integer delay in milliseconds. Invalid settings disable autosave and show a warning.
Correct the file and restart. Revi leaves the settings file untouched.

- **Automatic.** Each edit restarts that tab's timer. Switching tabs, returning to the tree
  or opening Git Changes saves the outgoing document. Terminal focus loss saves all changes if reported by the terminal.
  Closing or quitting waits for the latest changes to the targeted files. Ordinary saves are silent.
- **Manual.** Set `autoSave` to `false`. A `*` marks unsaved tabs. Only Ctrl+S or confirming Save
  in a close dialog writes changes. Multiple modified targets get Save All, Discard All and Cancel.
  Revi waits for pending saves of current revisions before listing unsaved files.
  Use arrows to choose, Enter to confirm and Esc to cancel. PgUp and PgDn page through paths.
  Long relative paths show the filename end. Press Home to see full paths from the start,
  Shift+← or Shift+→ to scroll them and End to return to relative paths.

### If saving fails

A `!` marks the affected tab. Activate it to see the error and path. Revi stops automatic retries
and keeps edits available. Copy the text with Ctrl+C, fix permissions or release a lock, then
retry with Ctrl+S. If another program changed or removed the file, preserve your edits elsewhere
before confirming Ctrl+R. Reload only replaces the buffer after a successful editable read.
Failed saves block closure of the entire group. Changes already saved remain on disk.
An exclamation mark at the edge of the tab bar indicates a hidden tab with a save error.
If you undo all unsaved changes, a failed write no longer prevents closing. After a conflict,
confirm **Close without saving** to leave the external file untouched.

Revi writes and flushes a temporary file in the same directory, compares the current file's SHA-256
with the last loaded or saved bytes, then replaces the existing file. A missing target is never recreated.
Another process can still change the path between the final check and replacement.
Revi never stages, commits or pushes changes.

## Git Changes

Revi uses Git CLI in the background to color files and collapsed directories. Alt+2 shows the
whole worktree, even when you started in a subdirectory or opened a file directly. The tree keeps
its original root. Use Alt+1 to return to it or Alt+F1 to reveal an open file under that root.
Both lists remember their selection, scroll position and expanded groups.

Use ↑ and ↓ to move, or PgUp and PgDn to move by a page of visible rows, including group headings.
Press ← to reach a group heading or collapse it. Press → to expand a group
or enter its first row. Home and End reach the top and bottom of the entire list, skipping collapsed contents.
F4 focuses an existing tab with its unsaved edits or reads the file from disk, even if a preview is open.
Deleted files stay in the list and cannot be recreated with F4. Space leaves the list and any
tree preview unchanged. Esc returns to the previous context.

Blue names indicate modified files and green names indicate added files. The selected path in the
footer shows the same color. Other markers include `D` for deleted, `R` for renamed, `?` for untracked
and `!` for a conflict. Renames show both paths.
Ignored paths appear dim in the tree and stay out of the list. A separate `*` marks unsaved edits
on a listed file. Edits in memory alone never add a row.

Revi reads status with optional Git locks disabled. It refreshes on entry, successful saves and
external changes to files, the index or the branch. During continuous writes, `Updating` indicates
that another refresh is pending. A failed refresh marks the previous result stale.
Without Git or outside a repository, the panel explains why status is unavailable. You can still
browse, edit and save files.

See the [WezTerm benchmark](benchmarks/latency/README.md) to compare navigation and preview latency across Revi builds and Yazi.

## Continuous integration

[CI](.github/workflows/ci.yml) runs on pull requests, pushes to `main`, and manual dispatches. After the Release build and static analysis, the unit and integration suites run in parallel on Windows. To run either suite locally, use the corresponding command.

| Suite | Command |
| --- | --- |
| Unit | `dotnet test tests/Paelyx.Revi.Host.Tests -c Release` |
| Integration | `dotnet test tests/Paelyx.Revi.IntegrationTests -c Release` |

The run summary shows combined coverage. Download the `test-coverage` artifact for the Cobertura XML report.

## Linking pull requests to issues

For issue #42, use a branch such as `feature/42-navigation`. When a pull request from this repository is opened, reopened, or retargeted to `main`, [Automation](.github/workflows/link-issue.yml) adds `Closes #42` if the issue is open and the PR has no closing links. Remove the line before merging partial work.
