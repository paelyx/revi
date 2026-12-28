# Revi

Revi is a lightweight terminal code reader. Planned features include syntax highlighting, fast code navigation, and Git diff review.

The initial host prints a startup message and exits.

## Getting started

Run these commands from the repository root with the .NET 10 SDK and PowerShell 7.

```powershell
./run.ps1
dotnet test Paelix.Revi.slnx -c Release
```

## Continuous integration

[CI](.github/workflows/ci.yml) runs on pull requests, pushes to `main`, and manual dispatches. After the Release build and static analysis, the unit and integration suites run in parallel on Windows. To run either suite locally, use the corresponding command.

| Suite | Command |
| --- | --- |
| Unit | `dotnet test tests/Paelix.Revi.Host.Tests -c Release` |
| Integration | `dotnet test tests/Paelix.Revi.IntegrationTests -c Release` |

The run summary shows combined coverage. Download the `test-coverage` artifact for the Cobertura XML report.

## Linking pull requests to issues

For issue #42, use a branch such as `feature/42-navigation`. When a pull request from this repository is opened, reopened, or retargeted to `main`, [Automation](.github/workflows/link-issue.yml) adds `Closes #42` if the issue is open and the PR has no closing links. Remove the line before merging partial work.
