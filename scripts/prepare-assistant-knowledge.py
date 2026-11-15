#!/usr/bin/env python3
"""Bundle genuine source-bound local query companions; never executes a model or copies source RRDs."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import sys
import uuid

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from assistant.semantic.mobile import export_recording, export_pinned_recording


def meta(path, folder=False):
    sidecar = Path(str(path) + '.meta')
    if not sidecar.exists():
        sidecar.write_text('fileFormatVersion: 2\nguid: ' + uuid.uuid5(uuid.NAMESPACE_URL, 'rerunxr:local-knowledge:' + str(path.relative_to(ROOT))).hex + ('\nfolderAsset: yes\nDefaultImporter:\n  externalObjects: {}\n' if folder else '\n'))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--recording', nargs=3, action='append', metavar=('EXAMPLE_ID', 'SEMANTIC_BUNDLE', 'PLAYBACK_PACKAGE'))
    parser.add_argument('--builds', type=Path, help='Configured external build/cache root; defaults to RERUN_XR_BUILDS')
    parser.add_argument('--recipe', type=Path, default=ROOT/'assistant/semantic/bundled-local-inputs.json')
    parser.add_argument('--output', type=Path, default=ROOT/'clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/AssistantKnowledge')
    parser.add_argument('--verify', action='store_true')
    args = parser.parse_args()
    recipe=json.loads(args.recipe.read_text()) if not args.recording else None
    if recipe is not None and recipe.get('format')!='rerun-xr-bundled-local-inputs/1':
        raise ValueError('Unsupported pinned local knowledge recipe')
    def verify():
        registry = json.loads((args.output/'Registry.json').read_text())
        if registry['format'] != 'rerun-xr-local-knowledge/1':raise ValueError('Unsupported local knowledge registry')
        if recipe is not None and {row['example_id'] for row in registry['recordings']}!={row['example_id'] for row in recipe['recordings']}:raise ValueError('Local knowledge example coverage differs')
        for row in registry['recordings']:
            path = args.output/(row['resource'].rsplit('/', 1)[-1] + '.json')
            raw = path.read_bytes()
            if len(raw)!=row['bytes'] or hashlib.sha256(raw).hexdigest()!=row['sha256']:raise ValueError('Local knowledge bytes differ')
            if recipe is not None:
                expected=next(item for item in recipe['recordings'] if item['example_id']==row['example_id'])
                if any(row[key]!=expected[key] for key in ('binding','semantic_revision','sha256','bytes')):raise ValueError('Local knowledge source recipe differs')
            meta(path)
        meta(args.output,True);meta(args.output/'Registry.json')
        return {'result': 'passed', 'recordings': len(registry['recordings']), 'bytes': sum(row['bytes'] for row in registry['recordings'])}
    if args.verify:
        print(json.dumps(verify()))
        return
    if recipe is not None:
        try:
            print(json.dumps(verify()))
            return  # Preserve identical ignored build inputs and their modification times.
        except (ValueError,KeyError,FileNotFoundError):pass
        builds=args.builds or (Path(os.environ['RERUN_XR_BUILDS']) if 'RERUN_XR_BUILDS' in os.environ else None)
        if builds is None:raise ValueError('Set RERUN_XR_BUILDS or --builds to the prepared, pinned cache root')
        args.recording=[(row['example_id'],None,builds/row['playback_package']) for row in recipe['recordings']]
    args.output.mkdir(parents=True, exist_ok=True)
    meta(args.output, True)
    entries = []
    for identity, bundle, package in args.recording:
        if not identity or any(character not in 'abcdefghijklmnopqrstuvwxyz0123456789-_' for character in identity):
            raise ValueError('Invalid example identifier')
        path = args.output/(identity+'.json')
        if recipe is None:row = export_recording(bundle, package, path, replace=True)
        else:
            expected=next(item for item in recipe['recordings'] if item['example_id']==identity)
            row=export_pinned_recording(expected,builds,package,path,replace=True)
        row['example_id'] = identity
        row['resource'] = 'RerunXR/AssistantKnowledge/' + identity
        if recipe is not None:
            expected=next(item for item in recipe['recordings'] if item['example_id']==identity)
            if any(row[key]!=expected[key] for key in ('binding','semantic_revision','sha256','bytes')):raise ValueError('Prepared companion differs from pinned example recipe')
        entries.append(row)
        meta(path)
    if len({row['recording_id'] for row in entries}) != len(entries):
        raise ValueError('Duplicate playback source binding')
    path = args.output/'Registry.json'
    path.write_text(json.dumps({'format': 'rerun-xr-local-knowledge/1', 'recordings': entries}, ensure_ascii=False, indent=2) + '\n')
    meta(path)
    print(json.dumps({'result': 'prepared', 'recordings': len(entries), 'bytes': sum(row['bytes'] for row in entries)}, indent=2))


if __name__ == '__main__':
    main()
