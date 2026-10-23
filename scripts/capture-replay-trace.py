#!/usr/bin/env python3
"""Capture opt-in Android state and requested bounded traces without injecting replay controls."""
import argparse
import json
import subprocess
import time
from pathlib import Path


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--serial', default='emulator-5554')
    parser.add_argument('--seconds', type=float, default=60)
    parser.add_argument('--output', type=Path, required=True)
    args = parser.parse_args()
    args.output.mkdir(parents=True, exist_ok=False)
    base = '/sdcard/Android/data/com.rerunxr.client/files/'
    adb = ['adb', '-s', args.serial]
    start = time.monotonic()
    pid = subprocess.check_output(adb + ['shell', 'pidof', 'com.rerunxr.client'], text=True).strip()
    if not pid:
        raise RuntimeError('No running app')
    last_frame = None
    last_revision = None
    with (args.output / 'observations.jsonl').open('w') as observations:
        index = 0
        while time.monotonic() - start < args.seconds:
            current_pid = subprocess.check_output(adb + ['shell', 'pidof', 'com.rerunxr.client'], text=True).strip()
            if current_pid != pid:
                raise RuntimeError('App process changed; keep captures separate')
            state = json.loads(subprocess.check_output(adb + ['exec-out', 'cat', base + 'integration-state.json']))
            if last_frame is not None and state['frame'] <= last_frame:
                raise RuntimeError('Diagnostic state stopped advancing')
            if not state['ready']:
                raise RuntimeError('App lost readiness')
            if last_revision is not None and state['scene_revision'] < last_revision:
                raise RuntimeError('Session scene counter reset; keep captures separate')
            last_revision = state['scene_revision']
            last_frame = state['frame']
            observations.write(json.dumps({'elapsed_seconds': time.monotonic() - start, 'pid': pid, 'app': state}) + '\n')
            observations.flush()
            subprocess.run(adb + ['shell', 'touch', base + 'replay-trace-request'], check=True)
            time.sleep(1.4)
            trace = json.loads(subprocess.check_output(adb + ['exec-out', 'cat', base + 'replay-trace.json']))
            (args.output / f'trace-{index:03d}.json').write_text(json.dumps(trace))
            index += 1
            time.sleep(3)
    print(json.dumps({'samples': index, 'elapsed_seconds': time.monotonic() - start, 'pid': pid}))


if __name__ == '__main__':
    main()
