#!/usr/bin/env python3
"""Run depth/image replay scenarios with timeline, pointer scrub and hide/reopen."""
import argparse
import os
from pathlib import Path
import secrets
import socket
import subprocess
import time
import urllib.request


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--only', nargs='+', choices=['depth', 'raw', 'encoded', 'camera', 'rgbd', 'depth-formats'])
    args = parser.parse_args()
    builds = Path(os.environ['RERUN_XR_BUILDS'])
    binary = Path(os.environ.get('RERUN_XR_SERVER',str(Path(os.environ['CARGO_TARGET_DIR'])/'debug/rerun-xr-server')))
    for fixture, flag, name in [('--depth-fixture', 'DEPTH', 'depth'), ('--image-fixture', 'IMAGES', 'raw'), ('--encoded-image-fixture', 'ENCODED_IMAGES', 'encoded'), ('--camera-image-fixture', 'CAMERA_IMAGES', 'camera'), ('--rgbd-fixture', 'RGBD', 'rgbd'), ('--depth-formats-fixture', 'RGBD', 'depth-formats')]:
        if args.only and name not in args.only: continue
        with socket.socket() as listener:
            listener.bind(('127.0.0.1', 0))
            port = listener.getsockname()[1]
        env = dict(os.environ, RERUN_XR_TOKEN=secrets.token_urlsafe(24), RERUN_XR_VERIFY_TIMELINE='1')
        env['RERUN_XR_VERIFY_' + flag] = '1'
        if name == 'depth-formats': env['RERUN_XR_VERIFY_DEPTH_FORMATS'] = '1'
        with subprocess.Popen([str(binary), fixture, '--bind', f'127.0.0.1:{port}'], env=env, stdout=subprocess.DEVNULL) as server:
            try:
                for _ in range(600):
                    if server.poll() is not None:
                        raise RuntimeError('Fixture server exited')
                    try:
                        with urllib.request.urlopen(f'http://127.0.0.1:{port}/health', timeout=1):
                            break
                    except OSError:
                        time.sleep(.1)
                else:
                    raise TimeoutError('Fixture server readiness timed out')
                subprocess.run(['scripts/dev', 'unity', '-batchmode', '-buildTarget', 'Android', '--burst-disable-compilation', '-executeMethod', 'RerunXR.Spikes.Editor.ReplayVerification.Run', '-logFile', str(builds / f'corrective-{name}-replay.log'), '--rerun-xr-url', f'ws://127.0.0.1:{port}/ws'], env=env, check=True, timeout=240)
                print('PASS: ' + name + ' Unity replay', flush=True)
            finally:
                server.terminate()
                try:
                    server.wait(timeout=10)
                except subprocess.TimeoutExpired:
                    server.kill()
                    server.wait()

if __name__ == '__main__':
    main()
