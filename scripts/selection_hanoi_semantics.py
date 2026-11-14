#!/usr/bin/env python3
"""Compile verified UR5e source measurements and publisher task metadata.

Robot-base TCP measurements remain numerical streams; no unqualified camera/base
transform or frame-resolved ring tracking is invented.
"""
from pathlib import Path
import argparse
import json
import math
import struct
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from assistant.semantic.package import canonical, digest, VerifiedPackage
from assistant.semantic.bundle import prepare_semantics, SemanticStore, _ref, _text, _coverage
from assistant.semantic.preparation_specialists import SpecialistRegistry
from assistant.semantic.mobile import export_recording

SOURCE_URL = 'https://huggingface.co/datasets/ChangChrisLiu/GNN_Disassembly_WorldModel'
CHANNELS = tuple([f'joint_{i}' for i in range(6)] + ['tcp_x', 'tcp_y', 'tcp_z', 'tcp_rx', 'tcp_ry', 'tcp_rz', 'gripper_pos'])
TIMELINE = 'recording_time'


def recording_tick(seconds, epoch):
    """Rebase original float64 recorder seconds; never substitute nominal FPS."""
    if not math.isfinite(float(seconds)) or not math.isfinite(float(epoch)):
        raise ValueError('Nonfinite original recorder timestamp')
    result = int(round((float(seconds) - float(epoch)) * 1_000_000_000))
    if not -(2**63) <= result < 2**63:
        raise ValueError('Original recorder timestamp exceeds i64')
    return result


def original_episode(root):
    import numpy as np
    root = Path(root)
    metadata = json.loads((root / 'source-metadata.json').read_bytes())
    states = np.load(root / 'robot_states.npy', allow_pickle=False)
    times = np.load(root / 'timestamps.npy', allow_pickle=False)
    if (metadata.get('robot_state_format') != list(CHANNELS)
            or metadata.get('timestamp_format') != ['record_ts', 'side_cam_ts', 'wrist_cam_ts']
            or states.ndim != 2 or states.shape[1] != len(CHANNELS)
            or times.shape != (len(states), 3) or len(states) < 2
            or metadata.get('num_frames') != len(states)
            or not np.isfinite(states).all() or not np.isfinite(times).all()):
        raise ValueError('Unexpected original robot state, timestamp or metadata shape')
    ticks = [recording_tick(t, times[0, 0]) for t in times[:, 0]]
    if any(a >= b for a, b in zip(ticks, ticks[1:])):
        raise ValueError('Original recorder clock is not strictly increasing')
    return metadata, states, times, ticks


def state_rows(source, episode, indices=None):
    """Match each actual scalar RowId, original sample index, clock and value."""
    import pyarrow as pa
    from rerun.chunk import RrdReader
    metadata, states, times, ticks = original_episode(episode)
    selected = list(range(len(states))) if indices is None else list(indices)
    if not selected or selected != sorted(set(selected)) or any(type(i) is not int or not 0 <= i < len(states) for i in selected):
        raise ValueError('Invalid selected original robot state indices')
    expected = set(selected)
    paths = {f'/robot/state/{name}': channel for channel, name in enumerate(CHANNELS)}
    rows = {path: {} for path in paths}
    for chunk in RrdReader(source).stream().filter(content=list(paths), has_timeline=TIMELINE):
        batch = chunk.to_record_batch()
        path = batch.schema.metadata[b'rerun:entity_path'].decode()
        if 'Scalars:scalars' not in batch.schema.names:
            continue
        tick_values = batch.column(TIMELINE).cast(pa.int64())
        for row in range(batch.num_rows):
            frame = batch.column('source_frame_index')[row].as_py()
            tick = tick_values[row].as_py()
            values = batch.column('Scalars:scalars')[row].as_py()
            if frame not in expected or frame in rows[path] or tick != ticks[frame]:
                raise ValueError('RRD original state index or recorder clock differs')
            if values != [float(states[frame, paths[path]])]:
                raise ValueError('RRD measured state differs from original robot_states.npy')
            row_id = batch.column('rerun.controls.RowId')[row].as_py().hex()
            rows[path][frame] = dict(original_frame_index=frame, recording_time_ns=str(tick),
                                    original_record_ts=float(times[frame, 0]), converted_rrd_row_id=row_id,
                                    value=values[0])
    if any(set(samples) != expected for samples in rows.values()):
        raise ValueError('Incomplete original robot state history')
    return {path: [samples[i] for i in selected] for path, samples in rows.items()}


def task_facts(metadata):
    """Keep episode-level publisher assertions separate from timestamped events."""
    fields = ('product_type', 'mission_kind', 'goal_prompt', 'initial_state', 'target_state', 'end_state',
              'solver_moves', 'completed_moves', 'n_moves_planned', 'outcome', 'abort_reason')
    result = {key: metadata[key] for key in fields if key in metadata}
    if result.get('product_type') != 'hanoi' or not isinstance(result.get('goal_prompt'), str):
        raise ValueError('Missing original Hanoi task metadata')
    moves = result.get('solver_moves')
    if not isinstance(moves, list) or any(not isinstance(m, dict) or set(m) != {'ring', 'src_peg', 'dst_peg'} for m in moves):
        raise ValueError('Invalid publisher solver move list')
    if (type(result.get('completed_moves')) is not int or result['completed_moves'] < 0
            or result.get('n_moves_planned') != len(moves) or result['completed_moves'] > len(moves)):
        raise ValueError('Publisher move count differs from original plan')
    result.update(provenance='publisher_episode_metadata', temporal_scope='whole_episode',
                  movement_times_available=False,
                  meaning='Solver moves are the publisher plan; completion and outcome are publisher episode-level reports, not independently localized ring motion events.')
    return result


def source_files(episode):
    root = Path(episode)
    return {name: digest(root / name) for name in ('source-metadata.json', 'robot_states.npy', 'timestamps.npy')}


def verify_source_snapshot(episode, acquisition, provenance, fidelity):
    episode = Path(episode)
    hashes = source_files(episode)
    declared = acquisition.get('source_metadata', {})
    for name, sha in hashes.items():
        found = [row for row in declared.values() if row.get('local') == name]
        if len(found) != 1 or found[0].get('sha256') != sha or found[0].get('bytes') != (episode / name).stat().st_size:
            raise ValueError('Original episode source snapshot differs: ' + name)
    indices = provenance.get('original_indices')
    if (not isinstance(indices, list) or not indices or indices != acquisition.get('indices')
            or fidelity.get('selected_frames') != len(indices)):
        raise ValueError('Original selected sample proof differs')
    return hashes, indices


def prepare(source, package_path, episode, provenance_path, output):
    source, package_path, episode, provenance_path, output = map(Path, (source, package_path, episode, provenance_path, output))
    package = VerifiedPackage(package_path)
    provenance = json.loads(provenance_path.read_bytes())
    source_sha = digest(source)
    if source_sha != package.source_sha or provenance.get('output_sha256') != source_sha:
        raise ValueError('Source/replay/provenance binding differs')
    metadata, states, times, ticks = original_episode(episode)
    hashes = source_files(episode)
    # Source preparer's independent byte/value fidelity receipt is required, not
    # merely a self-authored annotation claiming that the source is calibrated.
    fidelity_path = source.with_suffix('.fidelity.json')
    fidelity = json.loads(fidelity_path.read_bytes())
    if fidelity.get('passed') is not True or fidelity.get('source_sha256') != source_sha or fidelity.get('verified_state_columns') != len(CHANNELS):
        raise ValueError('Original source fidelity proof differs')
    acquisition_path = episode / 'acquisition.json'
    acquisition_sha = digest(acquisition_path)
    if provenance.get('source_acquisition_sha256') != acquisition_sha or fidelity.get('acquisition_sha256') != acquisition_sha:
        raise ValueError('Original acquisition/fidelity binding differs')
    acquisition = json.loads(acquisition_path.read_bytes())
    hashes, indices = verify_source_snapshot(episode, acquisition, provenance, fidelity)
    if fidelity.get('verified_images') != {kind: len(indices) for kind in ('side', 'depth', 'wrist')}:
        raise ValueError('Original RGB-D image fidelity coverage differs')
    rows = state_rows(source, episode, indices)
    timeline = next(t for t in package.timelines if t['name'] == TIMELINE)
    lo, hi = map(int, timeline['range'])
    if any(not lo <= int(row['recording_time_ns']) <= hi for samples in rows.values() for row in samples):
        raise ValueError('Original robot measurements escape replay bounds')
    facts = task_facts(metadata)
    binding = dict(source_sha256=source_sha, replay_manifest_sha256=package.identity, store_id=package.store_id)
    artifact = dict(format='rerun-xr-hanoi-source-observations/1', binding=binding, timeline=TIMELINE,
                    source_index='source_frame_index', source_files=hashes, acquisition_sha256=acquisition_sha,
                    fidelity_sha256=digest(fidelity_path), task=facts, state=rows,
                    original_timestamp_columns=metadata['timestamp_format'], sensor_timestamps=True,
                    time_formula='round((record_ts-record_ts[0])*1e9)',
                    excluded=['camera_from_robot_base', 'camera_frame_TCP_overlay', 'frame_resolved_ring_tracking', 'independently_verified_task_success'])

    class HanoiSourceObservations:
        name = 'hanoi_source_observations'
        def prepare(self, context, input_artifact):
            db, refs = context.database, context.entity_refs
            target = context.staging / 'assets/hanoi-source-observations.json'
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_bytes(canonical(artifact))
            evidence = _ref('hanoi_source_observations', source_sha, digest(target))
            db.execute('INSERT INTO evidence VALUES(?,?,?,?)', (evidence, 'original_hanoi_states_and_publisher_task',
                       _text({'asset': 'assets/hanoi-source-observations.json'}), _text({k:v for k,v in artifact.items() if k != 'state'})))
            for path, names in [('/world/cameras/side/rgb', ['RGB-D workbench', 'Side RGB-D camera', '彩色深度工作台', '侧视彩色深度相机']),
                                ('/panels/wrist/rgb', ['Wrist camera', '腕部相机'])]:
                for name in names:
                    db.execute('INSERT OR IGNORE INTO aliases VALUES(?,?)', (refs[path], name))
                    db.execute('INSERT INTO search_index VALUES(?,?)', (refs[path], name))
            stream_refs = []
            for path, samples in rows.items():
                ref = refs[path]
                channel = CHANNELS.index(path.rsplit('/', 1)[1])
                label = CHANNELS[channel]
                stream_ref = _ref('stream', source_sha, package.store_id, path, TIMELINE, 'Scalars:scalars')
                existing = list(db.execute('SELECT ref,encoding FROM streams WHERE entity_ref=? AND timeline=? AND component=?', (ref, TIMELINE, 'Scalars:scalars')))
                if len(existing) > 1:
                    raise ValueError('Duplicate prepared original robot-state stream')
                if existing:
                    stream_ref, encoding = existing[0]
                    if encoding != 'f64':
                        raise ValueError('Prepared robot-state encoding differs from original float64')
                stream_refs.append(stream_ref)
                descriptor = dict(entity_path=path, component='Scalars:scalars', encoding='f64', timeline=TIMELINE,
                                  source_dataset='robot_states.npy', source_channel=channel, source_column_name=label,
                                  units='source_native_units', physical_unit_verified=False,
                                  coordinate_frame='robot_base' if label.startswith('tcp_') else 'source_robot_state',
                                  row_id_origin='converted RRD', source_evidence=evidence)
                for name in [label, 'UR5e ' + label, '机械臂 ' + label]:
                    db.execute('INSERT OR IGNORE INTO aliases VALUES(?,?)', (ref, name))
                    db.execute('INSERT INTO search_index VALUES(?,?)', (ref, name))
                if existing:
                    original_rows = [(int(sample['recording_time_ns']), sample['converted_rrd_row_id'], struct.pack('<Id', 1, sample['value'])) for sample in samples]
                    prepared_rows = [(row[0], row[1], bytes(row[2])) for row in db.execute('SELECT t,row_id,payload FROM measurements WHERE stream=? ORDER BY t,row_id', (stream_ref,))]
                    if prepared_rows != original_rows:
                        raise ValueError('Prepared robot-state stream differs from original RRD/source')
                    db.execute('UPDATE streams SET descriptor=?,row_count=? WHERE ref=?', (_text(descriptor), len(samples), stream_ref))
                else:
                    db.execute('INSERT INTO streams VALUES(?,?,?,?,?,?,?)', (stream_ref, ref, TIMELINE, 'Scalars:scalars', 'f64', _text(descriptor), len(samples)))
                    for sample in samples:
                        db.execute('INSERT INTO measurements VALUES(?,?,?,?)', (stream_ref, int(sample['recording_time_ns']), sample['converted_rrd_row_id'], struct.pack('<Id', 1, sample['value'])))
                db.execute('INSERT OR REPLACE INTO evidence VALUES(?,?,?,?)', (stream_ref, 'typed_component_stream', _text(descriptor),
                           _text(dict(exact_values=True, original_rrd_row_ids=True, row_count=len(samples), source_evidence=evidence))))
            task_ref = _ref('hanoi_publisher_task', source_sha)
            db.execute('INSERT INTO evidence VALUES(?,?,?,?)', (task_ref, 'publisher_episode_task_metadata',
                       _text({'source_evidence': evidence, 'file': 'source-metadata.json'}), _text(facts)))
            db.execute('INSERT INTO knowledge VALUES(?,?,?,?,?,?)', (_ref('knowledge', source_sha, 'hanoi_task'), 'hanoi_task',
                       'Publisher task: ' + facts['goal_prompt'] + ' Publisher reports ' + str(facts['completed_moves']) + ' completed moves and outcome ' + str(facts.get('outcome')) + '. These are episode-level metadata, not timestamped visual verification.',
                       '发布者任务：' + facts['goal_prompt'] + '；发布者报告已完成' + str(facts['completed_moves']) + '步，结果为' + str(facts.get('outcome')) + '。这是整段记录的元数据，不是逐帧视觉验证。', SOURCE_URL, 'publisher_episode_metadata'))
            db.execute('INSERT INTO knowledge VALUES(?,?,?,?,?,?)', (_ref('knowledge', source_sha, 'hanoi_scope'), 'hanoi_source_scope',
                       'UR5e robot manipulation with recorded side RGB-D, wrist imagery and thirteen source robot-state channels. Depth units are millimeters; side camera intrinsics are published. Robot-base TCP coordinates are not registered to the side camera; no metric TCP overlay or independently localized ring tracking is supplied.',
                       'UR5e机械臂操作记录包含侧视彩色深度图像、腕部图像以及十三个原始机器人状态通道。深度单位为毫米，发布了侧视相机内参。机器人基座坐标中的TCP未配准到侧视相机；不提供TCP空间叠加或独立定位的圆环跟踪。', SOURCE_URL, 'source_limitations'))
            _coverage(db, 'typed_components', 'available', 'Thirteen original robot-state columns matched to actual RRD sample indices, recorder clocks and RowIds', stream_refs)
            _coverage(db, 'publisher_task_metadata', 'available', 'Original episode plan, initial/target/end states and publisher outcome; no synthesized movement timestamps', [task_ref])
            _coverage(db, 'metric_rgbd_geometry', 'available', 'Original millimeter side depth and published camera intrinsics; source preparer fidelity independently verified', [evidence])
            for capability in ('camera_from_robot_base', 'metric_tcp_overlay', 'frame_resolved_ring_tracking', 'independently_verified_task_success'):
                _coverage(db, capability, 'unavailable', 'No independently verified source evidence; publisher plan/outcome is not frame-resolved observation')

    registry = SpecialistRegistry((HanoiSourceObservations(),), revision='hanoi-source-states-publisher-task/1')
    prepare_semantics(package.root, output, profile='generic', source_path=source, allow_preview=True,
                      specialist_registry=registry, specialist_inputs={'hanoi_source_observations': episode})
    mobile = export_recording(output, package.root, output.with_name(output.name + '.local.json'))
    with SemanticStore(output, package.root) as store:
        paths_by_ref = {row['ref']: row['path'] for row in store.db.execute('SELECT ref,path FROM objects')}
        streams = [stream for stream in store.measurement_streams()['streams'] if paths_by_ref[stream['entity_ref']] in rows]
        if len(streams) != len(CHANNELS):
            raise ValueError('Original robot-state stream count differs')
        for stream in streams:
            path = store.db.execute('SELECT path FROM objects WHERE ref=?', (stream['entity_ref'],)).fetchone()[0]
            stored = list(store.db.execute('SELECT t,row_id,payload FROM measurements WHERE stream=? ORDER BY t,row_id', (stream['ref'],)))
            if len(stored) != len(rows[path]):
                raise ValueError('Compiled robot-state row count differs')
            for actual, original in zip(stored, rows[path]):
                if (actual['t'] != int(original['recording_time_ns']) or actual['row_id'] != original['converted_rrd_row_id']
                        or bytes(actual['payload']) != struct.pack('<Id', 1, original['value'])):
                    raise ValueError('Compiled robot-state observation differs from original')
        checks = {q: len(store.search(q)['matches']) for q in ('RGB-D workbench', '彩色深度工作台', 'UR5e joint_0', 'Wrist camera')}
        if not all(checks.values()):
            raise ValueError('Hanoi source aliases unavailable')
        coverage = store.coverage()
    receipt = dict(binding=binding, semantic_revision=digest(output / 'manifest.json'), portable=mobile,
                   source_files=hashes, typed_streams=len(CHANNELS), measurement_rows=sum(map(len, rows.values())),
                   all_typed_rows_verified_against_original_source=True, task_metadata_scope='publisher_whole_episode',
                   movement_times_available=False, camera_from_robot_base_available=False,
                   bilingual_search=checks, coverage=coverage, application_modified=False)
    output.with_name(output.name + '.verification.json').write_bytes(canonical(receipt))
    return receipt


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ('source', 'package', 'episode', 'provenance', 'output'):
        parser.add_argument('--' + name, type=Path, required=True)
    args = parser.parse_args()
    print(json.dumps(prepare(args.source, args.package, args.episode, args.provenance, args.output), indent=2))


if __name__ == '__main__':
    main()
