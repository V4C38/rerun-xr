#!/usr/bin/env python3
"""Observe the real Android APK and bridge; no injected Unity control callbacks.

Run through scripts/dev. The optional diagnostics intent only works in development
APKs. Pair and operate the visible UI with pico-desktop.py before --require-ready.
"""
import argparse
import datetime
import hashlib
import json
from pathlib import Path
import subprocess
import time
import urllib.request

PACKAGE = "com.rerunxr.client"
STATE = "/sdcard/Android/data/" + PACKAGE + "/files/integration-state.json"


def adb(serial, *args, timeout=30, binary=False, check=True):
    return subprocess.run(["adb", "-s", serial, *args], capture_output=True,
                          text=not binary, timeout=timeout, check=check)


def state(serial):
    result = adb(serial, "exec-out", "cat", STATE, check=False)
    if result.returncode:
        return None
    try:
        return json.loads(result.stdout)
    except json.JSONDecodeError:
        # The app replaces the latest observation once per second.
        return None


def host_status(url):
    with urllib.request.urlopen(url.rstrip("/") + "/api/status", timeout=5) as response:
        value = json.load(response)
    # Never archive PINs, pending pairing challenges, connect codes or tokens.
    summary = value.get("summary", {})
    return {"memory": summary.get("memory"), "clients": len(summary.get("clients", []))}


def snapshot(serial, output, label):
    image = adb(serial, "exec-out", "screencap", "-p", binary=True).stdout
    if not image.startswith(b"\x89PNG\r\n\x1a\n"):
        raise RuntimeError("Guest screenshot is not PNG")
    (output / (label + ".png")).write_bytes(image)


def collect(args):
    output = args.output.resolve()
    output.mkdir(parents=True, exist_ok=True)
    deadline = time.monotonic() + args.boot_timeout
    while True:
        ready = adb(args.serial, "shell", "getprop", "sys.boot_completed", check=False)
        if ready.returncode == 0 and ready.stdout.strip() == "1":
            break
        if time.monotonic() >= deadline:
            raise RuntimeError("Android boot did not complete before deadline")
        time.sleep(5)
    if args.apk:
        adb(args.serial, "install", "-r", str(args.apk.resolve()), timeout=180)
    if args.reverse_port:
        adb(args.serial, "reverse", "tcp:" + str(args.reverse_port), "tcp:" + str(args.reverse_port))
    if args.launch:
        adb(args.serial, "shell", "am", "force-stop", PACKAGE)
        adb(args.serial, "shell", "rm", "-f", STATE, check=False)
        resolved = adb(args.serial, "shell", "cmd", "package", "resolve-activity", "--brief",
                       "-a", "android.intent.action.MAIN", "-c", "android.intent.category.LAUNCHER", PACKAGE).stdout
        activity = next((line.strip() for line in resolved.splitlines() if line.strip().startswith(PACKAGE + "/")), None)
        if activity is None:
            raise RuntimeError("The installed package has no launcher activity")
        adb(args.serial, "shell", "am", "start", "-a", "android.intent.action.MAIN",
            "-c", "android.intent.category.LAUNCHER", "-n", activity,
            "--ez", "rerun_xr_diagnostics", "true")
        launch_deadline = time.monotonic() + 120
        while not adb(args.serial, "shell", "pidof", PACKAGE, check=False).stdout.strip():
            if time.monotonic() >= launch_deadline:
                raise RuntimeError("Android application did not start within 120 seconds")
            time.sleep(1)
        if args.require_ready or getattr(args, "require_passthrough", False):
            while state(args.serial) is None:
                if time.monotonic() >= launch_deadline:
                    raise RuntimeError("Android diagnostics did not start within 120 seconds")
                time.sleep(1)
    samples, failures, unknown = [], [], []
    begin = time.monotonic()
    next_capture = 0
    last_frame, last_progress, pid = None, begin, None
    with (output / "observations.jsonl").open("w") as stream:
        while True:
            elapsed = time.monotonic() - begin
            running = adb(args.serial, "shell", "pidof", PACKAGE, check=False).stdout.strip()
            if not running:
                failures.append("Android application process is absent")
                break
            if pid is None:
                pid = running
            elif running != pid:
                failures.append("Android application process restarted")
                break
            observation = {"elapsed_seconds": round(elapsed, 3), "pid": running}
            current = state(args.serial)
            observation["app"] = current
            if current is None:
                unknown.append("Android diagnostics unavailable")
            else:
                if current.get("frame") != last_frame:
                    last_frame, last_progress = current["frame"], time.monotonic()
                elif time.monotonic() - last_progress > 120:
                    failures.append("Android frame observations stopped for 120 seconds")
                if current.get("presentation_error"):
                    failures.append("Android reports a presentation failure")
                if args.require_ready and not current.get("ready"):
                    failures.append("Android is not connected and ready")
                if getattr(args, "require_passthrough", False) and current.get("passthrough") != "enabled":
                    failures.append("Android passthrough is not enabled")
            if args.status_url:
                try:
                    observation["bridge"] = host_status(args.status_url)
                except (OSError, ValueError) as error:
                    observation["bridge"] = None
                    unknown.append("Bridge status unavailable: " + type(error).__name__)
            observation["memory"] = adb(args.serial, "shell", "dumpsys", "meminfo", PACKAGE).stdout
            samples.append(observation)
            stream.write(json.dumps(observation, separators=(",", ":")) + "\n")
            stream.flush()
            if args.capture and elapsed >= next_capture:
                snapshot(args.serial, output, "guest-" + str(len(samples)))
                next_capture += 60
            if failures or elapsed >= args.seconds:
                break
            time.sleep(min(5, max(.1, args.seconds - elapsed)))
    current = state(args.serial)
    if current is not None:
        (output / "latest-state.json").write_text(json.dumps(current, indent=2) + "\n")
    # App-only logs avoid system-wide traffic. Diagnostics deliberately omit credentials.
    if pid:
        logs = adb(args.serial, "logcat", "-d", "--pid=" + pid, "-s", "Unity", "AndroidRuntime", "DEBUG", "*:S").stdout
        (output / "android.log").write_text(logs)
        if "FATAL EXCEPTION" in logs or "Fatal signal" in logs:
            failures.append("Fatal Android application error in logcat")
    if args.require_ready and any(sample.get("app") is None for sample in samples):
        failures.append("Ready-state acceptance requires actual Android diagnostics")
    if getattr(args, "require_passthrough", False) and any(sample.get("app") is None for sample in samples):
        failures.append("Passthrough acceptance requires actual Android diagnostics")
    result = {"result": "failed" if failures else "observed", "utc": datetime.datetime.now(datetime.timezone.utc).isoformat(),
              "serial": args.serial, "configured_seconds": args.seconds,
              "elapsed_seconds": time.monotonic() - begin, "samples": len(samples),
              "failures": sorted(set(failures)), "unknown": sorted(set(unknown)),
              "required_ready": args.require_ready, "visual_review_required": True,
              "hardware_verified": False}
    if args.apk:
        with args.apk.open("rb") as file:
            result["apk_sha256"] = hashlib.file_digest(file, "sha256").hexdigest()
    (output / "verification.json").write_text(json.dumps(result, indent=2) + "\n")
    print(json.dumps(result, indent=2))
    return 1 if failures else 0


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--serial", required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--apk", type=Path)
    parser.add_argument("--launch", action="store_true")
    parser.add_argument("--reverse-port", type=int)
    parser.add_argument("--status-url")
    parser.add_argument("--seconds", type=int, default=0)
    parser.add_argument("--boot-timeout", type=int, default=900)
    parser.add_argument("--capture", action="store_true")
    parser.add_argument("--require-ready", action="store_true")
    parser.add_argument("--require-passthrough", action="store_true")
    args = parser.parse_args()
    if not 0 <= args.seconds <= 86400 or not 1 <= args.boot_timeout <= 900:
        parser.error("seconds must be 0–86400; boot timeout must be 1–900")
    if args.reverse_port and not 1 <= args.reverse_port <= 65535:
        parser.error("invalid reverse port")
    return collect(args)


if __name__ == "__main__":
    raise SystemExit(main())
