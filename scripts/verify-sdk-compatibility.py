#!/usr/bin/env python3
"""Exercise authentic SDK encoders against the public file and gRPC host paths.

The generated recordings are synthetic regression fixtures, not demo evidence.
Supply each Python SDK in its own environment; interpreters are never resolved
through symlinks, so virtual environment identity is preserved.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import secrets
import socket
import subprocess
import sys
import time
import urllib.request


def port():
    with socket.socket() as listener:
        listener.bind(('127.0.0.1', 0))
        return listener.getsockname()[1]


def write_json(path, value):
    path.write_text(json.dumps(value, indent=2) + '\n')


def run(command, log):
    with log.open('w') as output:
        subprocess.run(command, stdout=output, stderr=subprocess.STDOUT,
                       check=True, timeout=300)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--server', type=Path, required=True)
    parser.add_argument('--native-producer', type=Path, required=True)
    parser.add_argument('--sdk-python', action='append', default=[],
                        metavar='VERSION=INTERPRETER')
    parser.add_argument('--output', type=Path, required=True)
    args = parser.parse_args()
    interpreters = {}
    for entry in args.sdk_python:
        version, interpreter = entry.split('=', 1)
        if version in interpreters or version not in ('0.32.0', '0.36.0', '0.38.0'):
            parser.error('Supply each of SDK 0.32.0, 0.36.0, 0.38.0 once')
        interpreters[version] = str(Path(interpreter).absolute())
    if set(interpreters) != {'0.32.0', '0.36.0', '0.38.0'}:
        parser.error('All three --sdk-python versions are required')
    args.output = args.output.absolute()
    args.output.mkdir(parents=True, exist_ok=False)
    scripts = Path(__file__).resolve().parent
    server = args.server.resolve(strict=True)
    native = args.native_producer.resolve(strict=True)
    identity = {}
    for label, path in [('server', server), ('native_producer', native)]:
        with path.open('rb') as source:
            identity[label] = dict(path=str(path), sha256=hashlib.file_digest(source, 'sha256').hexdigest())
    write_json(args.output / 'identity.json', identity)
    completed = []
    for version in (*interpreters, '0.39.0'):
        for mode in ('file', 'grpc'):
            directory = args.output / (mode + '-' + version)
            directory.mkdir()
            reference = directory / 'source.json'
            recording = directory / 'source.rrd'
            http_port, grpc_port = port(), port()
            while grpc_port == http_port:
                grpc_port = port()
            destination = str(recording) if mode == 'file' else f'rerun+http://127.0.0.1:{grpc_port}/proxy'
            producer = ([str(native), mode, destination, str(reference)] if version == '0.39.0'
                        else [interpreters[version], str(scripts / 'produce-sdk-compat.py'),
                              '--expected-version', version, '--' + mode, destination,
                              '--reference', str(reference)])
            if mode == 'file':
                run(producer, directory / 'producer.log')
            env = dict(os.environ, RERUN_XR_TOKEN=secrets.token_hex(24))
            source_args = (['--file', str(recording)] if mode == 'file' else
                           ['--serve', f'127.0.0.1:{grpc_port}', '--live-memory-mib', '1024'])
            host = None
            with (directory / 'host.log').open('w') as log:
                try:
                    host = subprocess.Popen([str(server), *source_args, '--bind', f'127.0.0.1:{http_port}',
                        '--status-bind', '127.0.0.1:0', '--no-discovery', '--no-map-tiles',
                        '--replay-memory-mib', '768', '--paging-cache', str(directory / 'pages')],
                        env=env, stdout=log, stderr=subprocess.STDOUT)
                    deadline = time.monotonic() + 120
                    while True:
                        if host.poll() is not None:
                            raise RuntimeError(f'Host exited: {directory / "host.log"}')
                        try:
                            with urllib.request.urlopen(f'http://127.0.0.1:{http_port}/health', timeout=1):
                                break
                        except OSError:
                            if time.monotonic() >= deadline:
                                raise TimeoutError('Host readiness deadline')
                            time.sleep(.2)
                    if mode == 'grpc':
                        run(producer, directory / 'producer.log')
                    run([sys.executable, str(scripts / 'verify-sdk-compat-case.py'),
                         '--endpoint', f'ws://127.0.0.1:{http_port}/ws', '--token', env['RERUN_XR_TOKEN'],
                         '--reference', str(reference), '--output', str(directory / 'verification.json')],
                        directory / 'wire.log')
                    completed.append(dict(version=version, mode=mode, result='passed'))
                finally:
                    if host is not None:
                        host.terminate()
                        try:
                            host.wait(timeout=10)
                        except subprocess.TimeoutExpired:
                            host.kill()
                            host.wait()
                        write_json(directory / 'shutdown.json', dict(pid=host.pid, reaped=True, exit_code=host.returncode))
                    write_json(args.output / 'matrix.json', dict(synthetic=True, cases=completed,
                        result='passed' if len(completed) == 8 else 'incomplete'))
    print(f'PASS: {len(completed)} SDK file/gRPC cases')


if __name__ == '__main__':
    main()
