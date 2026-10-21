#!/usr/bin/env python3
"""Run network replay and recovery through actual Unity panels on SSD recordings.

Invoke through scripts/dev run. Each case owns its loopback server and uses the
same immutable executable. The initial-scene recovery case is explicitly synthetic.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import secrets
import socket
import subprocess
import time
import urllib.request


def digest(path):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--server', type=Path, required=True)
    parser.add_argument('--server-sha256', required=True)
    parser.add_argument('--only', nargs='+', choices=['go2', 'rgbd', 'initial'])
    args = parser.parse_args()
    builds = Path(os.environ['RERUN_XR_BUILDS'])
    datasets = Path(os.environ['RERUN_XR_DATASETS'])
    server = args.server.resolve()
    assert digest(server) == args.server_sha256, 'Acceptance executable changed'
    output = builds / 'network-main-merge'
    output.mkdir(parents=True, exist_ok=True)
    cases = [
        ('go2', datasets / 'm2/go2-ar-nyboesgade-1.rrd', 'Run'),
        ('rgbd', datasets / 'm2/tum-fr3-sitting-xyz-rdf.rrd', 'RunDepthRecovery'),
        ('initial', builds / 'network-next/fixtures/depth-rate.synthetic.rrd', 'RunInitialRecovery'),
    ]
    receipt = output / 'unity-source-receipt.json'
    results = json.loads(receipt.read_text()) if receipt.exists() else []
    for name, source, method in cases:
        if args.only and name not in args.only:
            continue
        assert source.is_file(), source
        with socket.socket() as listener:
            listener.bind(('127.0.0.1', 0))
            port = listener.getsockname()[1]
        env = dict(os.environ, RERUN_XR_TOKEN=secrets.token_urlsafe(32))
        started = time.monotonic()
        print('START network', name, flush=True)
        with (output / (name + '-server.log')).open('w') as log:
            process = subprocess.Popen([str(server), '--file', str(source), '--bind',
                                        f'127.0.0.1:{port}', '--status-bind',
                                        '127.0.0.1:0', '--no-discovery'],
                                       env=env, stdout=log, stderr=subprocess.STDOUT)
            try:
                deadline = time.monotonic() + 300
                while True:
                    if process.poll() is not None:
                        raise RuntimeError('Owned network acceptance server stopped')
                    try:
                        with urllib.request.urlopen(f'http://127.0.0.1:{port}/health', timeout=1):
                            break
                    except OSError:
                        if time.monotonic() >= deadline:
                            raise TimeoutError('Network source readiness')
                        time.sleep(.1)
                result = subprocess.run([
                    'scripts/dev', 'unity', '-batchmode', '-buildTarget', 'Android',
                    '-burst-disable-compilation', '-executeMethod',
                    'RerunXR.Spikes.Editor.NetworkReplayVerification.' + method,
                    '-logFile', str(output / (name + '-unity.log')),
                    '--rerun-xr-url', f'ws://127.0.0.1:{port}/ws'], env=env, timeout=900)
            finally:
                process.terminate()
                try:
                    process.wait(timeout=10)
                except subprocess.TimeoutExpired:
                    process.kill()
                    process.wait()
                    raise RuntimeError('Network acceptance server shutdown timed out')
            results = [row for row in results if row['case'] != name]
            results.append(dict(case=name, source=str(source), source_sha256=digest(source),
                                synthetic=name == 'initial', server_sha256=args.server_sha256,
                                unity_exit=result.returncode, server_exit=process.returncode,
                                seconds=round(time.monotonic() - started, 2), hardware_verified=False))
            receipt.write_text(json.dumps(results, indent=2) + '\n')
            if result.returncode or process.returncode:
                raise RuntimeError('Network acceptance failed: ' + name)
            print('PASS network', name, flush=True)


if __name__ == '__main__':
    main()
