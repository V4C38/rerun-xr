#!/usr/bin/env python3
"""Exercise already-open tables with real macOS pointer events in the PICO emulator.

Launch a development APK with rerun_xr_diagnostics=true and open the desired
local/server recording first. No Unity callbacks or test control listener are used.
"""
import argparse
import importlib.util
import json
from pathlib import Path
import subprocess
import time

PACKAGE = "com.rerunxr.client"
STATE = "/sdcard/Android/data/" + PACKAGE + "/files/table-state.json"


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--serial", required=True)
    parser.add_argument("--mode", choices=["local", "host"], required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--start-x", type=float, default=383)
    parser.add_argument("--start-y", type=float, default=380)
    args = parser.parse_args()
    args.output.mkdir(parents=True, exist_ok=False)
    spec = importlib.util.spec_from_file_location("desktop", Path(__file__).with_name("pico-desktop.py"))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    desktop = module.Desktop()
    actions = []
    pid = None
    view = None
    point = [args.start_x, args.start_y]

    def read():
        nonlocal pid
        running = subprocess.check_output(["adb", "-s", args.serial, "shell", "pidof", PACKAGE], text=True).strip()
        if not running or pid is not None and running != pid:
            raise RuntimeError("App process disappeared or restarted")
        pid = running
        deadline = time.monotonic() + 5
        while True:
            try:
                state = json.loads(subprocess.check_output(["adb", "-s", args.serial, "exec-out", "cat", STATE], text=True))
                break
            except (json.JSONDecodeError, subprocess.CalledProcessError):
                # The opt-in player replaces this bounded file once per second.
                if time.monotonic() >= deadline:
                    raise
                time.sleep(.15)
        if state["local"] != (args.mode == "local"):
            raise RuntimeError("Wrong replay source mode")
        return state

    def fresh(frame):
        deadline = time.monotonic() + 20
        while time.monotonic() < deadline:
            value = read()
            if value["frame"] > frame:
                return value
            time.sleep(.2)
        raise TimeoutError("Table diagnostics did not advance")

    def table(state):
        return next(t for t in state["tables"] if t["view_id"] == view)

    def settled(after=0):
        deadline = time.monotonic() + 45
        while time.monotonic() < deadline:
            state = read()
            row = table(state)
            if state["ready"] and not state["loading"] and row["interactive"] and not row["pending"] and row["page_request"] == row["request"] and row["request"] > after:
                if row["error"]:
                    raise RuntimeError("Table request failed")
                return state
            time.sleep(.25)
        raise TimeoutError("Table page did not settle")

    def move(x, y):
        before = read()["frame"]
        desktop.focus()
        desktop.mouse(5, x, y)
        # Observations run once/second; require a frame after event delivery.
        time.sleep(1.2)
        return fresh(before)

    def aim(target):
        nonlocal point
        x, y = point
        for _ in range(6):
            state = move(x, y)
            actual = table(state).get("ray_local")
            if actual is None:
                raise RuntimeError("Pointer does not intersect the table plane")
            error = [target[i] - actual[i] for i in range(2)]
            if max(abs(v) for v in error) < 4:
                point = [x, y]
                return
            dx = table(move(x + 15, y))["ray_local"]
            dy = table(move(x, y + 15))["ray_local"]
            aa, ab = (dx[0] - actual[0]) / 15, (dy[0] - actual[0]) / 15
            ba, bb = (dx[1] - actual[1]) / 15, (dy[1] - actual[1]) / 15
            determinant = aa * bb - ab * ba
            if abs(determinant) < .001:
                raise RuntimeError("Pointer calibration is singular")
            x += (error[0] * bb - error[1] * ab) / determinant
            y += (aa * error[1] - ba * error[0]) / determinant
        raise RuntimeError("Pointer calibration did not converge")

    def press(label, index, check):
        before = settled()
        old = table(before)
        aim((-344 + index * 98 + 47, -210))
        desktop.click(*point, hold=.4)
        after = settled(old["request"])
        current = table(after)
        if not check(old, current):
            raise RuntimeError("Control did not produce expected page: " + label)
        if after["cursor"] != before["cursor"]:
            raise RuntimeError("Table control moved the replay cursor")
        if args.mode == "local" and (after["scene_revision"] != before["scene_revision"] or after["presented_revision"] != before["presented_revision"]):
            raise RuntimeError("Local table control changed geometry revisions")
        actions.append({"control": label, "before": before, "after": after})
        (args.output / "actions.json").write_text(json.dumps(actions, indent=2) + "\n")

    try:
        initial = read()
        # Prove diagnostics are fresh before interpreting retained on-device files.
        initial = fresh(initial["frame"])
        candidate = next(t for t in initial["tables"] if t["interactive"] and t["rows"] and t["has_after"] and t["column_count"] > 5)
        view = candidate["view_id"]
        settled()
        press("next", 1, lambda a, b: b["has_before"] and a["sample"] != b["sample"])
        press("previous", 0, lambda a, b: a["sample"] != b["sample"])
        press("columns_after", 3, lambda a, b: b["column_offset"] > a["column_offset"])
        press("columns_before", 2, lambda a, b: b["column_offset"] < a["column_offset"])
        press("latest_at", 4, lambda a, b: a["query"]["latest_at"] != b["query"]["latest_at"])
        press("latest_at_restore", 4, lambda a, b: a["query"]["latest_at"] != b["query"]["latest_at"])
        state = settled()
        row = table(state)
        component = next(i for sample in row["sample"] for i, cell in enumerate(sample["cells"]) if cell["source_row_id"])
        aim((-344 + 98 + component * 118 + 59, 166))
        desktop.click(*point, hold=.4)
        fresh(read()["frame"])
        press("not_null", 6, lambda a, b: b["query"]["not_null"] is not None)
        press("not_null_restore", 6, lambda a, b: b["query"]["not_null"] is None)
        subprocess.run(["adb", "-s", args.serial, "exec-out", "screencap", "-p"], stdout=(args.output / "table.png").open("wb"), check=True)
        report = {"passed": True, "mode": args.mode, "pid": pid, "view_id": view, "real_desktop_pointer": True, "controls": len(actions), "hardware_verified": False}
    except Exception as error:
        report = {"passed": False, "mode": args.mode, "pid": pid, "view_id": view, "error": repr(error), "controls_completed": len(actions), "hardware_verified": False}
        raise
    finally:
        (args.output / "verification.json").write_text(json.dumps(report, indent=2) + "\n")
    print(json.dumps(report))


if __name__ == "__main__":
    main()
