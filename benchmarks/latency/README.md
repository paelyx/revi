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

After editing, run both builds in the same series. Keep the saved executable as the comparison point for the task. Yazi gives independent context. Include the stress series for preview changes and the Unicode series for text rendering and scrolling.

For a baseline saved from current Revi, pass `--baseline-editor`. This selects manual Space/Enter
preview and the same 30 Unicode editor actions for both builds.

```powershell
dotnet build Paelyx.Revi.slnx -c Release
if ($LASTEXITCODE) { throw 'Candidate build failed' }
$before = Join-Path $baseline 'Paelyx.Revi.Host.exe'
python benchmarks/latency/measure.py --baseline $before --baseline-editor
python benchmarks/latency/measure.py --baseline $before --baseline-editor --stress
python benchmarks/latency/measure.py --baseline $before --baseline-editor --unicode
```

For a read-only viewer with manual preview, replace `--baseline-editor` with `--baseline-manual`.
The viewer receives 20 Unicode actions, including horizontal panning. For a pre-Mode-A viewer
that automatically updates the preview on arrow keys, omit both flags.

```powershell
python benchmarks/latency/measure.py --baseline $before
python benchmarks/latency/measure.py --baseline $before --stress
python benchmarks/latency/measure.py --baseline $before --unicode
```

`--tree` runs only the candidate build (it does not accept a baseline comparison). It checks that Alt+W closes the active file and reveals its neighbor.

```powershell
python benchmarks/latency/measure.py --tree
```

1. Check both runs for all 120 visible repeats in order, reaching `entry-146.txt` with its corresponding preview. The runner fails on missing candidate steps. Inspect preview counts too. A skipped intermediate read is allowed during rapid input. A completed read must only update the preview if it still belongs to the current selection.
2. Compare the first press, median and p95 for single steps, repeats, redraw intervals, preview completion and the final preview. Check movement within the viewport and scrolling separately. Compare CPU, process reads, memory and output bytes alongside the number of visible steps.
3. Repeat a noisy or slower series under similar load. Add `--candidate-first` to swap the two Revi builds and check whether the first pass over fresh files skews the results. Fix reproducible regressions and report both builds' numbers, the recordings directory and any unverified scenarios. Use paired measurements on the same machine. The example timings below are local observations.
4. Exercise changed interactions outside this scenario separately. Use `./run.ps1 .` in WezTerm to check arrows, paging, resizing, Ctrl+Q and the shell cursor and input after exit. For delayed reads, also run the controlled unit tests for changing selection and returning to the same file.

## What the recording measures

The runner adapts the Twyx WezTerm recording method. It creates 320 temporary files with 100 identifiable lines each. Each application runs twice on the same data, reversing the run order on the second pass. Only the default series includes Yazi.

After startup, the feeder sends 24 Down presses 163 ms apart, one more at 4.2 s, then 120 repeats at 30 Hz after a 250 ms delay. The first press is separate from the other 24 singles. Revi has 66 entry rows here. Repeated movement first scrolls the list at file 67.

- In `--stress`, every file numbered 006, 016, 026 and so on contains 2,097,100 bytes. The next two files contain binary data and a payload one byte over the 2 MiB limit respectively. File 146 exercises a large read immediately after scrolling stops.
- In `--unicode`, long lines include tabs, Cyrillic, wide characters, emoji and combining marks. After file 146 the feeder sends 60 Up presses, then five cycles of PgDn, Right, Left and PgUp. The editor adds End and Home before PgUp in each cycle. Right and Left move the caret by one cell. End and Home scroll the long line horizontally. The parser checks all 30 editor steps, including cursor positions, and reports `caret` and `editor_scroll` separately from the older 20-step pan scenario. The report checks the selected names, matching previews and visible text after each page and pan. The extra steps are reported separately from the Down sequence.

`first`, `single`, `repeat` and `up` measure the selection highlight.

- In manual mode (`--baseline-editor`, `--baseline-manual` and candidate runs), moving in the tree keeps the last requested preview intact. `space_preview` and `final_preview` measure the response from `Space` (`final_preview` is file 146), and `enter_open` in `--unicode` measures opening file 086 from `Enter`. In `--stress`, the report checks that the selection moved to files 147 and 148 before each `Space` while the previous preview stayed unchanged.
- In the legacy automatic mode (pre-Mode-A baselines without `--baseline-manual`), `preview`, `final_preview` and `up_preview` measure the corresponding content or error from the arrow key input time.

During a read, Revi keeps the previous text and its own title together for up to 40 ms while the tree moves immediately. The timer never delays a ready preview. `loading` counts frames containing `Loading…` during the Down sequence.

Times run from `WriteConsoleInputW` to the end of the matching output frame in `wezterm record`. The parser aligns the clocks with two markers, checks the highlighted file and reads a separate identifier from preview content. It recognizes Revi's selection background, Yazi's reverse video and partial status and preview updates at this size. Check the casts when changing colors, layout, frame boundaries or the fixture. The results exclude hardware input, keyboard encoding and physical display latency. Files are freshly generated with an uncontrolled OS cache.

Each `artifacts/measurements/<series>` directory contains versions, run order, executable paths, casts, input timestamps, process samples and per-file results. In `versions.json`, `commit` and `dirty` describe the checkout at measurement time. Use `assembly_sha256` to identify the actual Revi DLLs for each build. Reparse with `python benchmarks/latency/report.py artifacts/measurements/<series>`.

Summary arrays give median, p95 and maximum. Latencies include only visible positions, so always compare counts. CPU measures process kernel plus user time as a percentage of one logical CPU during Down repeats and four seconds of settled idle time. Read bytes are logical process I/O during Down repeats. Memory is the process peak working set and the working set after idle. Short CPU samples can vary with JIT and Windows accounting granularity.

## Windows measurements, 29 December 2026

PowerShell 7.6.11, WezTerm 20261213-151505-e404ea20, .NET SDK 10.0.405, Release defaults. The baseline was the clean build of `1001532` with Terminal.Gui 2.6.0. The table shows median / p95 in milliseconds pooled across two runs per application unless specified.

| Metric | Baseline | Event-driven Revi | Yazi 26.5.6 |
| --- | ---: | ---: | ---: |
| First press, both runs | 57.68 / 84.40 | 0.99 / 0.97 | 2.88 / 2.50 |
| Selection, single step | 47.61 / 73.92 | 0.49 / 0.59 | 2.78 / 3.82 |
| Selection, repeat | 42.21 / 62.41 | 0.66 / 0.88 | 3.19 / 14.58 |
| Redraw interval | 46.67 / 92.69 | 33.34 / 33.78 | 33.19 / 44.50 |
| Preview | 141.15 / 167.44 | 1.21 / 1.91 | 20.66 / 31.58 |
| Final preview, both runs | 114.44 / 114.38 | 1.18 / 1.17 | 16.99 / 7.72 |
| Visible repeats out of 120, both runs | 81 / 80 | 120 / 120 | 120 / 120 |
| Visible previews out of 145, both runs | 26 / 26 | 145 / 145 | 145 / 145 |
| CPU %, repeats / settled idle | 8.96 / 0.20 | 4.20 / 0.00 | 18.31 / 0.00 |
| Working set MiB, peak / settled | 74.34 / 67.35 | 46.21 / 44.57 | 31.84 / 31.49 |

All six runs reached file 146. The baseline merged many intermediate movements, so its preview distribution covers mostly single presses. Revi's repeat median inside the viewport dropped from 42.21 to 0.46 ms and while scrolling from 42.16 to 0.71 ms. The higher preview count raised logical reads during repeats from 519,095 to 803,760 bytes. Recorded output across the whole input sequence fell from 4.24 to 1.64 MB. Yazi sent 1.20 MB and used less memory. The programs have different layouts and preview implementations.

In the stress series, the baseline showed 86 and 84 repeats. Revi showed all 120 twice, including every corresponding text or error preview. Repeat median / p95 fell from 44.16 / 65.06 to 0.60 / 0.83 ms. The final large file appeared in 2.57 and 2.54 ms, down from 160.08 and 127.72 ms.

## Follow-up against 02a4034

Two ordinary series alternated which build ran first. Median / p95 in milliseconds across four runs per program on the same machine and versions as above.

| Metric | Revi 02a4034 | Updated Revi | Yazi 26.5.6 |
| --- | ---: | ---: | ---: |
| Selection, single step | 0.52 / 0.73 | 0.30 / 0.39 | 3.09 / 4.48 |
| Selection, repeat | 0.64 / 1.08 | 0.27 / 0.39 | 3.60 / 15.22 |
| Ready preview | 1.52 / 6.75 | 0.72 / 1.67 | 21.25 / 31.73 |

Both Revi builds showed all 480 repeats and 580 previews. The first run on freshly generated files tended to have slower previews. Updated Revi's per-run preview medians ranged from 0.60 to 1.40 ms. Its median settled working set rose from 44.52 to 45.50 MiB.

The original event-driven build wrote the whole screen through a buffered text writer on startup and rewrote the preview twice on each move. Revi now writes each update through `WriteConsoleW` and keeps the previous preview intact during a short read. In the first paired run on ordinary text, the number of loading messages fell from 145 to zero per pass. The selection and content still produced two separate frames. Output fell from 1,638,655 to 1,558,180 bytes per pass.

The reader validates UTF-8 and indexes line starts in the snapshot. Only requested lines are decoded. Files with lines longer than 4 KiB and BOM-marked UTF-16/32 files are decoded in the background in full. In the paired stress series, p95 preview latency fell from 9.87 to 2.14 ms and the mean of the two peak working sets fell from 63.53 to 40.69 MiB. Both builds showed every selection and preview.

Across two Unicode series (four runs per build), reversing direction kept the visible list in place. The median Up selection frame shrank from 4,976 to 298 bytes, with median response falling from 0.71 to 0.23 ms. Median paging and horizontal panning fell from 2.33 and 2.37 ms to 1.06 ms each. Individual preview times varied with run order and machine load.

## Why this loop

An intermediate experiment raised Terminal.Gui's iteration limit to 500 per second. Repeat median was still 30.31 ms, with 25.36% of a logical CPU during repeats and 2.34% at idle. Twyx customizes Terminal.Gui's input and output via internal APIs. Revi already drew a single custom view and needed no widget hierarchy, so a small Windows adapter covered the current use cases.

[WindowsConsole](../../src/Paelyx.Revi.Terminal/WindowsConsole.cs) waits on console input, including resize events, and the current asynchronous read. The UI processes bounded batches of input records and checks completed operations and autosave timers between batches. [AnsiFrame](../../src/Paelyx.Revi.Terminal/AnsiFrame.cs) compares fixed regions of each row, erases changed regions and batches output into one synchronized update. A resize invalidates the cache. Wcwidth handles Unicode column widths. This keeps the Windows dependency inside the terminal adapter. Future widgets, text input and other operating systems will need explicit support.
