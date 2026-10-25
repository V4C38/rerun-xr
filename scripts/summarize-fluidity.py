#!/usr/bin/env python3
"""Compare completed camera presentations with the prepared source cadence, never app FPS."""
import argparse
import json
from pathlib import Path
import statistics
import struct


def camera_epochs(package):
    manifest = json.loads((package / 'manifest.json').read_text())
    files = {entry['file_id'] if 'file_id' in entry else entry['id']: entry for entry in manifest['files']}
    directory = json.loads((package / next(entry['path'] for entry in files.values() if entry['path'] == 'timelines/0000/directory.json')).read_text())
    records = []
    for kind in ('checkpoints', 'transitions'):
        for page in directory[kind]:
            data = (package / files[page['file_id']]['path']).read_bytes()
            for index in range(page['count']):
                t, ordinal, file, length, offset = struct.unpack_from('<qQIIQ', data, 32 + index * 32)
                records.append((t, kind, file, length, offset))
    entities = {}
    epochs = []
    for t, kind, file, length, offset in sorted(records):
        with (package / files[file]['path']).open('rb') as stream:
            stream.seek(offset)
            value = json.loads(stream.read(length))
        if kind == 'checkpoints':
            entities = {(entity['view_id'], entity['entity_idx']): entity for entity in value['scene']['entities']}
        else:
            for key in value['remove_keys']:
                entities.pop((key['view_id'], key['entity_idx']))
            for entity in value['replace_entities']:
                entities[(entity['view_id'], entity['entity_idx'])] = entity
        for entity in entities.values():
            if entity['view_id'] != 0:
                continue
            for part in [entity, *entity.get('attachments', [])]:
                if part['kind'] == 'image' and part['params'].get('entity_path') == '/world/color_image':
                    image = str(part['blob_ids'][0])
                    if not epochs or epochs[-1]['blob'] != image:
                        epochs.append(dict(t=t, source_t=t, blob=image))
    return tuple(map(int, directory['range'])), epochs


def p95(values):
    return sorted(values)[int((len(values)-1)*.95)] if values else None


def summarize(proof, bounds, epochs):
    phases = []
    for phase in proof['phases']:
        start = int(phase.get('start_cursor', bounds[0] + (bounds[1]-bounds[0])//2 if phase['label'].startswith('comparable') else bounds[0]))
        end = int(phase.get('end_cursor', bounds[1]))
        before = [epoch for epoch in epochs if epoch['t'] <= start]
        expected = ([before[-1]] if before else []) + [epoch for epoch in epochs if start < epoch['t'] <= end]
        ids = {epoch['blob'] for epoch in expected}
        presented = {frame['blob'] for frame in phase['frames']}
        gaps = [(b['source_t']-a['source_t'])/1e6 for a,b in zip(expected, expected[1:])]
        frames = phase['frames']
        wall_gaps = [(b['wall_seconds']-a['wall_seconds'])*1000 for a,b in zip(frames,frames[1:])]
        source_gaps = [(int(b['source_cursor'])-int(a['source_cursor']))/1e6 for a,b in zip(frames,frames[1:])]
        shown_rate = ((int(frames[-1]['source_cursor'])-int(frames[0]['source_cursor']))/1e9/(frames[-1]['wall_seconds']-frames[0]['wall_seconds'])) if len(frames)>1 else None
        ratio = len(ids & presented)/len(ids) if ids else None
        buffering = phase['buffering_seconds']/phase['wall_seconds']
        phases.append({**{key:value for key,value in phase.items() if key!='frames'},
            'expected_camera_updates':len(ids), 'presented_expected_fraction':ratio,
            'expected_source_gap_median_ms':statistics.median(gaps) if gaps else None,
            'presented_wall_gap_p95_ms':p95(wall_gaps), 'presented_source_gap_p95_ms':p95(source_gaps),
            'presented_source_rate':shown_rate,'rate_within_10_percent':shown_rate is not None and abs(shown_rate/phase['requested_speed']-1)<=.1,
            'buffering_fraction':buffering,'warm_1x_target_passed': phase['requested_speed']==1 and phase['source_seconds']==30 and phase['wall_seconds']<=33 and buffering<.05 and ratio is not None and ratio>=.9})
    return dict(result=proof['result'],phases=phases,hardware_verified=False,source_cadence='unchanged prepared profile; original RRD and original camera resolution preserved',limitation='Completed renderer presentations, without physical display timing.')


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--package',type=Path,required=True)
    parser.add_argument('--proof',type=Path,required=True)
    parser.add_argument('--output',type=Path,required=True)
    args=parser.parse_args()
    bounds,epochs=camera_epochs(args.package)
    report=summarize(json.loads(args.proof.read_text()),bounds,epochs)
    args.output.write_text(json.dumps(report,indent=2)+'\n')
    print(json.dumps(report,indent=2))


if __name__=='__main__':main()
