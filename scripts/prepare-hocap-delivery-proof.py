#!/usr/bin/env python3
"""Independently witness HO-Cap delivered positive rays from pinned retained input.

The native deriver is not invoked. Python reads original U16 DPTH samples and
their source-index arrays, checks the historical original-grid positivity witness,
then checks the delivered exact stride-two subset and emits runtime count pins.
"""
from __future__ import annotations

import argparse
import hashlib
import json
from pathlib import Path
import re
import struct
import sys
import uuid

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from assistant.semantic.package import VerifiedPackage, canonical, digest, index

RUNTIME = ROOT / 'clients/unity/Assets/RerunXRUnityClient/Runtime'
SOURCE_PROOF = RUNTIME / 'HoCapDepthSourceProof.cs'
OUTPUT = RUNTIME / 'HoCapDepthDeliveryProof.cs'
FRAMES = tuple(range(0, 791, 3)) + (790,)


def depth_rows(package):
    directory = package.timelines[0]['directory']
    rows = {}
    def visit(value):
        if isinstance(value, dict):
            if value.get('kind') == 'depth' and isinstance(value.get('params'), dict):
                params = value['params']
                path = params.get('entity_path', '')
                if path.startswith('/world/cameras/') and path.endswith('/depth'):
                    if params.get('depth_samples') is not None or len(value['blob_ids']) != 1:
                        raise ValueError('HO-Cap witness expects one independently addressed camera sample')
                    key = (path.split('/')[3], int(params['sample_time']))
                    blob = int(value['blob_ids'][0])
                    if key in rows and rows[key] != blob:
                        raise ValueError('Conflicting original camera sample')
                    rows[key] = blob
            for child in value.values():
                visit(child)
        elif isinstance(value, list):
            for child in value:
                visit(child)
    for name, kind in (('checkpoints', 3), ('transitions', 2)):
        for page in directory[name]:
            records = index(package.read(page['file_id']), kind, 32)
            for offset in range(0, len(records), 32):
                _, _, file_id, length, position = struct.unpack_from('<qQIIQ', records, offset)
                visit(json.loads(package.read(file_id, position, length)))
    return rows


def blob_rows(package):
    result = {}
    for page in package.json_path('blobs/directory.json')['pages']:
        records = index(package.read(page['file_id']), 1, 64)
        for offset in range(0, len(records), 64):
            blob, file_id, length, position = struct.unpack_from('<QIIQ', records, offset)
            result[blob] = (file_id, position, length, bytes(records[offset+32:offset+64]).hex())
    return result


def tile(package, records, blob):
    file_id, position, length, expected = records[blob]
    data = package.read(file_id, position, length)
    if hashlib.sha256(data).hexdigest() != expected or data[:4] != b'DPTH':
        raise ValueError('Depth resource differs from authenticated blob index')
    width, height, fmt, dtype, flags, meter = struct.unpack_from('<HHBBHd', data, 24)
    if (fmt, dtype) != (2, 8) or flags not in (0, 1) or meter != 1000:
        raise ValueError('Unexpected pinned HO-Cap scalar layout')
    values = memoryview(data)[40:40+width*height*2].cast('H')
    indices = memoryview(data)[40+width*height*2:].cast('I') if flags else None
    if len(values) != width*height or indices is not None and len(indices) != len(values):
        raise ValueError('Truncated source-grid arrays')
    return width, height, values, indices


def build(recipe, packages):
    row = next(item for item in recipe['recordings'] if item['id'] == 'hocap')
    source = VerifiedPackage(Path(recipe['input_packages']) / 'hocap')
    delivered = VerifiedPackage(Path(packages) / 'hocap')
    if source.identity != row['input_manifest_sha256'] or delivered.identity != row['output_manifest_sha256']:
        raise ValueError('HO-Cap witness package identity differs from independent pins')
    if source.source_sha != delivered.source_sha or source.store_id != delivered.store_id:
        raise ValueError('Depth delivery changes original source identity')
    original = {
        camera: [int(value) for value in re.findall(r'\d+', body)]
        for camera, body in re.findall(r'\{"(\d+)",new\[\]\{(.*?)\}\}', SOURCE_PROOF.read_text(), re.S)
    }
    source_rows, delivered_rows = depth_rows(source), depth_rows(delivered)
    source_blobs, delivered_blobs = blob_rows(source), blob_rows(delivered)
    if set(source_rows) != set(delivered_rows) or len(original) != 8:
        raise ValueError('Delivered camera/sample inventory differs')
    cache = {}
    counts = {camera: [] for camera in sorted(original)}
    for camera in counts:
        frames = {frame for serial, frame in source_rows if serial == camera}
        if not frames.issubset(FRAMES) or len(original[camera]) != len(FRAMES):
            raise ValueError('HO-Cap original endpoint/cadence differs')
        for ordinal, frame in enumerate(FRAMES):
            if (camera, frame) not in source_rows:
                # The original renderer may omit a publisher-zero camera sample.
                # Only the independent original witness can admit that absence.
                if original[camera][ordinal] != 0:
                    raise ValueError('A source-positive camera sample is absent')
                counts[camera].append(0)
                continue
            pair = source_rows[camera, frame], delivered_rows[camera, frame]
            if pair not in cache:
                width, height, values, indices = tile(source, source_blobs, pair[0])
                out_width, out_height, out_values, out_indices = tile(delivered, delivered_blobs, pair[1])
                selected = [y*width+x for y in range(0, height, 2) for x in range(0, width, 2)]
                if (width, height, out_width, out_height) != (320, 240, 160, 120):
                    raise ValueError('HO-Cap delivered scalar dimensions differ')
                if list(out_values) != [values[pixel] for pixel in selected]:
                    raise ValueError('Delivered depth values are not the exact independent source subset')
                if (indices is None) != (out_indices is None) or indices is not None and list(out_indices) != [indices[pixel] for pixel in selected]:
                    raise ValueError('Delivered depth loses original source rays')
                cache[pair] = sum(value > 0 for value in values), sum(value > 0 for value in out_values)
            source_count, delivery_count = cache[pair]
            if source_count != original[camera][ordinal]:
                raise ValueError('Retained input differs from independent original-positive witness')
            counts[camera].append(delivery_count)
    descriptor = dict(schema=1, method='independent-python-original-u16-stride-two-subset',
                      source_sha256=source.source_sha, input_manifest_sha256=source.identity,
                      replay_manifest_sha256=delivered.identity,
                      original_witness_sha256=digest(SOURCE_PROOF), source_frames=FRAMES,
                      delivered_positive_counts=counts)
    witness = hashlib.sha256(canonical(descriptor)).hexdigest()
    lines = ['using System;', 'using System.Collections.Generic;', 'namespace RerunXR.Presentation', '{',
             '    // Generated by prepare-hocap-delivery-proof.py from independently pinned original DPTH values.',
             '    // Original-grid source witness remains separate; these counts describe the exact delivered subset.',
             '    internal static class HoCapDepthDeliveryProof', '    {',
             '        internal const string SourceSha256="' + source.source_sha + '";',
             '        internal const string InputManifestSha256="' + source.identity + '";',
             '        internal const string ReplayManifestSha256="' + delivered.identity + '";',
             '        internal const string WitnessSha256="' + witness + '";',
             '        static readonly Dictionary<string,int[]> Counts=new Dictionary<string,int[]> {']
    for camera, values in counts.items():
        lines.append('            {"' + camera + '",new[]{')
        for start in range(0, len(values), 18):
            lines.append('                ' + ','.join(map(str, values[start:start+18])) + ',')
        lines.append('            }},')
    lines += ['        };', '        internal static int ExpectedAt(string camera,long cursor)', '        {',
              '            int frame=HoCapDepthSourceProof.SourceFrame(cursor);',
              '            if(!Counts.TryGetValue(camera,out var counts))throw new InvalidOperationException("Unknown HO-Cap delivery camera: "+camera);',
              '            return counts[frame==790?264:frame/3];', '        }', '    }', '}', '']
    return '\n'.join(lines), dict(descriptor, witness_sha256=witness, result='passed')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--recipe', type=Path, default=ROOT / 'preparation/selection-six/loading.json')
    parser.add_argument('--packages', type=Path, default=Path('/Volumes/M2_EXT_1/Development/Builds/example-loading/packages'))
    parser.add_argument('--receipt', type=Path, default=Path('/Volumes/M2_EXT_1/Development/Builds/example-loading/receipts/hocap-delivery-witness.json'))
    parser.add_argument('--check', action='store_true')
    args = parser.parse_args()
    text, report = build(json.loads(args.recipe.read_text()), args.packages)
    if args.check:
        if OUTPUT.read_text() != text:
            raise ValueError('Runtime delivery witness differs from independent generated proof')
    else:
        OUTPUT.write_text(text)
        sidecar = Path(str(OUTPUT) + '.meta')
        if not sidecar.exists():
            sidecar.write_text('fileFormatVersion: 2\nguid: ' + uuid.uuid5(uuid.NAMESPACE_URL, 'rerunxr:HoCapDepthDeliveryProof').hex + '\n')
    args.receipt.parent.mkdir(parents=True, exist_ok=True)
    args.receipt.write_bytes(canonical(report))
    print(json.dumps(dict(result='passed', cameras=8, samples_per_camera=len(FRAMES), witness_sha256=report['witness_sha256'])))


if __name__ == '__main__':
    main()
