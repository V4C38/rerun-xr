#!/usr/bin/env python3
"""Compatibility entrypoint and immutable archive helpers for the six-recording catalogue.

The old four-source fetch/re-export path is retired. Existing tests can continue
importing the bounded-chain and Unity metadata helpers; CLI operations delegate
to integrate-selection.py and never restore retired recording data.
"""
import argparse, hashlib, json, struct, sys, uuid
from pathlib import Path

def digest(path: Path) -> str:
    with path.open('rb') as source:
        return hashlib.file_digest(source, 'sha256').hexdigest()

def checked_files(package: Path):
    manifest = json.loads((package / 'manifest.json').read_text())
    files = [('manifest.json', package / 'manifest.json')]
    for record in manifest['files']:
        relative = record['path']
        if Path(relative).is_absolute() or '..' in Path(relative).parts:
            raise ValueError('Unsafe package path')
        path = package / relative
        if path.stat().st_size != record['length'] or digest(path) != record['sha256']:
            raise ValueError('Prepared package file integrity mismatch: ' + str(path))
        files.append((relative, path))
    return manifest, sorted(files)

def metadata(path: Path, directory=False, scope=None):
    meta = path.with_name(path.name + '.meta')
    if not meta.exists() or scope is not None:
        identity = path.name if scope is None else scope + ":" + path.name
        guid = uuid.uuid5(uuid.NAMESPACE_URL, 'rerun-xr-bundled-example:' + identity).hex
        meta.write_text('fileFormatVersion: 2\nguid: ' + guid + ('\nfolderAsset: yes\nDefaultImporter:\n  externalObjects: {}\n' if directory else '\n'))

def assert_bounded_replay(package, manifest):
    """Keep skipped-state reconstruction bounded in the shipped headset examples."""
    files = {record['id']: record for record in manifest['files']}
    for number, _ in enumerate(manifest['timelines']):
        directory = json.loads((package / f'timelines/{number:04}/directory.json').read_text())
        events = []
        for name, kind in (('checkpoints', 3), ('transitions', 2)):
            for page in directory[name]:
                data = (package / files[page['file_id']]['path']).read_bytes()
                header = struct.unpack('<4sHHIIQQ', data[:32])
                if header[:5] != (b'RXPK', 1, kind, 32, 32) or header[6] or len(data) != 32 + header[5]*32:
                    raise ValueError('Invalid replay state index')
                events.extend((struct.unpack_from('<q', data, offset)[0], kind == 3) for offset in range(32, len(data), 32))
                if len(events) > 1_000_000:
                    raise ValueError('Replay index exceeds desktop admission')
        chain = 0
        for _, checkpoint in sorted(events):
            chain = 0 if checkpoint else chain + 1
            if chain > 1:
                raise ValueError(f'{package}: re-encode with rerun-xr-prepare recheckpoint before bundling; reconstruction chain exceeds one delta')

def main():
    import runpy
    if len(sys.argv)>1 and sys.argv[1]=='bundle':sys.argv[1]='materialize'
    runpy.run_path(str(Path(__file__).with_name('integrate-selection.py')),run_name='__main__')
if __name__=='__main__':main()
