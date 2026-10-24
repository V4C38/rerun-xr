#!/usr/bin/env python3
"""Drive the visible PICO emulator on macOS; coordinates are display points.

Requires macOS Accessibility (input) and Screen Recording (captures). This sends
real desktop events, not Unity test callbacks. Keep the emulator unobscured.
"""
import argparse
import ctypes
import json
from pathlib import Path
import subprocess
import sys
import time


class Point(ctypes.Structure):
    _fields_ = [("x", ctypes.c_double), ("y", ctypes.c_double)]


class Desktop:
    def __init__(self):
        if sys.platform != "darwin":
            raise RuntimeError("PICO desktop input currently requires macOS")
        self.cg = ctypes.CDLL("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")
        self.cf = ctypes.CDLL("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")
        self.cf.CFRelease.argtypes = [ctypes.c_void_p]
        self.cg.CGPreflightPostEventAccess.restype = ctypes.c_bool
        self.cg.CGPreflightScreenCaptureAccess.restype = ctypes.c_bool
        self.cg.CGEventCreateMouseEvent.argtypes = [ctypes.c_void_p, ctypes.c_uint32, Point, ctypes.c_uint32]
        self.cg.CGEventCreateMouseEvent.restype = ctypes.c_void_p
        self.cg.CGEventCreateKeyboardEvent.argtypes = [ctypes.c_void_p, ctypes.c_uint16, ctypes.c_bool]
        self.cg.CGEventCreateKeyboardEvent.restype = ctypes.c_void_p
        self.cg.CGEventPost.argtypes = [ctypes.c_uint32, ctypes.c_void_p]

    def permissions(self):
        return {"input": self.cg.CGPreflightPostEventAccess(),
                "screen": self.cg.CGPreflightScreenCaptureAccess()}

    def focus(self):
        if not self.permissions()["input"]:
            raise RuntimeError("Enable Accessibility for this session's terminal/app")
        subprocess.run(["osascript", "-e", 'tell application "System Events" to tell process "qemu-system-aarch64"',
                        "-e", "set frontmost to true",
                        "-e", 'perform action "AXRaise" of window "PICO Emulator - 6.1.0"',
                        "-e", "end tell"], check=True, capture_output=True)
        time.sleep(.3)

    def post(self, event):
        if not event:
            raise RuntimeError("Could not create desktop input event")
        try:
            self.cg.CGEventPost(0, event)
        finally:
            self.cf.CFRelease(event)

    def mouse(self, kind, x, y, button=0):
        self.post(self.cg.CGEventCreateMouseEvent(None, kind, Point(x, y), button))

    def click(self, x, y, hold=.4):
        self.focus()
        self.mouse(5, x, y)
        time.sleep(.4)
        self.mouse(1, x, y)
        try:
            time.sleep(hold)
        finally:
            self.mouse(2, x, y)

    def key(self, code, hold=.4):
        self.focus()
        self.post(self.cg.CGEventCreateKeyboardEvent(None, code, True))
        try:
            time.sleep(hold)
        finally:
            self.post(self.cg.CGEventCreateKeyboardEvent(None, code, False))

    def capture(self, path):
        if not self.permissions()["screen"]:
            raise RuntimeError("Enable Screen Recording for this session's terminal/app")
        path.parent.mkdir(parents=True, exist_ok=True)
        subprocess.run(["screencapture", "-x", str(path)], check=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=["permissions", "click", "move", "key", "capture"])
    parser.add_argument("values", nargs="*", type=float)
    parser.add_argument("--hold", type=float, default=.4)
    parser.add_argument("--capture", type=Path)
    parser.add_argument("--settle", type=float, default=1.5)
    args = parser.parse_args()
    desktop = Desktop()
    if args.action == "permissions":
        print(json.dumps(desktop.permissions()))
    elif args.action == "click":
        if len(args.values) != 2: parser.error("click requires x y")
        desktop.click(*args.values, hold=args.hold)
    elif args.action == "move":
        if len(args.values) != 2: parser.error("move requires x y")
        desktop.focus(); desktop.mouse(5, *args.values)
    elif args.action == "key":
        if len(args.values) != 1: parser.error("key requires a macOS virtual keycode")
        desktop.key(int(args.values[0]), hold=args.hold)
    if args.capture:
        time.sleep(args.settle)
        desktop.capture(args.capture)
    elif args.action == "capture":
        parser.error("capture requires --capture PATH")


if __name__ == "__main__":
    main()
