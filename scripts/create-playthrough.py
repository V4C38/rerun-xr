#!/usr/bin/env python3
"""Compatibility command for the canonical complete tutorial-walkthrough.mp4.

The review workflow owns capture, real narration qualification and commit binding
for both videos. This command no longer creates a separate playthrough.mp4.
"""
import argparse
from pathlib import Path
import subprocess
import sys


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--draft',action='store_true',help='Capture the tutorial before final commit binding')
    parser.add_argument('--bind-commit',action='store_true',help='Bind the inspected tutorial to the unchanged final commit')
    parser.add_argument('--apk',action='store_true',help='Associate the qualified APK with the existing tutorial')
    parser.add_argument('--reuse-capture',action='store_true',help='Retry packaging the unchanged tutorial capture')
    args=parser.parse_args()
    command=[sys.executable,str(Path(__file__).with_name('create-review.py')),'--video-only','--short','--keep-staging']
    if args.apk:
        result=subprocess.call(command+['--associate-apk'])
        if result:return result
        if not args.bind_commit:return 0
    if args.bind_commit:command.append('--bind-commit')
    elif args.reuse_capture:command.append('--reuse-capture')
    return subprocess.call(command)


if __name__=='__main__':
    sys.exit(main())
