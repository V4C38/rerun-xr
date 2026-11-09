#!/usr/bin/env python3
"""Qualify the actual native gateway, keyless worker, registered sources and speech assets.

Runs loopback host processes only. Never starts an emulator or calls OpenAI.
"""
import argparse
import base64
import hashlib
import json
import os
from pathlib import Path
import secrets
import socket
import subprocess
import sys
import time
import urllib.error
import urllib.request


def free_port():
    with socket.socket() as listener:
        listener.bind(('127.0.0.1', 0))
        return listener.getsockname()[1]


def digest(path):
    with Path(path).open('rb') as source:
        return hashlib.file_digest(source, 'sha256').hexdigest()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--server', type=Path, default=Path(os.environ.get('CARGO_TARGET_DIR', 'target')) / 'debug/rerun-xr-server')
    parser.add_argument('--speech-pack', required=True, type=Path)
    parser.add_argument('--recording', nargs=3, action='append', default=[], metavar=('ID', 'SEMANTIC_BUNDLE', 'PLAYBACK_PACKAGE'))
    parser.add_argument('--output', required=True, type=Path)
    args = parser.parse_args()
    repository = Path(__file__).resolve().parents[1]
    os.chdir(repository)
    args.output.mkdir(parents=True, exist_ok=True)
    worker_port, native_port = free_port(), free_port()
    while native_port == worker_port:
        native_port = free_port()
    client_token, worker_token = secrets.token_urlsafe(32), secrets.token_urlsafe(32)
    environment = dict(os.environ, RERUN_XR_TOKEN=client_token, RERUN_XR_ASSISTANT_TOKEN=worker_token,
                       RERUN_XR_ASSISTANT_PORT=str(worker_port))
    environment['OPENAI_API_KEY'] = ''  # Deliberate keyless fixture, including when a private default exists.
    worker_args = [sys.executable, '-B', '-m', 'assistant.broker', '--port', str(worker_port), '--speech-pack', str(args.speech_pack)]
    for recording in args.recording:
        worker_args += ['--recording', *recording]
    context = dict(source_generation=2, intent_revision=3, turn_id=4, focus_revision=5)
    report = {'scope': 'actual native/worker loopback HTTP; no OpenAI, speech inference, emulator or headset',
              'server_sha256': digest(args.server), 'checks': [], 'recordings': []}

    def request(route, value, expected=200, authorized=True):
        headers = {'Content-Type': 'application/json'}
        if authorized:
            headers['Authorization'] = 'Bearer ' + client_token
        req = urllib.request.Request(f'http://127.0.0.1:{native_port}/v1/assistant/{route}', data=json.dumps(value).encode(), headers=headers)
        try:
            response = urllib.request.urlopen(req, timeout=15)
        except urllib.error.HTTPError as error:
            response = error
        with response:
            if response.status != expected:
                raise RuntimeError(f'{route} returned {response.status}, expected {expected}')
            return json.load(response)

    with (args.output/'worker.log').open('w') as worker_log, (args.output/'native.log').open('w') as native_log:
        worker = subprocess.Popen(worker_args, env=environment, stdout=worker_log, stderr=worker_log)
        native = subprocess.Popen([str(args.server.resolve()), '--fixture', '--bind', f'127.0.0.1:{native_port}',
            '--status-bind', '127.0.0.1:0', '--no-discovery'], env=environment, stdout=native_log, stderr=native_log)
        try:
            deadline = time.monotonic() + 120
            while True:
                if worker.poll() is not None or native.poll() is not None:
                    raise RuntimeError('Assistant qualification process exited; inspect retained logs')
                try:
                    manifest = request('speech', {'operation': 'manifest'})
                    break
                except (OSError, RuntimeError):
                    if time.monotonic() > deadline:
                        raise RuntimeError('Assistant processes did not become ready') from None
                    time.sleep(.1)
            assert request('speech', {'operation': 'manifest'}, 401, False)['error'] == 'unauthorized'
            original_manifest = (args.speech_pack/'manifest.json').read_bytes()
            assert base64.b64decode(manifest['manifest_base64'], validate=True) == original_manifest
            assert manifest['sha256'] == hashlib.sha256(original_manifest).hexdigest()
            for entry in json.loads(original_manifest)['files']:
                path, total = entry['path'], entry['bytes']
                for offset in {0, max(0, total-31)}:
                    chunk = request('speech', dict(operation='chunk', path=path, offset=offset, limit=31))
                    assert (chunk['path'], chunk['offset'], chunk['total_bytes']) == (path, offset, total)
                    with (args.speech_pack/path).open('rb') as source:
                        source.seek(offset)
                        assert base64.b64decode(chunk['bytes_base64'], validate=True) == source.read(31)
            report['checks'] += ['paired-gateway-authentication', 'pinned-real-pack-manifest', 'exact-first-and-last-chunks-of-every-asset']
            denied = request('speech', dict(operation='chunk', path='../manifest.json', offset=0, limit=1), 404)
            assert denied['error'] == 'speech_asset_not_found'
            assert request('responses', dict(context=context, input=[dict(role='user', content='What is this?')]), 503)['error'] == 'model_not_configured'
            for identity, bundle, package in args.recording:
                result = request('query', dict(context=context, recording_id=identity, operation='catalog', arguments={}))
                assert result['context'] == context
                expected = json.loads((Path(bundle)/'manifest.json').read_text())
                binding = result['result']['binding']
                for field in ('source_sha256', 'replay_manifest_sha256', 'store_id'):
                    assert binding[field] == expected[field]
                report['recordings'].append(dict(recording_id=identity, binding=binding, semantic_revision=result['result']['semantic_revision']))
                path_counts=[]
                for capability in result['result'].get('coverage', []):
                    if capability.get('capability') != 'trajectory' or capability.get('status') != 'available':
                        continue
                    for reference in capability.get('evidence', []):
                        evidence=request('query', dict(context=context,recording_id=identity,operation='inspect',arguments={'ref':reference}))['result']['evidence']
                        entity_path=evidence['properties']['entity_path']
                        entity=next(row for row in result['result']['entities'] if row['path']==entity_path)
                        path=request('query',dict(context=context,recording_id=identity,operation='trajectory',arguments={'entity_ref':entity['ref']}))['result']
                        assert path['binding']==binding and path['coordinate_space']=='recording_root'
                        assert len(path['vertices'])>=2 and len(path['frame_provenance'])>0
                        assert all(isinstance(vertex['time'],str) for vertex in path['vertices'])
                        path_counts.append({'entity_path':entity_path,'vertices':len(path['vertices']),
                                            'original_component_rows':len(path['frame_provenance'])})
                if path_counts: report['recordings'][-1]['original_world_paths']=path_counts
                anatomy = request('query', dict(context=context, recording_id=identity, operation='anatomy_regions', arguments={}))
                regions = anatomy['result']['regions']
                surfaces = [region for region in regions if region.get('properties', {}).get('surface_asset')]
                if surfaces:
                    surface = request('query', dict(context=context, recording_id=identity, operation='region_geometry', arguments={'ref': surfaces[0]['ref']}))
                    geometry = surface['result']['geometry']
                    assert geometry['coordinate_space'] == 'recording_root' and geometry['units'] == 'mm'
                    assert geometry['voxel_center_convention'] == 'recorded_normalized_texture_centers'
                    assert 3 <= len(geometry['vertices']) <= 10000 and 1 <= len(geometry['triangles']) <= 10000
                    assert surface['result']['binding'] == binding
                    report['recordings'][-1]['inferred_region_count'] = len(regions)
                    report['recordings'][-1]['verified_surface_ref'] = surfaces[0]['ref']
                    report['recordings'][-1]['mask_sha256'] = geometry['mask_sha256']

            report['checks'] += ['inventory-path-refusal', 'typed-no-provider-key', 'source-bound-real-catalogues']
            report['result'] = 'passed'
            (args.output/'verification.json').write_text(json.dumps(report, indent=2)+'\n')
            print('PASS actual assistant gateway, speech assets and', len(args.recording), 'registered recordings')
        finally:
            for process in (native, worker):
                process.terminate()
            for process in (native, worker):
                try:
                    process.wait(timeout=10)
                except subprocess.TimeoutExpired:
                    process.kill(); process.wait(timeout=5)
    return 0


if __name__ == '__main__':
    raise SystemExit(main())
