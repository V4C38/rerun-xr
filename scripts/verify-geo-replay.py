#!/usr/bin/env python3
"""Parent-owned serialized Geo Unity acceptance; offline/loopback only, no paid/public tiles."""
import argparse, hashlib, json, os, signal, socket, subprocess, time
from pathlib import Path

def digest(path):
    with path.open('rb') as source:
        return hashlib.file_digest(source, 'sha256').hexdigest()

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--server', type=Path, required=True, help='Immutable verified host, outside a mutable Cargo target')
    parser.add_argument('--expected-sha256', required=True)
    parser.add_argument('--corpus', type=Path)
    parser.add_argument('--port', type=int, default=0)
    args = parser.parse_args()
    if args.port == 0:
        with socket.socket() as listener:
            listener.bind(('127.0.0.1', 0))
            args.port = listener.getsockname()[1]
    repo = Path(__file__).resolve().parents[1]
    builds = Path(os.environ['RERUN_XR_BUILDS'])
    datasets = Path(os.environ['RERUN_XR_DATASETS'])
    corpus = args.corpus or datasets / 'm5/geo/derived-katrina/noaa-katrina.rrd'
    reference = corpus.parent / 'source-reference.json'
    tiles = corpus.parent / 'tiles'
    output = builds / 'geo'
    output.mkdir(parents=True, exist_ok=True)
    if digest(args.server) != args.expected_sha256:
        raise RuntimeError('Geo immutable host checksum does not match the requested receipt')
    if not reference.is_file() or not (tiles / 'tileset.json').is_file():
        raise RuntimeError('Original NOAA reference and licensed offline tile manifest are required')
    env = dict(os.environ, RERUN_XR_TOKEN='geo-local-verification-only-token',
               RERUN_XR_GEO_REFERENCE=str(reference), RERUN_XR_URL=f'ws://127.0.0.1:{args.port}/ws')
    env.pop('RERUN_MAPBOX_ACCESS_TOKEN', None)
    command = [str(args.server), '--file', str(corpus), '--bind', f'127.0.0.1:{args.port}',
               '--status-bind', '127.0.0.1:0', '--no-discovery', '--no-map-tiles', '--map-tile-directory', str(tiles), '--map-tile-cache', str(output / 'tile-cache')]
    unity = [str(repo / 'scripts/dev'), 'unity', '-batchmode', '-buildTarget', 'Android',
             '-burst-disable-compilation', '-executeMethod', 'RerunXR.Spikes.Editor.GeoReplayVerification.Run',
             '-logFile', str(output / 'unity.log'), '--rerun-xr-url', env['RERUN_XR_URL'],
             '--rerun-xr-token', env['RERUN_XR_TOKEN']]
    started = time.time()
    receipt = dict(host_sha256=args.expected_sha256, recording_sha256=digest(corpus),
                   source_reference_sha256=digest(reference), host_command=command, unity_command=unity,
                   public_provider_requests=0, hardware_verified=False, result='running')
    with (output / 'host.log').open('w') as log:
        host = subprocess.Popen(command, env=env, stdout=log, stderr=log)
        try:
            deadline = time.monotonic() + 180
            while True:
                if host.poll() is not None:
                    raise RuntimeError('Owned Geo host exited during startup; inspect host.log')
                try:
                    with socket.create_connection(('127.0.0.1', args.port), timeout=.1):
                        break
                except OSError:
                    if time.monotonic() >= deadline:
                        raise TimeoutError('Geo host startup exceeded180s')
                    time.sleep(.1)
            result = subprocess.run(unity, cwd=repo, env=env, timeout=660)
            report = output / 'verification.json'
            if result.returncode != 0 or not report.is_file() or report.stat().st_mtime < started:
                raise RuntimeError(f'Fresh Geo Unity acceptance failed, exit={result.returncode}; inspect unity.log')
            proof = json.loads(report.read_text())
            if proof.get('result') != 'passed' or proof.get('actual_gpu_pixels', 0) < 1:
                raise RuntimeError('Geo Unity did not publish actual passing source/GPU evidence')
            receipt.update(result='passed', verification=proof)
        except BaseException as error:
            receipt.update(result='failed', error=str(error))
            raise
        finally:
            if host.poll() is None:
                host.send_signal(signal.SIGINT)
                try:
                    host.wait(timeout=10)
                except subprocess.TimeoutExpired:
                    host.kill()
                    host.wait()
            receipt['host_exit_code'] = host.returncode
            receipt['seconds'] = round(time.time() - started, 3)
            (output / 'invocation.json').write_text(json.dumps(receipt, indent=2) + '\n')
    if receipt['host_exit_code'] != 0:
        raise RuntimeError('Owned Geo host did not shut down cleanly')
    print('PASS: original NOAA → ordinary paged RRD → production Geo UI/GPU/control replay; hardware gates pending')

if __name__ == '__main__':
    main()
