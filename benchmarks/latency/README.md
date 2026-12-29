# Navigation and preview latency

Run from the repository root in PowerShell 7 on Windows. Use .NET 10, Python 3 (tested with 3.14), Git, WezTerm and Yazi on PATH. The runner opens a dedicated WezTerm window. Leave it at 293 × 69 and avoid typing in it during the series. Allow about two minutes for a three-program comparison.

```powershell
dotnet build Paelyx.Revi.slnx -c Release
python benchmarks/latency/measure.py
```

## Checking for regressions

Before editing, record the commit and any local changes. Save the whole host output directory so the executable loads the matching dependencies. If work has already started, build the original revision in a separate worktree.

```powershell
git status --short --branch
git rev-parse HEAD
dotnet build Paelyx.Revi.slnx -c Release
if ($LASTEXITCODE) { throw 'Baseline build failed' }
$baseline = Join-Path $PWD "artifacts/baseline-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Force artifacts | Out-Null
Copy-Item -LiteralPath 'src/Paelyx.Revi.Host/bin/Release/net10.0' -Destination $baseline -Recurse
$baseline
```

After editing, run both builds in the same series. Keep the saved executable as the comparison point for the task. Yazi gives independent context. Include the stress series for preview changes.

```powershell
dotnet build Paelyx.Revi.slnx -c Release
if ($LASTEXITCODE) { throw 'Candidate build failed' }
$before = Join-Path $baseline 'Paelyx.Revi.Host.exe'
python benchmarks/latency/measure.py --baseline $before
python benchmarks/latency/measure.py --baseline $before --stress
```

1. Check both runs for all 120 visible repeats in order, ending on `entry-146.txt` with the corresponding preview. The runner fails on missing candidate steps. Inspect preview counts too. A skipped intermediate read is allowed during rapid input, but any displayed result must belong to the current selection.
2. Compare the first press, median and p95 for single steps, repeats, redraw intervals, preview completion and the final preview. Check movement within the viewport and scrolling separately. Compare CPU, process reads, memory and output bytes alongside the number of visible steps.
3. Repeat a noisy or slower series under similar load. Fix reproducible regressions and report both builds' numbers, the recordings directory and any unverified scenarios. Use paired measurements on the same machine. The example timings below are local observations.
4. Exercise changed interactions outside this scenario separately. Use `./run.ps1 .` in WezTerm to check arrows, paging, resizing, Ctrl+Q and the shell cursor and input after exit. For delayed reads, also run the controlled unit tests for changing selection and returning to the same file.

## What the recording measures

The runner adapts the Twyx WezTerm recording method. It creates 320 temporary files with 100 identifiable lines each. Each application runs twice in rotation on the same data. The stress series runs just the Revi builds. Each file numbered 006, 016, 026 and so on contains 2,097,100 bytes. The next two files contain binary data and a payload one byte over the 2 MiB limit respectively. File 146 exercises a large read immediately after scrolling stops.

After startup, the feeder sends 24 Down presses 163 ms apart, one more at 4.2 s, then 120 repeats at 30 Hz after a 250 ms delay. The first press is separate from the other 24 singles. Revi has 66 entry rows here. Repeated movement first scrolls the list at file 67.

Times run from `WriteConsoleInputW` to the end of the matching output frame in `wezterm record`. The parser aligns the clocks with two markers, checks the highlighted file and reads a separate identifier from preview content. It recognizes Revi's selection background, Yazi's reverse video and partial status and preview updates at this size. Check the casts when changing colors, layout, frame boundaries or the fixture. The results exclude hardware input, keyboard encoding and physical display latency. Files are freshly generated with an uncontrolled OS cache.

Each `artifacts/measurements/<series>` directory contains versions, run order, executable paths, Terminal assembly hashes, casts, input timestamps, process samples and per-file results. Reparse with `python benchmarks/latency/report.py artifacts/measurements/<series>`. Summary arrays give median, p95 and maximum. Latencies include only visible positions, so always compare counts. CPU measures process kernel plus user time as a percentage of one logical CPU during repeats and four seconds of settled idle time. Read bytes are logical process I/O during repeats. Memory is the process peak working set and the working set after idle. Short CPU samples can vary with JIT and Windows accounting granularity.

## Windows measurements, 29 December 2026

PowerShell 7.6.11, WezTerm 20261213-151505-e404ea20, .NET SDK 10.0.405, Release defaults. The baseline was the clean build of `1001532` with Terminal.Gui 2.6.0. The table shows median / p95 in milliseconds pooled across two runs per application unless specified.

| Metric | Baseline | Event-driven Revi | Yazi 26.5.6 |
| --- | ---: | ---: | ---: |
| First press, both runs | 57.68 / 84.40 | 0.99 / 0.97 | 2.88 / 2.50 |
| Single step | 47.61 / 73.92 | 0.49 / 0.59 | 2.78 / 3.82 |
| Repeat response | 42.21 / 62.41 | 0.66 / 0.88 | 3.19 / 14.58 |
| Redraw interval | 46.67 / 92.69 | 33.34 / 33.78 | 33.19 / 44.50 |
| Preview | 141.15 / 167.44 | 1.21 / 1.91 | 20.66 / 31.58 |
| Final preview, both runs | 114.44 / 114.38 | 1.18 / 1.17 | 16.99 / 7.72 |
| Visible repeats out of 120, both runs | 81 / 80 | 120 / 120 | 120 / 120 |
| Visible previews out of 145, both runs | 26 / 26 | 145 / 145 | 145 / 145 |
| CPU %, repeats / settled idle | 8.96 / 0.20 | 4.20 / 0.00 | 18.31 / 0.00 |
| Working set MiB, peak / settled | 74.34 / 67.35 | 46.21 / 44.57 | 31.84 / 31.49 |

All six runs reached file 146. The baseline merged many intermediate movements, so its preview distribution covers mostly single presses. Revi's repeat median inside the viewport dropped from 42.21 to 0.46 ms and while scrolling from 42.16 to 0.71 ms. The higher preview count raised logical reads during repeats from 519,095 to 803,760 bytes. Recorded output across the whole input sequence fell from 4.24 to 1.64 MB. Yazi sent 1.20 MB and used less memory. The programs have different layouts and preview implementations.

In the stress series, the baseline showed 86 and 84 repeats. Revi showed all 120 twice, including every corresponding text or error preview. Repeat median / p95 fell from 44.16 / 65.06 to 0.60 / 0.83 ms. The final large file appeared in 2.57 and 2.54 ms, down from 160.08 and 127.72 ms.

## Why this loop

An intermediate experiment raised Terminal.Gui's iteration limit to 500 per second. Repeat median was still 30.31 ms, with 25.36% of a logical CPU during repeats and 2.34% at idle. Twyx customizes Terminal.Gui's input and output via internal APIs. Revi already drew a single custom view and needed no widget hierarchy, so a small Windows adapter covered the current use cases.

[WindowsConsole](../../src/Paelyx.Revi.Terminal/WindowsConsole.cs) waits on console input, including resize events, and the current asynchronous read. The UI drains queued keys before starting a preview. [AnsiFrame](../../src/Paelyx.Revi.Terminal/AnsiFrame.cs) compares fixed regions of each row, erases changed regions and batches output into one synchronized update. A resize invalidates the cache. Wcwidth handles Unicode column widths. This keeps the Windows dependency inside the terminal adapter. Future widgets, text input and other operating systems will need explicit support.
