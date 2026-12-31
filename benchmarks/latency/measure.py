"""Measure selection and preview latency in a dedicated Windows WezTerm session."""
import argparse
import ctypes as c
import hashlib
import json
import os
from pathlib import Path
import shutil
import struct
import subprocess as sp
import sys
import tempfile
import time
import uuid

ROOT = Path(__file__).resolve().parents[2]
HOST = ROOT / "src/Paelyx.Revi.Host/bin/Release/net10.0/Paelyx.Revi.Host.exe"
kernel = c.WinDLL("kernel32", use_last_error=True)
kernel.GetStdHandle.restype = c.c_void_p


def fixture(data, stress, unicode):
    data.mkdir(parents=True)
    for i in range(1, 321):
        path = data / f"entry-{i:03}.txt"
        lines = [f"Preview {i:03} line {n:03} - reading a sample document in the terminal." for n in range(1, 101)]
        if unicode:
            lines = [line + "\tКомментарий — 界 👩‍💻 e\u0301  " * 9 for line in lines]
        content = "\r\n".join(lines).encode()
        if stress:
            if i % 10 == 6:
                content = (content + b"\r\n") * 313  # Just below 2 MiB, including the final file.
            elif i % 10 == 7:
                content = b"\0binary"
            elif i % 10 == 8:
                content = bytes(2 * 1024 * 1024 + 1)
        path.write_bytes(content)


def tree_fixture(data):
    data.mkdir(parents=True)
    (data / "README.md").write_text("Root readme line 001\r\nRoot readme line 002\r\n", encoding="utf8")
    for b in range(1, 6):
        branch = data / f"dir-{b:02}"
        branch.mkdir()
        for f in range(1, 121):
            lines = [f"Branch {b:02} file {f:03} line {n:03} - sample tree document." for n in range(1, 41)]
            (branch / f"file-{f:03}.txt").write_text("\r\n".join(lines), encoding="utf8")


def series(baseline, stress, unicode, tree, candidate_first, baseline_manual, baseline_editor):
    folder = ROOT / "artifacts/measurements" / uuid.uuid4().hex[:12]
    folder.mkdir(parents=True)
    print(folder, flush=True)
    apps = {}
    if baseline and not tree:
        apps["baseline"] = str(baseline.resolve(strict=True))
    apps["revi"] = str(HOST.resolve(strict=True))
    if not stress and not unicode and not tree:
        apps["yazi"] = shutil.which("yazi")
    versions = {exe: sp.check_output([exe, "--version"], text=True).strip()
                for exe in ("wezterm", "dotnet", "pwsh", "yazi") if exe != "yazi" or "yazi" in apps}
    versions["stress"] = stress
    versions["unicode"] = unicode
    versions["tree"] = tree
    versions["baseline_manual"] = baseline_manual or baseline_editor
    versions["baseline_editor"] = baseline_editor
    versions["commit"] = sp.check_output(["git", "rev-parse", "HEAD"], cwd=ROOT, text=True).strip()
    versions["dirty"] = bool(sp.check_output(["git", "status", "--porcelain"], cwd=ROOT))
    versions["assembly_sha256"] = {
        app: {dll.name: hashlib.sha256(dll.read_bytes()).hexdigest()
              for dll in sorted(Path(exe).parent.glob("Paelyx.Revi.*.dll"))}
        for app, exe in apps.items() if app != "yazi"}
    order = list(apps)
    if baseline and candidate_first and not tree:
        order[:2] = ["revi", "baseline"]
    versions["runs"] = order + order[::-1]
    versions["apps"] = apps
    with tempfile.TemporaryDirectory(prefix="revi-bench-") as tmp:
        data = Path(tmp) / "fixture/data"
        if tree:
            tree_fixture(data)
        else:
            fixture(data, stress, unicode)
        versions["data_dir"] = str(data)
        (folder / "versions.json").write_text(json.dumps(versions, indent=2))
        sp.run(["wezterm", "--config", "initial_cols=293", "--config", "initial_rows=69",
                "start", "--always-new-process", "--", sys.executable, __file__,
                "--record", str(folder)], check=True)
    sp.run([sys.executable, Path(__file__).with_name("report.py"), folder], check=True)


def record(folder):
    versions = json.loads((folder / "versions.json").read_text())
    supports_output = "-o," in sp.check_output(["wezterm", "record", "--help"], text=True)
    for i, app in enumerate(versions["runs"], 1):
        prefix = folder / f"{app}-{i}"
        flags = []
        if versions.get("unicode"):
            flags.append("--unicode")
        if versions.get("stress"):
            flags.append("--stress")
        if versions.get("tree"):
            flags.append("--tree")
        if app == "revi" or (app == "baseline" and versions.get("baseline_manual")):
            flags.append("--manual")
        if app == "revi" or (app == "baseline" and versions.get("baseline_editor")):
            flags.append("--editor")
        cast = prefix.with_suffix(".cast")
        command = ["--cwd", versions["data_dir"], "--", sys.executable, __file__,
                   "--feed", str(prefix), versions["apps"][app], *flags]
        if supports_output:
            sp.run(["wezterm", "record", "-o", str(cast), *command], check=True)
        else:
            # WezTerm 20240203 always chooses a random name in the OS temp directory.
            with tempfile.TemporaryDirectory(dir=folder) as tmp:
                sp.run(["wezterm", "record", *command], env=dict(os.environ, TMP=tmp, TEMP=tmp), check=True)
                recording, = Path(tmp).glob("wezterm-recording-*.cast.txt")
                shutil.copyfile(recording, cast)
        if not prefix.with_suffix(".json").exists():
            raise RuntimeError(f"No data for {prefix}")


def key(vk=40, scan=80, char=0, flags=256):
    handle = c.c_void_p(kernel.GetStdHandle(-10))
    data = b"".join(struct.pack("<HHIHHHHI", 1, 0, down, 1, vk, scan, char, flags)
                    for down in (1, 0))
    n = c.c_ulong()
    stamp = time.perf_counter()
    if not kernel.WriteConsoleInputW(handle, data, 2, c.byref(n)) or n.value != 2:
        raise c.WinError(c.get_last_error())
    return stamp


def sample(process):
    handle = c.c_void_p(int(process._handle))
    times = (c.c_uint64 * 4)()
    io = (c.c_uint64 * 6)()
    if not kernel.GetProcessTimes(handle, *(c.byref(times, i * 8) for i in range(4))):
        raise c.WinError(c.get_last_error())
    if not kernel.GetProcessIoCounters(handle, c.byref(io)):
        raise c.WinError(c.get_last_error())
    return time.perf_counter(), (times[2] + times[3]) / 10_000_000, io[3]


def working_set(process):
    # PROCESS_MEMORY_COUNTERS starts with two DWORDs followed by eight SIZE_T values.
    counters = c.create_string_buffer(8 + 8 * c.sizeof(c.c_size_t))
    if not kernel.K32GetProcessMemoryInfo(c.c_void_p(int(process._handle)), counters, c.sizeof(counters)):
        raise c.WinError(c.get_last_error())
    return struct.unpack_from("@NN", counters, 8)


def marker(name):
    print(f"\033]2;BENCH{name}\007", end="", flush=True)
    return time.perf_counter()


def until(stamp):
    time.sleep(max(0, stamp - time.perf_counter()))


def extra_keys_auto():
    # Reverse within the viewport, then exercise the last page and horizontal panning.
    commands = [(38, 72)] * 60 + [(34, 81), (39, 77), (37, 75), (33, 73)] * 5
    stamps = []
    for vk, scan in commands:
        stamps.append(key(vk, scan))
        until(stamps[-1] + (1/30 if vk == 38 else .1))
    return stamps


def feed_tree(prefix, exe):
    start = time.perf_counter()
    p = sp.Popen([exe])
    try:
        until(start + 2.5)
        if p.poll() is not None:
            raise RuntimeError(f"{exe} exited during startup ({p.returncode})")
        a = marker(0)
        time.sleep(.12)

        # Startup selects README.md (row 5). Move up 5 rows to dir-01 (row 0).
        for _ in range(5):
            t = key(38, 72)
            until(t + .05)
        time.sleep(.1)

        # Expand 4 wide branches (120 files each) sequentially, measuring each expand.
        expands = []
        for b in range(1, 5):
            t = key(39, 77)  # Right -> expand dir-0b
            expands.append({"branch": b, "stamp": t})
            until(t + .35)
            if b < 4:
                # Move past all 120 children + 1 to reach dir-0(b+1)
                for _ in range(121):
                    mt = key(40, 80)
                    until(mt + .008)
                time.sleep(.1)

        # Currently on dir-04 (expanded, 4 wide branches at rows 0, 121, 242, 363).
        # Hold Ctrl+Up / Ctrl+Down at 30 Hz across 120-file gaps (5 cycles = 30 jumps).
        busy = [sample(p)]
        branch_jumps = []
        jump_start = time.perf_counter() + .05
        step = 0
        for _ in range(5):
            for target in (3, 2, 1):
                until(jump_start + step / 30)
                t = key(38, 72, 0, 264)  # Ctrl+Up
                branch_jumps.append({"target": target, "stamp": t})
                step += 1
            for target in (2, 3, 4):
                until(jump_start + step / 30)
                t = key(40, 80, 0, 264)  # Ctrl+Down
                branch_jumps.append({"target": target, "stamp": t})
                step += 1
        until(branch_jumps[-1]["stamp"] + .15)
        busy.append(sample(p))
        time.sleep(.2)

        # Enter dir-04 -> file-001.txt, press Space to preview
        key(39, 77)
        time.sleep(.1)
        space_stamp = key(32, 57, 32, 0)
        until(space_stamp + .3)

        # Move to file-002.txt, press Enter to open tab & focus document
        key(40, 80)
        time.sleep(.1)
        enter_stamp = key(13, 28, 13, 0)
        until(enter_stamp + .3)

        # Press Alt+1 to return to tree, move up to file-001.txt, Space preview, then Esc back to file-002.txt
        key(49, 2, 0, 2)  # Alt+1
        time.sleep(.1)
        key(38, 72)
        time.sleep(.1)
        space2_stamp = key(32, 57, 32, 0)
        until(space2_stamp + .3)
        esc_stamp = key(27, 1, 27, 0)
        until(esc_stamp + .3)

        # Open file-003.txt so tabs are [README.md, file-002.txt, file-003.txt], then measure Ctrl+Alt+Left/Right and Alt+W
        alt1_after_esc = key(49, 2, 0, 2)  # Alt+1
        time.sleep(.1)
        key(40, 80); time.sleep(.08)  # file-002.txt
        key(40, 80); time.sleep(.08)  # file-003.txt
        key(13, 28, 13, 0)            # Enter -> open file-003.txt
        time.sleep(.3)

        # Ctrl+Alt+Left -> file-002.txt (flags: LEFT_CTRL 0x08 | LEFT_ALT 0x02 | ENHANCED 0x100 = 266)
        tab_switch_left = key(37, 75, 0, 266)
        until(tab_switch_left + .25)
        # Ctrl+Alt+Right -> file-003.txt
        tab_switch_right = key(39, 77, 0, 266)
        until(tab_switch_right + .25)
        # Alt+W -> close file-003.txt -> activates left neighbor file-002.txt (VK_W = 87, scan = 17, LEFT_ALT = 2)
        tab_close = key(87, 17, 0, 2)
        until(tab_close + .25)

        b_mark = marker(1)
        time.sleep(.3)
        steady = [sample(p)]
        time.sleep(2)
        steady.append(sample(p))
        peak, settled = working_set(p)
        key(81, 16, 17, 8)  # Ctrl+Q
        p.wait(timeout=4)
    finally:
        if p.poll() is None:
            p.kill()
            p.wait()
    payload = dict(
        exe=exe, mode="tree", markers=[a, b_mark], busy=busy, steady=steady, exit=p.returncode,
        peak_bytes=peak, settled_bytes=settled, expands=expands, branch_jumps=branch_jumps,
        space=space_stamp, enter=enter_stamp, space2=space2_stamp, esc=esc_stamp,
        alt1_after_esc=alt1_after_esc,
        tab_switch_left=tab_switch_left, tab_switch_right=tab_switch_right, tab_close=tab_close,
    )
    prefix.with_suffix(".json").write_text(json.dumps(payload, indent=2))


def feed(prefix, exe, unicode, stress, manual, editor):
    start = time.perf_counter()
    p = sp.Popen([exe])
    try:
        until(start + 2.5)
        if p.poll() is not None:
            raise RuntimeError(f"{exe} exited during startup ({p.returncode})")
        a = marker(0)
        keys = []
        for i in range(24):
            until(a + .12 + i * .163)
            keys.append(key())
        until(a + .12 + 4.2)
        keys.append(key())
        until(keys[-1] + .24)
        busy = [sample(p)]
        for i in range(120):
            until(keys[24] + .25 + i / 30)
            keys.append(key())
        until(keys[-1] + .12)
        busy.append(sample(p))
        until(keys[-1] + .6)

        preview_triggers = []
        stress_moves = []
        extra = []
        up_keys = []
        open_trigger = None
        page_keys = []

        if manual:
            # Explicit Space on 146 to measure preview latency in Mode A.
            t = key(32, 57, 32, 0)
            preview_triggers.append({"file": 146, "stamp": t})
            until(t + (.4 if stress else .3))
            if stress:
                for file_num in (147, 148):
                    mt = key(40, 80)
                    stress_moves.append({"file": file_num, "stamp": mt})
                    until(mt + .12)
                    pt = key(32, 57, 32, 0)
                    preview_triggers.append({"file": file_num, "stamp": pt})
                    until(pt + .35)
            elif unicode:
                for _ in range(60):
                    t = key(38, 72)
                    up_keys.append(t)
                    until(t + 1/30)
                until(up_keys[-1] + .15)
                ot = key(13, 28, 13, 0)  # Enter on 086
                open_trigger = {"file": 86, "stamp": ot}
                until(ot + .35)
                cycle = [(34, 81), (39, 77), (37, 75)]
                if editor:
                    cycle.extend([(35, 79), (36, 71)])  # End and Home force horizontal scrolling.
                for vk, scan in (cycle + [(33, 73)]) * 5:
                    pt = key(vk, scan)
                    page_keys.append(pt)
                    until(pt + .1)
                until(page_keys[-1] + .6)
        elif unicode:
            extra = extra_keys_auto()
            until(extra[-1] + .6)

        b = marker(1)
        time.sleep(.5)
        steady = [sample(p)]
        time.sleep(4)
        steady.append(sample(p))
        peak, settled = working_set(p)
        if prefix.name.startswith("yazi"):
            key(81, 16, 113, 0)
        else:
            key(81, 16, 17, 8)
        p.wait(timeout=4)
    finally:
        if p.poll() is None:
            p.kill()
            p.wait()
    payload = dict(
        exe=exe, mode="manual" if manual else "auto", keys=keys, markers=[a, b],
        steady=steady, busy=busy, exit=p.returncode, peak_bytes=peak, settled_bytes=settled,
        extra=extra, preview_triggers=preview_triggers, stress_moves=stress_moves,
        up_keys=up_keys, open_trigger=open_trigger, page_keys=page_keys, editor=editor,
    )
    prefix.with_suffix(".json").write_text(json.dumps(payload, indent=2))


if __name__ == "__main__":
    if sys.argv[1:2] == ["--feed"]:
        flags = set(sys.argv[4:])
        if "--tree" in flags:
            feed_tree(Path(sys.argv[2]), sys.argv[3])
        else:
            feed(Path(sys.argv[2]), sys.argv[3], "--unicode" in flags, "--stress" in flags, "--manual" in flags, "--editor" in flags)
    elif sys.argv[1:2] == ["--record"]:
        record(Path(sys.argv[2]))
    else:
        parser = argparse.ArgumentParser(description=__doc__)
        parser.add_argument("--baseline", type=Path, help="Saved Release Revi executable")
        baseline_mode = parser.add_mutually_exclusive_group()
        baseline_mode.add_argument("--baseline-manual", action="store_true", help="Manual preview viewer with 20 Unicode steps")
        baseline_mode.add_argument("--baseline-editor", action="store_true", help="Editor with manual preview and 30 Unicode steps")
        parser.add_argument("--candidate-first", action="store_true", help="Swap the Revi builds for a follow-up series")
        mode = parser.add_mutually_exclusive_group()
        mode.add_argument("--stress", action="store_true", help="Revi only, with large, binary and oversized files")
        mode.add_argument("--unicode", action="store_true", help="Revi only, with long lines, Up, paging and panning")
        mode.add_argument("--tree", action="store_true", help="Revi only, wide branch expand, Ctrl+Up/Down, Space, Enter and Esc")
        args = parser.parse_args()
        series(args.baseline, args.stress, args.unicode, args.tree, args.candidate_first, args.baseline_manual, args.baseline_editor)
