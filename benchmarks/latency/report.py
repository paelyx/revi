"""Parse WezTerm recordings of the 293 x 69 Revi fixture."""
from collections import defaultdict
import json
from pathlib import Path
import re
import statistics
import sys


def require(condition, message):
    if not condition:
        raise ValueError(message)


def stats(values):
    samples = sorted(values)
    return [round(x, 3) for x in (statistics.median(samples),
            samples[round((len(samples)-1) * .95)], samples[-1])] if samples else []


ANSI_TOKEN = re.compile(r"\033\].*?(?:\007|\033\\)|\033\[([?;0-9]*)([@A-Za-z])|([^\033]+)")


class PreviewScreen:
    """Track ASCII preview cell columns across frames for the 293 x 69 fixture."""

    def __init__(self, initial, width=293, height=69):
        self.width = width
        self.height = height
        self.row = 0
        self.col = 0
        self.grid = [[" "] * width for _ in range(height)]
        self.apply(initial)

    def apply(self, text):
        for match in ANSI_TOKEN.finditer(text):
            params, command, run = match.groups()
            if command:
                if command in ("H", "f"):
                    parts = params.split(";") if params else []
                    self.row = (int(parts[0]) if parts and parts[0] else 1) - 1
                    self.col = (int(parts[1]) if len(parts) > 1 and parts[1] else 1) - 1
                elif command == "X" and 0 <= self.row < self.height:
                    count = int(params) if params else 1
                    end = min(self.width, self.col + count)
                    if self.col < end:
                        self.grid[self.row][max(0, self.col):end] = [" "] * (end - max(0, self.col))
                elif command == "K" and 0 <= self.row < self.height:
                    mode = int(params) if params else 0
                    if mode == 0 and 0 <= self.col < self.width:
                        self.grid[self.row][self.col:] = [" "] * (self.width - self.col)
                    elif mode == 1 and self.col >= 0:
                        end = min(self.width, self.col + 1)
                        self.grid[self.row][:end] = [" "] * end
                    elif mode == 2:
                        self.grid[self.row] = [" "] * self.width
                elif command == "J" and params in ("2", "3"):
                    self.grid = [[" "] * self.width for _ in range(self.height)]
            elif run:
                for ch in run:
                    if ch == "\r":
                        self.col = 0
                    elif ch == "\n":
                        self.row = min(self.height - 1, self.row + 1)
                    elif ch == "\b":
                        self.col = max(0, self.col - 1)
                    elif ch >= " ":
                        if 0 <= self.row < self.height and 0 <= self.col < self.width:
                            self.grid[self.row][self.col] = ch
                        self.col += 1

    def line(self, row, start, end):
        return "".join(self.grid[row - 1][start - 1:end - 1])

    def _row_matches(self, row, file_number, yazi, stress, line_offset=0):
        if yazi:
            return self.line(row, 184, 293).startswith(f"Preview {file_number:03} line {row - 1:03} - ")
        text = self.line(row, 62, 292)
        first_body_row = 2 + line_offset
        if stress and file_number % 10 in (7, 8):
            if row == first_body_row:
                expected = ("Binary file or unsupported encoding." if file_number % 10 == 7
                            else "File exceeds the 2 MiB preview limit.")
                return text.strip() == expected
            return not text.strip()
        line_num = row - first_body_row + 1
        return re.match(rf"\s*{line_num}\s+Preview {file_number:03} line {line_num:03}(?: -|\Z)", text) is not None

    def matches_preview(self, file_number, yazi, stress, preview_banner=False):
        last_row = 68 if yazi else 67
        if preview_banner:
            banner = self.line(2, 62, 292).strip()
            if banner != f"Preview · entry-{file_number:03}.txt":
                return False
            return all(self._row_matches(row, file_number, False, stress, line_offset=1) for row in range(3, last_row + 1))
        return all(self._row_matches(row, file_number, yazi, stress, line_offset=0) for row in range(2, last_row + 1))

    def matches_only_expected_rows(self, allowed, yazi, stress):
        last_row = 68 if yazi else 67
        for row in range(2, last_row + 1):
            if not any(self._row_matches(row, number, yazi, stress) for number in allowed):
                return False
        return True


def initial_output(path):
    with path.open(encoding="utf8") as file:
        next(file)
        stream = "".join(s for _, kind, s in map(json.loads, file) if kind == "o")
    begin = "\033]2;BENCH0\007"
    return stream[:stream.index(begin)]


def frames(path, markers, initial_check=True):
    with path.open(encoding="utf8") as file:
        header = json.loads(next(file))
        require((header["width"], header["height"]) == (293, 69), "Unexpected terminal size")
        output = [(t, s) for t, kind, s in map(json.loads, file) if kind == "o"]
    stream = "".join(s for _, s in output)
    begin, end = [f"\033]2;BENCH{i}\007" for i in range(2)]
    require(stream.count(begin) == stream.count(end) == 1, "Missing or duplicate marker")
    start = stream.index(begin) + len(begin)
    stop = stream.index(end)
    if initial_check:
        require("entry-001.txt" in stream[:start] and "Preview 001" in stream[:start], "Incomplete initial render")
    # Terminal.Gui ends each render by hiding the cursor. Synchronized writers end with DECRST 2026.
    delimiter = "\033[?2026l" if "\033[?2026l" in stream[start:stop] else "\033[?25l"
    offset = 0
    chunks = []
    for stamp, text in output:
        last = offset + len(text)
        if offset < start <= last:
            t0 = stamp
        if offset <= stop < last:
            t1 = stamp
        if last > start and offset < stop:
            chunks.append((stamp, text[max(0, start-offset):stop-offset]))
        offset = last
    a, b = markers
    require(abs((t1 - t0) - (b - a)) < .00025, "Clock drift >= 0.25 ms, rerun the series")
    pending = ""
    for stamp, chunk in chunks:
        pending += chunk
        while delimiter in pending:
            body, _, pending = pending.partition(delimiter)
            yield a + (stamp - t0) * (b - a) / (t1 - t0), body, len((body + delimiter).encode())
    require(re.fullmatch(r"(?:\033\[\d+;\d+H)*", pending), "Incomplete frame")


# One-cell WezTerm corner overlay, Powerline and legacy solid selection.
EDGE_MASK = r"\033\[D\033\]1337;File=[^\007]+\007"
REVI_CURSOR = rf"(?:\033\[48;2;200;192;147m ?|\033\[38;2;200;192;147m(?:\ue0b6\033\[7m|\033\[7m {EDGE_MASK}))"


def selection(body, previous, yazi):
    if yazi:
        # Yazi may replace just the changed suffix of the selected name in the status bar.
        match = re.findall(r"\033\[69;(?:19|20|21)H(?:\033\[[;0-9]*m)*(\d+)", body)
        require(len(match) == int("\033[7m" in body), "Ambiguous Yazi movement")
        if not match:
            return None
        digits, = match
        pos = int(f"{previous:03}"[:-len(digits)] + digits)
        names = re.findall(r"\033\[7m[^\033]*entry-(\d+)", body)
        require(not names or list(map(int, names)) == [pos], "Counter disagrees with selection")
        return pos
    names = re.findall(REVI_CURSOR + r"  entry-(\d+)\.txt", body)
    require(len(names) <= 1, "Ambiguous Revi selection")
    return int(names[0]) if names else None


def cpu(samples):
    (start, a, _), (end, b, _) = samples
    return 100 * (b - a) / (end - start)


def extra_metrics_auto(keys, recorded):
    require(len(keys) == 80, "Incomplete Unicode input")
    metrics = defaultdict(list)
    pos = 146
    preview = 146
    page = 0
    expected = ("Preview 086 line 035", "086 line 035", "Preview 086 line 035", "Preview 086 line 001")
    for when, body, size in recorded:
        selected = selection(body, pos, False)
        if selected is not None:
            require(selected == pos - 1 and selected >= 86, f"Unexpected Up movement to {selected}")
            pos = selected
            metrics["up"].append((when - keys[145-pos]) * 1000)
            metrics["up_bytes"].append(size)
        if when < keys[60]:
            match = re.search(r"Preview (\d{3}) line 001", body)
            if match:
                require(int(match[1]) == pos == preview - 1, "Missing or stale preview after Up")
                preview = pos
                metrics["up_preview"].append((when - keys[145-pos]) * 1000)
            else:
                require(selected or "Loading" in body, "Unknown Up frame")
            continue

        # With 100 lines and 66 rows the last page starts on line 35.
        # Right shifts exactly eight columns, hiding the "Preview " prefix.
        first = re.search(r"(?:Preview )?\d{3} line \d{3}", body)
        require(page < 20 and first and first[0] == expected[page % 4] and "👩‍💻" in body, "Unexpected page or pan")
        action = "page" if page % 4 in (0, 3) else "pan"
        metrics[action].append((when - keys[60+page]) * 1000)
        page += 1
    require(pos == 86 and page == 20 and len(metrics["up_preview"]) == 60, "Incomplete Unicode run")
    require(all(min(samples) >= 0 for samples in metrics.values()), "Output before input")
    return metrics


def examine_manual(path, data, stress):
    keys = data["keys"]
    require(data["exit"] == 0 and len(keys) == 145, "Bad exit or incomplete input")
    triggers = data.get("preview_triggers", [])
    require(len(triggers) >= 1 and triggers[0]["file"] == 146, "Missing Space preview trigger on 146")
    stress_moves = data.get("stress_moves", [])
    up_keys = data.get("up_keys", [])
    open_trigger = data.get("open_trigger")
    page_keys = data.get("page_keys", [])

    moves = {}
    pos = 1
    total_bytes = frame_count = loading = 0
    screen = PreviewScreen(initial_output(path))
    require(screen.matches_preview(1, False, stress, preview_banner=False), "Incomplete initial preview")

    space_start = triggers[0]["stamp"]
    post_frames = []
    for when, body, size in frames(path, data["markers"]):
        if when >= space_start:
            post_frames.append((when, body, size))
            continue
        total_bytes += size
        frame_count += 1
        loading += "Loading…" in body
        screen.apply(body)
        selected = selection(body, pos, False)
        if selected is not None:
            require(pos < selected <= 146, f"Unexpected step {pos} to {selected}")
            pos = selected
            moves[pos] = when
        require(screen.matches_preview(1, False, stress, preview_banner=False),
                f"Document 001 changed during tree navigation at {pos}")

    require(pos == 146, "Wrong final entry")
    require(all(i in moves for i in range(2, 27)), "Missing single steps")

    # Verify explicit Space triggers (146, and in --stress also 147 binary and 148 oversized).
    space_latencies = {}
    trigger_idx = 0
    move_idx = 0
    expected_pos = 146
    expected_preview = 1
    stress_move_seen = set()
    unicode_frames = []
    unicode_start = up_keys[0] if up_keys else float("inf")
    for when, body, size in post_frames:
        if when >= unicode_start:
            unicode_frames.append((when, body, size))
            continue
        screen.apply(body)
        selected = selection(body, expected_pos, False)
        if selected is not None:
            expected_pos = selected
        while trigger_idx + 1 < len(triggers) and when >= triggers[trigger_idx + 1]["stamp"]:
            trig_done = triggers[trigger_idx]
            require(trig_done["file"] in space_latencies, f"Missing Space preview for file {trig_done['file']}")
            trigger_idx += 1
            if stress_moves and trigger_idx - 1 < len(stress_moves):
                target = stress_moves[trigger_idx - 1]["file"]
                require(target in stress_move_seen, f"Missing selection move to file {target} before Space")
        while move_idx < len(stress_moves) and when >= stress_moves[move_idx]["stamp"]:
            expected_preview = triggers[move_idx]["file"]
            require(expected_preview in space_latencies, f"Moved before Space preview completed for file {expected_preview}")
            move_idx += 1
        if move_idx > 0:
            target = stress_moves[move_idx - 1]["file"]
            if target not in stress_move_seen and selected == target and when < triggers[move_idx]["stamp"]:
                stress_move_seen.add(target)
        trig = triggers[trigger_idx]
        if when >= trig["stamp"] and trig["file"] not in space_latencies:
            if screen.matches_preview(trig["file"], False, stress, preview_banner=True):
                space_latencies[trig["file"]] = (when - trig["stamp"]) * 1000
                expected_preview = trig["file"]
            else:
                prev_banner = expected_preview != 1
                is_loading = (
                    screen.line(2, 62, 292).strip() == f"Preview · entry-{trig['file']:03}.txt"
                    and screen.line(3, 62, 292).strip() == "Loading…"
                    and all(not screen.line(row, 62, 292).strip() for row in range(4, 68))
                )
                require(is_loading or screen.matches_preview(expected_preview, False, stress, preview_banner=prev_banner),
                        f"Preview changed unexpectedly before Space for file {trig['file']}")
        else:
            require(screen.matches_preview(trig["file"], False, stress, preview_banner=True),
                    f"Preview swapped after completion for file {trig['file']}")

    for move in stress_moves:
        require(move["file"] in stress_move_seen, f"Missing selection move to file {move['file']} before Space")

    for trig in triggers:
        require(trig["file"] in space_latencies, f"Missing Space preview for file {trig['file']}")
        require(space_latencies[trig["file"]] >= 0, "Preview before Space input")

    latency = {i: (t - keys[i-2]) * 1000 for i, t in moves.items()}
    require(min(latency.values()) >= 0, "Output before input")
    repeats = [t for i, t in moves.items() if i > 26]
    metrics = dict(
        first=[latency[2]],
        single=[latency[i] for i in range(3, 27)],
        repeat=[v for i, v in latency.items() if i > 26],
        interval=[(b-a)*1000 for a, b in zip(repeats, repeats[1:])],
        space_preview=list(space_latencies.values()),
        final_preview=[space_latencies[146]],
        busy_cpu=[cpu(data["busy"])],
        idle_cpu=[cpu(data["steady"])],
        read_bytes=[data["busy"][1][2] - data["busy"][0][2]],
        output_bytes=[total_bytes],
        frames=[frame_count],
        loading=[loading],
        move=[v for i, v in latency.items() if 26 < i <= 66],
        scroll=[v for i, v in latency.items() if i > 66],
    )
    if stress:
        metrics["large_preview"] = [space_latencies[146]]
        metrics["binary_preview"] = [space_latencies[147]]
        metrics["oversized_preview"] = [space_latencies[148]]

    if up_keys:
        editor = data.get("editor", False)
        steps = 30 if editor else 20
        require(len(up_keys) == 60 and open_trigger is not None and len(page_keys) == steps, "Incomplete Unicode manual input")
        up_lat, up_bytes, page_lat, pan_lat, caret_lat = [], [], [], [], []
        enter_open = None
        up_pos = 146
        page = 0
        expected = ("Preview 086 line 035", "086 line 035", "Preview 086 line 035", "Preview 086 line 001")
        for when, body, size in unicode_frames:
            screen.apply(body)
            if when < open_trigger["stamp"]:
                selected = selection(body, up_pos, False)
                if selected is not None:
                    require(selected == up_pos - 1 and selected >= 86, f"Unexpected Up movement to {selected}")
                    up_pos = selected
                    up_lat.append((when - up_keys[145 - up_pos]) * 1000)
                    up_bytes.append(size)
                require(screen.matches_preview(146, False, False, preview_banner=True),
                        f"Preview 146 changed during Up navigation at {up_pos}")
                continue
            if when < page_keys[0]:
                if enter_open is None and screen.matches_preview(86, False, False, preview_banner=False):
                    enter_open = (when - open_trigger["stamp"]) * 1000
                continue
            first = re.search(r"(?:Preview )?\d{3} line \d{3}", body)
            if editor:
                step = page % 6
                row, col = [(34, 67), (34, 68), (34, 67), (34, 291), (34, 67), (2, 67)][step]
                require(page < steps and f"\033[{row};{col}H\033[?25h" in body, f"Unexpected caret on step {page}")
                if step in (1, 2):
                    require(all(f"Preview 086 line {row + 33:03}" in screen.line(row, 62, 292)
                                for row in range(2, 68)), "Caret motion changed the page")
                    samples = caret_lat
                elif step == 3:
                    require("Preview 086" not in body and "👩‍💻" in body and "Комментарий" in body, "Missing horizontal scroll")
                    samples = pan_lat
                else:
                    require(first and first[0] == expected[3 if step == 5 else 0] and "👩‍💻" in body, "Wrong page")
                    samples = pan_lat if step == 4 else page_lat
                samples.append((when - page_keys[page]) * 1000)
            else:
                require(page < steps and first and first[0] == expected[page % 4] and "👩‍💻" in body, "Unexpected page or pan")
                samples = page_lat if page % 4 in (0, 3) else pan_lat
                samples.append((when - page_keys[page]) * 1000)
            page += 1
        require(up_pos == 86 and enter_open is not None and page == steps, "Incomplete manual Unicode run")
        metrics["up"] = up_lat
        metrics["up_bytes"] = up_bytes
        metrics["enter_open"] = [enter_open]
        metrics["page"] = page_lat
        metrics["editor_scroll" if editor else "pan"] = pan_lat
        if editor:
            metrics["caret"] = caret_lat

    if "peak_bytes" in data:
        metrics["peak_mib"] = [data["peak_bytes"] / 2**20]
        metrics["settled_mib"] = [data["settled_bytes"] / 2**20]

    result = dict(
        mode="manual",
        repeats=len(repeats),
        preview_commands=len(triggers),
        space_previews=space_latencies,
        latency=latency,
        metrics={k: stats(v) for k, v in metrics.items()},
    )
    path.with_suffix(".results.json").write_text(json.dumps(result, indent=2))
    print(path.stem, f"[manual] {len(repeats)}/120 repeats, {len(space_latencies)}/{len(triggers)} Space previews",
          result["metrics"])
    return metrics


def examine_tree(path, data):
    require(data["exit"] == 0, "Bad exit in tree benchmark")
    screen = PreviewScreen(initial_output(path))
    expands = data["expands"]
    jumps = data["branch_jumps"]
    expand_lat = {}
    jump_lat = []
    jump_idx = 0
    space_lat = enter_lat = space2_lat = esc_lat = None
    tab_switch_lat = []
    tab_close_lat = None
    has_tab_ops = "tab_switch_left" in data
    sw_left_done = sw_right_done = False
    esc_end = data.get("alt1_after_esc", data["tab_switch_left"] if has_tab_ops else float("inf"))
    total_bytes = 0

    for when, body, size in frames(path, data["markers"], initial_check=False):
        total_bytes += size
        screen.apply(body)

        for exp in expands:
            b = exp["branch"]
            if b not in expand_lat and when >= exp["stamp"]:
                # Detect the frame when dir-0b transitions from loading to expanded (without "(loading)").
                if (f"▾ dir-{b:02}" in body and "(loading)" not in body) or (b == 1 and "file-001.txt" in body):
                    expand_lat[b] = (when - exp["stamp"]) * 1000

        if jump_idx < len(jumps) and when >= jumps[jump_idx]["stamp"]:
            target = jumps[jump_idx]["target"]
            match = re.findall(REVI_CURSOR + r"▾ dir-(\d{2})", body)
            if match and int(match[-1]) == target:
                jump_lat.append((when - jumps[jump_idx]["stamp"]) * 1000)
                jump_idx += 1

        if space_lat is None and data["space"] <= when < data["enter"]:
            if "Preview · dir-04\\file-001.txt" in screen.line(2, 62, 292) and "Branch 04 file 001 line 001" in screen.line(3, 62, 292):
                space_lat = (when - data["space"]) * 1000

        if enter_lat is None and data["enter"] <= when < data["space2"]:
            if "Branch 04 file 002 line 001" in screen.line(2, 62, 292):
                enter_lat = (when - data["enter"]) * 1000

        if space2_lat is None and data["space2"] <= when < data["esc"]:
            if "Preview · dir-04\\file-001.txt" in screen.line(2, 62, 292) and "Branch 04 file 001 line 001" in screen.line(3, 62, 292):
                space2_lat = (when - data["space2"]) * 1000

        if esc_lat is None and data["esc"] <= when < esc_end:
            if "Preview · " not in screen.line(2, 62, 292) and "Branch 04 file 002 line 001" in screen.line(2, 62, 292):
                esc_lat = (when - data["esc"]) * 1000

        if has_tab_ops:
            if not sw_left_done and data["tab_switch_left"] <= when < data["tab_switch_right"]:
                if "Branch 04 file 002 line 001" in screen.line(2, 62, 292):
                    tab_switch_lat.append((when - data["tab_switch_left"]) * 1000)
                    sw_left_done = True
            if not sw_right_done and data["tab_switch_right"] <= when < data["tab_close"]:
                if "Branch 04 file 003 line 001" in screen.line(2, 62, 292):
                    tab_switch_lat.append((when - data["tab_switch_right"]) * 1000)
                    sw_right_done = True
            if tab_close_lat is None and when >= data["tab_close"]:
                if "Branch 04 file 002 line 001" in screen.line(2, 62, 292) and "file-003.txt" not in screen.line(1, 61, 293):
                    tab_close_lat = (when - data["tab_close"]) * 1000

    require(len(expand_lat) == len(expands), f"Missing expand frames: {expand_lat}")
    require(jump_idx == len(jumps), f"Missed Ctrl+Up/Down jumps: {jump_idx}/{len(jumps)}")
    require(space_lat is not None and enter_lat is not None and space2_lat is not None and esc_lat is not None,
            f"Missing Space/Enter/Space2/Esc frames: {(space_lat, enter_lat, space2_lat, esc_lat)}")
    if has_tab_ops:
        require(sw_left_done and sw_right_done and tab_close_lat is not None,
                f"Missing tab switch/close frames: {(sw_left_done, sw_right_done, tab_close_lat)}")

    metrics = dict(
        expand_wide=list(expand_lat.values()),
        branch_jump=jump_lat,
        space_preview=[space_lat],
        enter_open=[enter_lat],
        esc_return=[esc_lat],
        busy_cpu=[cpu(data["busy"])],
        idle_cpu=[cpu(data["steady"])],
        read_bytes=[data["busy"][1][2] - data["busy"][0][2]],
        output_bytes=[total_bytes],
        peak_mib=[data["peak_bytes"] / 2**20],
        settled_mib=[data["settled_bytes"] / 2**20],
    )
    if has_tab_ops:
        metrics["tab_switch"] = tab_switch_lat
        metrics["tab_close"] = [tab_close_lat]
    result = dict(mode="tree", branch_jumps=len(jump_lat), metrics={k: stats(v) for k, v in metrics.items()})
    path.with_suffix(".results.json").write_text(json.dumps(result, indent=2))
    print(path.stem, f"[tree] {len(jump_lat)}/{len(jumps)} branch jumps, {len(expand_lat)}/4 wide expands",
          result["metrics"])
    return metrics


def examine(path, stress=False):
    data = json.loads(path.with_suffix(".json").read_text())
    mode = data.get("mode", "auto")
    if mode == "tree":
        return examine_tree(path, data)
    if mode == "manual":
        return examine_manual(path, data, stress)

    keys = data["keys"]
    require(data["exit"] == 0 and len(keys) == 145, "Bad exit or incomplete input")
    yazi = path.name.startswith("yazi")
    moves, previews = {}, {}
    pos = preview = 1
    total_bytes = frame_count = loading = 0
    extra = data.get("extra")
    recorded = []
    screen = PreviewScreen(initial_output(path))
    require(screen.matches_preview(1, yazi, stress), "Incomplete initial preview")
    for when, body, size in frames(path, data["markers"]):
        if extra and when >= extra[0]:
            recorded.append((when, body, size))
            continue
        total_bytes += size
        frame_count += 1
        loading += "Loading…" in body
        screen.apply(body)
        selected = selection(body, pos, yazi)
        if selected == pos:
            # Terminal.Gui redraws the selection again when the preview finishes.
            require(not yazi and pos not in previews and "Loading" not in body, "Duplicate movement")
        if selected is not None and selected != pos:
            require(pos < selected <= 146, f"Unexpected step {pos} to {selected}")
            pos = selected
            moves[pos] = when
        if screen.matches_preview(pos, yazi, stress):
            preview = pos
            previews.setdefault(pos, when)
        elif not yazi:
            selection_only = selected and "\033[2;62H" not in body
            loading_frame = "Loading…" in body and pos not in previews
            partial = pos not in previews and screen.matches_only_expected_rows((preview, pos), yazi, stress)
            require(selection_only or loading_frame or partial, f"Incomplete or stale preview for {pos}")

    require(pos == 146 and pos in previews, "Wrong final entry or missing final preview")
    require(all(i in moves for i in range(2, 27)), "Missing single steps")
    latency = {i: (t - keys[i-2]) * 1000 for i, t in moves.items()}
    content = {i: (t - keys[i-2]) * 1000 for i, t in previews.items()}
    require(min(latency.values()) >= 0, "Output before input")
    repeats = [t for i, t in moves.items() if i > 26]
    metrics = dict(first=[latency[2]], single=[latency[i] for i in range(3, 27)],
                   repeat=[v for i, v in latency.items() if i > 26],
                   interval=[(b-a)*1000 for a, b in zip(repeats, repeats[1:])],
                   preview=list(content.values()), final_preview=[content[146]],
                   busy_cpu=[cpu(data["busy"])], idle_cpu=[cpu(data["steady"])],
                   read_bytes=[data["busy"][1][2] - data["busy"][0][2]], output_bytes=[total_bytes])
    if not yazi:
        metrics["frames"] = [frame_count]
        metrics["loading"] = [loading]
        metrics["move"] = [v for i, v in latency.items() if 26 < i <= 66]
        metrics["scroll"] = [v for i, v in latency.items() if i > 66]
    if extra:
        metrics.update(extra_metrics_auto(extra, recorded))
    if "peak_bytes" in data:
        metrics["peak_mib"] = [data["peak_bytes"] / 2**20]
        metrics["settled_mib"] = [data["settled_bytes"] / 2**20]
    result = dict(mode="auto", repeats=len(repeats), preview_commands=145, latency=latency, preview=content,
                  metrics={k: stats(v) for k, v in metrics.items()})
    path.with_suffix(".results.json").write_text(json.dumps(result, indent=2))
    print(path.stem, f"[auto] {len(repeats)}/120 repeats, {len(content)}/145 previews", result["metrics"])
    return metrics


def report(folder):
    versions = json.loads((folder / "versions.json").read_text())
    totals = defaultdict(lambda: defaultdict(list))
    missing = []
    for i, app in enumerate(versions["runs"], 1):
        metrics = examine(folder / f"{app}-{i}.cast", versions.get("stress", False))
        if not versions.get("tree") and app == "revi" and len(metrics["repeat"]) != 120:
            missing.append(i)
        for key, values in metrics.items():
            totals[app][key].extend(values)
    for app, series in totals.items():
        print(app, {key: stats(values) for key, values in series.items()})
    require(not missing, f"Missing visible Revi steps in runs {missing}")


if __name__ == "__main__":
    for directory in sys.argv[1:]:
        report(Path(directory))
