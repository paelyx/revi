# Paelyx.Revi

Revi is a lightweight terminal code editor for Windows, PowerShell 7 and WezTerm. Browsing and previewing must never write files. Save only explicitly edited, fully loaded existing UTF-8 documents through the version-checked replacement path. Keep the Git index and history unchanged.

## Before every task

When the local, Git-ignored `.ai/docs/` directory is available, list it recursively and read every Markdown file in full before planning, editing or reviewing. Start with `.ai/docs/AGENTS.md`.

## Before making changes

Read `README.md`, `Paelyx.Revi.slnx` and the relevant project files. When available, consult the local `.ai/mvp/Revi-MVP.md` and the brief for the current task. Keep local planning files out of Git.

## Architecture

The initial solution contains the host and two test projects. Add the planned components as their use cases arrive.

- `Paelyx.Revi.Host` parses startup arguments and wires the adapters together in `Program.cs`.
- `Paelyx.Revi.Application` owns the session, navigation, editor history, save decisions and tab rules. Define ports next to the use cases that need them. Keep the core independent of terminal libraries, disk I/O and Git implementations.
- `Paelyx.Revi.FileSystem` reads directories and files, safely replaces edited documents and translates failures into typed application errors.
- `Paelyx.Revi.Terminal` maps input to commands, renders session state and restores the terminal on exit.

Each adapter references only `Application` among Revi projects. Keep shared build settings in `src/Directory.Build.props` and `tests/Directory.Build.props`. Follow `.editorconfig` and give each top-level C# type its own file.

## Terminal behavior

Use English for UI messages and preserve paths and user input verbatim. Keep navigation responsive during reads, highlighting and Git queries. Ignore stale preview results, including errors, even when the user returns to the same file.

Use the rounded styles from [TerminalTheme](src/Paelyx.Revi.Terminal/TerminalTheme.cs) for every tab and for the selected row in trees, lists and dialogs across all modules. Use `Cursor` for the selected row or active tab when its pane has focus, `InactiveCursor` when it loses focus, and `InactiveTab` for all other tabs. Reserve one terminal cell per edge before clipping or padding the content, then wrap it with the style's `Start` and `End`. Keep the half-radius corners for WezTerm, the Powerline fallback and ANSI styling in `TerminalTheme`.

For interactive changes, check keyboard navigation and cursor restoration in WezTerm.

For any change that can affect input, navigation, rendering or preview latency, follow the [responsiveness regression check](benchmarks/latency/README.md#checking-for-regressions). Save a Release baseline before editing, compare both builds in the same WezTerm series, and report the measurements and recording directory. Include the stress run for preview changes and measure affected interactions outside the benchmark separately. Fix reproducible slowdowns, missing steps and stale previews before marking the task complete.

## Verification

Run `dotnet test Paelyx.Revi.slnx -c Release` from the repository root. Use `./run.ps1` for a manual startup check.

- Use `Paelyx.Revi.Host.Tests` for unit tests and `Paelyx.Revi.IntegrationTests` for process, filesystem and Git scenarios.
- Write tests in English. Use other languages when testing localized input or file names.
- For filesystem and Git tests, create fixtures under a fresh `Directory.CreateTempSubdirectory()`. Limit cleanup to that directory and avoid following symlinks or junctions.
