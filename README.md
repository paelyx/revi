# Revi

Revi is a read-only terminal code reader for Windows and WezTerm.
Browse files on the left and read the selected file on the right.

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
It selects `README.md` when present, otherwise the first file by name.
Only the top level is shown. Pass a subdirectory or a file to open it directly.

| Key | Action |
| --- | --- |
| ↑ / ↓ | Preview the previous or next file |
| ← / → | Scroll long lines horizontally |
| PgUp / PgDn | Scroll the preview by one page |
| Ctrl+Q | Return to the shell |

Previews support UTF-8 and BOM-marked Unicode text up to 2 MiB.
Binary files, unsupported encodings and larger files show a message.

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
