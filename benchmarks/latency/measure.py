"""Measure selection and preview latency in a dedicated Windows WezTerm session."""
import argparse
import ctypes as c
import hashlib
import json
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


def series(baseline, stress, unicode, candidate_first):
    folder = ROOT / "artifacts/measurements" / uuid.uuid4().hex[:12]
    folder.mkdir(parents=True)
    print(folder, flush=True)
    apps = {}
    if baseline:
        apps["baseline"] = str(baseline.resolve(strict=True))
    apps["revi"] = str(HOST.resolve(strict=True))
    if not stress and not unicode:
        apps["yazi"] = shutil.which("yazi")
    versions = {exe: sp.check_output([exe, "--version"], text=True).strip()
                for exe in ("wezterm", "dotnet", "pwsh", "yazi") if exe != "yazi" or "yazi" in apps}
    versions["stress"] = stress
    versions["unicode"] = unicode
    versions["commit"] = sp.check_output(["git", "rev-parse", "HEAD"], cwd=ROOT, text=True).strip()
    versions["dirty"] = bool(sp.check_output(["git", "status", "--porcelain"], cwd=ROOT))
    versions["assembly_sha256"] = {
        app: {dll.name: hashlib.sha256(dll.read_bytes()).hexdigest()
              for dll in sorted(Path(exe).parent.glob("Paelyx.Revi.*.dll"))}
        for app, exe in apps.items() if app != "yazi"}
    order = list(apps)
    if baseline and candidate_first:
        order[:2] = ["revi", "baseline"]
    versions["runs"] = order + order[::-1]
    versions["apps"] = apps
    with tempfile.TemporaryDirectory(prefix="revi-bench-") as tmp:
        data = Path(tmp) / "fixture/data"
        fixture(data, stress, unicode)
        versions["data_dir"] = str(data)
        (folder / "versions.json").write_text(json.dumps(versions, indent=2))
        sp.run(["wezterm", "--config", "initial_cols=293", "--config", "initial_rows=69",
                "start", "--always-new-process", "--", sys.executable, __file__,
                "--record", str(folder)], check=True)
    sp.run([sys.executable, Path(__file__).with_name("report.py"), folder], check=True)


def record(folder):
    versions = json.loads((folder / "versions.json").read_text())
    for i, app in enumerate(versions["runs"], 1):
        prefix = folder / f"{app}-{i}"
        sp.run(["wezterm", "record", "-o", str(prefix.with_suffix(".cast")),
                "--cwd", versions["data_dir"], "--", sys.executable, __file__,
                "--feed", str(prefix), versions["apps"][app], *(["--unicode"] if versions["unicode"] else [])], check=True)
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


def extra_keys():
    # Reverse within the viewport, then exercise the last page and horizontal panning.
    commands = [(38, 72)] * 60 + [(34, 81), (39, 77), (37, 75), (33, 73)] * 5
    stamps = []
    for vk, scan in commands:
        stamps.append(key(vk, scan))
        until(stamps[-1] + (1/30 if vk == 38 else .1))
    return stamps


def feed(prefix, exe, unicode):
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
        extra = extra_keys() if unicode else []
        if extra:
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
    payload = dict(exe=exe, keys=keys, markers=[a, b], steady=steady, busy=busy, exit=p.returncode,
                   peak_bytes=peak, settled_bytes=settled, extra=extra)
    prefix.with_suffix(".json").write_text(json.dumps(payload, indent=2))


if __name__ == "__main__":
    if sys.argv[1:2] == ["--feed"]:
        feed(Path(sys.argv[2]), sys.argv[3], "--unicode" in sys.argv[4:])
    elif sys.argv[1:2] == ["--record"]:
        record(Path(sys.argv[2]))
    else:
        parser = argparse.ArgumentParser(description=__doc__)
        parser.add_argument("--baseline", type=Path, help="Saved Release Revi executable")
        parser.add_argument("--candidate-first", action="store_true", help="Swap the Revi builds for a follow-up series")
        mode = parser.add_mutually_exclusive_group()
        mode.add_argument("--stress", action="store_true", help="Revi only, with large, binary and oversized files")
        mode.add_argument("--unicode", action="store_true", help="Revi only, with long lines, Up, paging and panning")
        args = parser.parse_args()
        series(args.baseline, args.stress, args.unicode, args.candidate_first)
