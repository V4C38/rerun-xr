#!/usr/bin/env python3
"""Publish source-bound nuScenes annotations and verified ego measurements.

Publisher instances remain inspectable evidence attached to the batched box
entity. No traffic intent, collision cause, or instance-level highlight is
inferred. Radar point clouds do not by themselves expose velocity measurements.
"""
from pathlib import Path
import argparse
import json
import math
import struct
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from assistant.semantic.bundle import prepare_semantics, SemanticStore, _ref, _text, _coverage
from assistant.semantic.mobile import export_recording
from assistant.semantic.package import VerifiedPackage, canonical, digest
from assistant.semantic.preparation_specialists import SpecialistRegistry

URL = 'https://www.nuscenes.org/nuscenes'
TABLES = ('scene', 'sample', 'sample_data', 'sample_annotation', 'instance', 'category', 'attribute', 'ego_pose', 'calibrated_sensor', 'sensor')
ZH = {'vehicle.car': '汽车', 'vehicle.truck': '卡车', 'vehicle.bus.rigid': '公交车',
      'vehicle.bus.bendy': '铰接公交车', 'vehicle.trailer': '挂车',
      'vehicle.construction': '工程车辆', 'vehicle.motorcycle': '摩托车',
      'vehicle.bicycle': '自行车', 'vehicle.emergency.ambulance': '救护车',
      'vehicle.emergency.police': '警车', 'movable_object.trafficcone': '交通锥',
      'movable_object.barrier': '路障', 'movable_object.pushable_pullable': '可推动物体',
      'movable_object.debris': '碎片', 'static_object.bicycle_rack': '自行车架',
      'animal': '动物', 'human.pedestrian.adult': '成年行人',
      'human.pedestrian.child': '儿童行人', 'human.pedestrian.construction_worker': '施工人员',
      'human.pedestrian.police_officer': '警员', 'human.pedestrian.personal_mobility': '个人代步工具',
      'human.pedestrian.stroller': '婴儿车', 'human.pedestrian.wheelchair': '轮椅'}


def read(path):
    path = Path(path)
    if path.is_symlink() or not path.is_file() or path.stat().st_size > 256 * 1024**2:
        raise ValueError('Source metadata missing, linked, or unbounded')
    return json.loads(path.read_bytes(), parse_constant=lambda _: (_ for _ in ()).throw(ValueError('Nonfinite JSON')))


def index(rows):
    if not isinstance(rows, list): raise ValueError('Source table must be an array')
    result = {}
    for row in rows:
        token = row.get('token')
        if not isinstance(token, str) or len(token) != 32 or any(c not in '0123456789abcdef' for c in token) or token in result:
            raise ValueError('Invalid or duplicate publisher token')
        result[token] = row
    return result


def vector(values, n):
    if not isinstance(values, list) or len(values) != n or any(type(v) not in (int, float) or not math.isfinite(v) for v in values):
        raise ValueError('Invalid publisher vector')
    return values


def annotations(tables, scene, lo, hi):
    scenes = [row for row in tables['scene'].values() if row['name'] == scene]
    if len(scenes) != 1: raise ValueError('Selected publisher scene is absent or ambiguous')
    scene_token = scenes[0]['token']
    samples = {token: row for token, row in tables['sample'].items() if row['scene_token'] == scene_token}
    grouped = {}
    for token, row in tables['sample_annotation'].items():
        sample = samples.get(row['sample_token'])
        if sample is None: continue
        time = int(sample['timestamp']) * 1000
        if not lo <= time <= hi: continue
        instance = tables['instance'][row['instance_token']]
        category = tables['category'][instance['category_token']]['name']
        if category not in ZH: raise ValueError('Unreviewed publisher category translation: ' + category)
        value = dict(source_annotation_token=token, source_instance_token=row['instance_token'],
                     source_sample_token=row['sample_token'], time=str(time), category=category,
                     translation=vector(row['translation'], 3), size_width_length_height=vector(row['size'], 3),
                     rotation_wxyz=vector(row['rotation'], 4),
                     attributes=[tables['attribute'][item]['name'] for item in row.get('attribute_tokens', [])],
                     num_lidar_pts=row.get('num_lidar_pts'), num_radar_pts=row.get('num_radar_pts'))
        grouped.setdefault(row['instance_token'], []).append(value)
    for rows in grouped.values():
        rows.sort(key=lambda row: (int(row['time']), row['source_annotation_token']))
        if len({row['time'] for row in rows}) != len(rows): raise ValueError('Duplicate publisher instance sample time')
    return grouped, samples


def expected_ego(tables, samples, lo, hi):
    result = {}
    for row in tables['sample_data'].values():
        if row['sample_token'] not in samples: continue
        time = int(row['timestamp']) * 1000
        if not lo <= time <= hi: continue
        pose = tables['ego_pose'][row['ego_pose_token']]
        p = dict(translation=vector(pose['translation'], 3), rotation_wxyz=vector(pose['rotation'], 4), source_pose_token=pose['token'])
        if time in result and (result[time]['translation'] != p['translation'] or result[time]['rotation_wxyz'] != p['rotation_wxyz']):
            raise ValueError('Source ego poses disagree at the same timestamp')
        result[time] = p
    return result


def rrd_rows(source, tracks, ego):
    """Independently match actual RRD values and AnyValues tokens to source tables."""
    import numpy as np
    import pyarrow as pa
    from rerun.chunk import RrdReader
    expected = {int(row['time']): {} for rows in tracks.values() for row in rows}
    for rows in tracks.values():
        for row in rows: expected[int(row['time'])][row['source_annotation_token']] = row
    seen, poses = set(), {}
    for chunk in RrdReader(source).stream().filter(content=['/world/boxes', '/world/ego'], has_timeline='timestamp'):
        batch = chunk.to_record_batch()
        path = batch.schema.metadata[b'rerun:entity_path'].decode()
        names = batch.schema.names
        if path == '/world/boxes' and 'Boxes3D:centers' not in names: continue
        if path == '/world/ego' and 'Transform3D:translation' not in names: continue
        def col(name):
            matches = [item for item in names if item == name or item.rsplit(':', 1)[-1] == name]
            if len(matches) != 1: raise ValueError('Missing or ambiguous source RRD column: ' + name)
            return batch.column(matches[0])
        for i in range(batch.num_rows):
            time = batch.column('timestamp').cast(pa.int64())[i].as_py()
            row_id = batch.column('rerun.controls.RowId')[i].as_py().hex()
            if path == '/world/ego':
                original = ego.get(time)
                if original is None: raise ValueError('RRD ego pose has no original timestamp')
                xyz = np.asarray(batch.column('Transform3D:translation')[i].as_py(), dtype=np.float32).reshape(-1)
                if not np.array_equal(xyz, np.asarray(original['translation'], dtype=np.float32)):
                    raise ValueError('RRD ego translation differs from source')
                if 'Transform3D:quaternion' in names:
                    q = original['rotation_wxyz']; q = q[1:] + q[:1]
                    if not np.array_equal(np.asarray(batch.column('Transform3D:quaternion')[i].as_py(), dtype=np.float32).reshape(-1), np.asarray(q, dtype=np.float32)):
                        raise ValueError('RRD ego quaternion differs from source')
                value = dict(original, time=str(time), row_id=row_id, source_translation=original['translation'], translation=xyz.tolist())
                if time in poses and poses[time]['translation'] != value['translation']: raise ValueError('Conflicting actual ego rows')
                poses[time] = value
                continue
            tokens = col('source_token')[i].as_py()
            instances, categories = col('instance')[i].as_py(), col('category')[i].as_py()
            centers = np.asarray(batch.column('Boxes3D:centers')[i].as_py(), dtype=np.float32).reshape(-1, 3)
            sizes = np.asarray(batch.column('Boxes3D:half_sizes')[i].as_py(), dtype=np.float32).reshape(-1, 3)
            quaternions = np.asarray(batch.column('Boxes3D:quaternions')[i].as_py(), dtype=np.float32).reshape(-1, 4)
            if time not in expected or not (len(tokens) == len(instances) == len(categories) == len(centers) == len(sizes) == len(quaternions)):
                raise ValueError('RRD publisher box sample shape/time differs')
            if set(tokens) != set(expected[time]) or len(set(tokens)) != len(tokens): raise ValueError('RRD publisher annotation token coverage differs')
            for j, token in enumerate(tokens):
                original = expected[time][token]
                # nuScenes stores width,length,height; Rerun box local axes are length,width,height.
                width, length, height = original['size_width_length_height']
                rotation = original['rotation_wxyz']; xyzw = rotation[1:] + rotation[:1]
                if instances[j] != original['source_instance_token'] or categories[j] != original['category'] or not np.array_equal(centers[j], np.asarray(original['translation'], dtype=np.float32)) or not np.array_equal(sizes[j], np.asarray([length/2, width/2, height/2], dtype=np.float32)) or not np.array_equal(quaternions[j], np.asarray(xyzw, dtype=np.float32)):
                    raise ValueError('RRD publisher box differs from original annotation')
                if token in seen: raise ValueError('Duplicated RRD publisher annotation')
                original['converted_rrd_row_id'] = row_id
                seen.add(token)
    if seen != {row['source_annotation_token'] for rows in tracks.values() for row in rows}: raise ValueError('Publisher annotation rows missing from RRD')
    if len(poses) < 2: raise ValueError('Verified source ego history is missing')
    return sorted(poses.values(), key=lambda row: int(row['time']))


def radar_rows(source, declarations, sample_data, source_root, acquired):
    """Retain compensated velocities only after matching original PCD and RRD."""
    import numpy as np
    import pyarrow as pa
    from rerun.chunk import RrdReader
    from selection_nuscenes import radar_points
    expected = {}
    for row in declarations:
        token = row['source_token']; original = sample_data[token]
        if token in expected or row['timestamp_us'] != original['timestamp']:
            raise ValueError('Radar declaration timestamp/token differs from source')
        path = Path(source_root) / original['filename']; receipt = acquired.get(str(path.resolve()))
        if receipt is None or path.stat().st_size != receipt['bytes'] or digest(path) != receipt['sha256']:
            raise ValueError('Original radar PCD differs from acquisition')
        xyz, fields = radar_points(path); valid = np.isfinite(xyz).all(axis=1)
        if row['source_points'] != len(xyz) or row['delivered_points'] != int(valid.sum()):
            raise ValueError('Radar source/retained point count differs')
        expected[token] = dict(row, path=str(path), source_sha256=receipt['sha256'],
            vectors={'source_velocity_compensated': np.column_stack([fields['vx_comp'][valid], fields['vy_comp'][valid]]).astype('<f4').reshape(-1),
                     'source_rcs': fields['rcs'][valid].astype('<f4'), 'source_dyn_prop': fields['dyn_prop'][valid].astype('<f4')})
    seen = set(); rows = []
    for chunk in RrdReader(source).stream().filter(has_timeline='timestamp'):
        batch = chunk.to_record_batch(); path = batch.schema.metadata[b'rerun:entity_path'].decode()
        if not path.startswith('/world/radars/') or 'Points3D:positions' not in batch.schema.names: continue
        def column(name):
            matches = [field for field in batch.schema.names if field == name or field.rsplit(':', 1)[-1] == name]
            if len(matches) != 1: raise ValueError('Missing or ambiguous radar RRD field: ' + name)
            return batch.column(matches[0])
        for i in range(batch.num_rows):
            tokens = column('source_token')[i].as_py()
            if len(tokens) != 1 or tokens[0] not in expected or tokens[0] in seen: raise ValueError('Radar RRD source token differs or duplicates')
            token = tokens[0]; original = expected[token]
            time = batch.column('timestamp').cast(pa.int64())[i].as_py()
            if path != '/world/radars/' + original['channel'] or time != original['timestamp_us'] * 1000 or column('source_timestamp_us')[i].as_py() != [original['timestamp_us']]:
                raise ValueError('Radar RRD source frame/time differs')
            payloads = {}
            for name, vector in original['vectors'].items():
                actual = np.asarray(column(name)[i].as_py(), dtype='<f4').reshape(-1)
                if not np.array_equal(actual, vector, equal_nan=True): raise ValueError('Radar RRD measurement differs from original PCD')
                payloads[name] = (struct.pack('<I', len(vector)) + vector.tobytes()).hex()
            rows.append(dict(entity_path=path, source_token=token, source_filename=sample_data[token]['filename'],
                source_file_sha256=original['source_sha256'], time=str(time), row_id=batch.column('rerun.controls.RowId')[i].as_py().hex(),
                retained_points=original['delivered_points'], payloads=payloads))
            seen.add(token)
    if seen != set(expected): raise ValueError('Declared original radar rows missing from RRD')
    return rows


def prepare(source, package_path, source_root, provenance_path, output):
    source, package_path, source_root, provenance_path, output = map(Path, (source, package_path, source_root, provenance_path, output))
    package = VerifiedPackage(package_path)
    provenance = read(provenance_path)
    acquisition_path = source_root / 'acquisition.json'
    if not acquisition_path.exists(): acquisition_path = source_root.parent / 'acquisition.json'
    acquisition = read(acquisition_path)
    if digest(source) != package.source_sha or provenance.get('rrd_sha256') != package.source_sha or provenance.get('source_acquisition_sha256') != digest(acquisition_path) or acquisition.get('complete') is not True:
        raise ValueError('nuScenes source/acquisition/replay binding differs')
    metadata_root = Path(provenance['metadata_root'])
    acquired_root = Path(acquisition['source_root']).resolve()
    files = {str((acquired_root / item['path']).resolve()): item for item in acquisition['files']}
    tables, hashes = {}, {}
    for name in TABLES:
        path = metadata_root / (name + '.json')
        item = files.get(str(path.resolve()))
        if item is None or path.stat().st_size != item['bytes'] or digest(path) != item['sha256']:
            raise ValueError('Original nuScenes metadata differs from acquisition: ' + name)
        hashes[name] = digest(path); tables[name] = index(read(path))
    timeline = next(row for row in package.timelines if row['name'] == 'timestamp')
    lo, hi = map(int, timeline['range'])
    tracks, samples = annotations(tables, provenance['scene'], lo, hi)
    poses = rrd_rows(source, tracks, expected_ego(tables, samples, lo, hi))
    radars = radar_rows(source, provenance['radars'], tables['sample_data'], acquired_root, files)
    calibrations = []
    for token in sorted({row['calibrated_sensor_token'] for row in tables['sample_data'].values() if row['sample_token'] in samples}):
        row = tables['calibrated_sensor'][token]; sensor = tables['sensor'][row['sensor_token']]
        calibrations.append(dict(source_calibrated_sensor_token=token, source_sensor_token=row['sensor_token'],
            channel=sensor['channel'], modality=sensor['modality'], translation_sensor_to_ego=vector(row['translation'], 3),
            rotation_sensor_to_ego_wxyz=vector(row['rotation'], 4), camera_intrinsic=row.get('camera_intrinsic', [])))
    artifact = dict(binding=dict(source_sha256=package.source_sha, replay_manifest_sha256=package.identity, store_id=package.store_id),
                    scene=provenance['scene'], timeline='timestamp', metadata_sha256=hashes,
                    source_acquisition_sha256=digest(acquisition_path), converter_provenance_sha256=digest(provenance_path),
                    publisher_tracks=tracks, ego_poses=poses, radar_samples=radars, sensor_calibrations=calibrations)
    class PublisherNuScenes:
        name = 'nuscenes_publisher_source'
        def prepare(self, context, input_artifact):
            db, refs = context.database, context.entity_refs
            if '/world/boxes' not in refs or '/world/ego' not in refs: raise ValueError('nuScenes source entities missing from replay')
            target = context.staging / 'assets/nuscenes-source-evidence.json'; target.parent.mkdir(parents=True, exist_ok=True); target.write_bytes(canonical(artifact))
            evidence = _ref('nuscenes_source', package.source_sha, digest(target))
            db.execute('INSERT INTO evidence VALUES(?,?,?,?)', (evidence, 'verified_original_nuscenes_source', _text({'asset': 'assets/nuscenes-source-evidence.json'}), _text({key: value for key, value in artifact.items() if key not in ('publisher_tracks', 'ego_poses', 'radar_samples')})))
            for instance, rows in sorted(tracks.items()):
                ref = _ref('nuscenes_publisher_track', package.source_sha, instance)
                props = dict(source_instance_token=instance, observations=rows, entity_ref=refs['/world/boxes'], timeline='timestamp', frame='world', units='m', individual_instance_highlight_available=False)
                db.execute('INSERT INTO evidence VALUES(?,?,?,?)', (ref, 'publisher_track_annotations', _text({'source_evidence': evidence, 'source_instance_token': instance}), _text(props)))
                category = rows[0]['category']; names = [category, ZH[category], 'Car' if category == 'vehicle.car' else category]
                for name in set(names):
                    db.execute('INSERT OR IGNORE INTO aliases VALUES(?,?)', (refs['/world/boxes'], name)); db.execute('INSERT INTO search_index VALUES(?,?)', (refs['/world/boxes'], name))
                db.execute('INSERT INTO knowledge VALUES(?,?,?,?,?,?)', (_ref('knowledge', ref), instance, category + ' publisher track ' + instance + '; ' + str(len(rows)) + ' original observations. Attributes describe publisher annotations, not inferred intent.', ZH[category] + '发布者轨迹；非意图推断。', URL, 'publisher_annotation_index'))
                db.execute('INSERT INTO relations VALUES(?,?,?,?)', (refs['/world/boxes'], 'contains_publisher_track', ref, evidence))
            for name in ('Recording vehicle', 'Ego vehicle', '采集车辆'):
                db.execute('INSERT OR IGNORE INTO aliases VALUES(?,?)', (refs['/world/ego'], name)); db.execute('INSERT INTO search_index VALUES(?,?)', (refs['/world/ego'], name))
            for calibration in calibrations:
                ref = _ref('nuscenes_calibration', package.source_sha, calibration['source_calibrated_sensor_token'])
                db.execute('INSERT INTO evidence VALUES(?,?,?,?)', (ref, 'publisher_sensor_calibration', _text({'source_evidence': evidence}), _text(calibration)))
                channel = calibration['channel']
                target_path = '/world/cameras/' + channel + '/image' if calibration['modality'] == 'camera' else '/world/radars/' + channel
                if target_path in refs:
                    for name in (channel, channel.replace('_', ' ').title()):
                        db.execute('INSERT OR IGNORE INTO aliases VALUES(?,?)', (refs[target_path], name)); db.execute('INSERT INTO search_index VALUES(?,?)', (refs[target_path], name))
                    db.execute('INSERT INTO relations VALUES(?,?,?,?)', (refs[target_path], 'has_publisher_calibration', ref, evidence))
                db.execute('INSERT INTO knowledge VALUES(?,?,?,?,?,?)', (_ref('knowledge', ref), channel + '_calibration', channel + ' publisher sensor-to-ego translation and quaternion are available as source calibration evidence. Camera intrinsics, when present, refer to original source pixels.', channel + '发布者传感器标定；相机内参对应原始图像像素。', URL, 'publisher_sensor_calibration'))
            for axis in range(3):
                stream = _ref('nuscenes_ego_translation', package.source_sha, axis)
                descriptor = dict(entity_path='/world/ego', source_component='Transform3D:translation', source_axis=axis, timeline='timestamp', units='m', frame='world', encoding='f64', source_evidence=evidence)
                db.execute('INSERT INTO streams VALUES(?,?,?,?,?,?,?)', (stream, refs['/world/ego'], 'timestamp', 'Transform3D:translation[' + 'xyz'[axis] + ']', 'f64', _text(descriptor), len(poses)))
                for row in poses: db.execute('INSERT INTO measurements VALUES(?,?,?,?)', (stream, int(row['time']), row['row_id'], struct.pack('<Id', 1, row['translation'][axis])))
                db.execute('INSERT INTO evidence VALUES(?,?,?,?)', (stream, 'typed_component_stream', _text(descriptor), _text(dict(original_rrd_row_ids=True, values='original publisher translation, matched to float32 RRD narrowing', row_count=len(poses)))))
            radar_streams = []
            for path in sorted({row['entity_path'] for row in radars}):
                if path not in refs: raise ValueError('Verified radar entity missing from replay')
                selected = [row for row in radars if row['entity_path'] == path]
                for component, unit, meaning in [('source_velocity_compensated', 'm/s', 'Interleaved vx_comp,vy_comp in the source radar sensor axes; ego-motion-compensated, not raw vx,vy and not world-space velocity'), ('source_rcs', 'source_native_radar_cross_section', 'Original rcs field'), ('source_dyn_prop', 'publisher_enum', 'Original dyn_prop code; not a newly inferred motion class')]:
                    stream = _ref('nuscenes_radar', package.source_sha, path, component); radar_streams.append(stream)
                    descriptor = dict(entity_path=path, component=component, encoding='f32', timeline='timestamp', units=unit, meaning=meaning, source_evidence=evidence, point_order='Original finite-XYZ PCD order; includes all publisher dyn_prop states')
                    db.execute('INSERT INTO streams VALUES(?,?,?,?,?,?,?)', (stream, refs[path], 'timestamp', component, 'f32', _text(descriptor), len(selected)))
                    for row in selected: db.execute('INSERT INTO measurements VALUES(?,?,?,?)', (stream, int(row['time']), row['row_id'], bytes.fromhex(row['payloads'][component])))
                    db.execute('INSERT INTO evidence VALUES(?,?,?,?)', (stream, 'typed_component_stream', _text(descriptor), _text(dict(original_rrd_row_ids=True, original_pcd_values=True, row_count=len(selected)))))
            _coverage(db, 'publisher_track_annotations', 'available', 'Original instance/category/attribute tokens and exact annotated sample clocks; actual box rows independently checked', [evidence])
            _coverage(db, 'ego_pose_measurements', 'available', 'Source ego translations verified against converted RRD rows, in original world metre coordinates', [evidence])
            _coverage(db, 'sensor_calibration', 'available', 'Original sensor-to-ego extrinsics and source-pixel camera intrinsics; source metadata hashes independently checked', [evidence])
            _coverage(db, 'individual_instance_highlight', 'unavailable', 'Publisher instances share one batched box representation')
            _coverage(db, 'radar_velocity_measurements', 'available' if radars else 'unavailable', 'Original compensated vx_comp/vy_comp vectors matched to PCD fields and actual RRD rows; raw vx/vy are not exposed as equivalent', radar_streams)
            _coverage(db, 'traffic_action_classification', 'unavailable', 'No crossing, intent, collision or causality classifier has been run')
    registry = SpecialistRegistry((PublisherNuScenes(),), revision='nuscenes-original-source/1')
    prepare_semantics(package.root, output, profile='generic', source_path=source, allow_preview=True, specialist_registry=registry, specialist_inputs={'nuscenes_publisher_source': provenance_path})
    mobile = export_recording(output, package.root, output.with_name(output.name + '.local.json'))
    with SemanticStore(output, package.root) as store:
        checks = {name: len(store.search(name)['matches']) for name in ('Recording vehicle', '采集车辆', 'Car', '汽车')}
        if not all(checks.values()): raise ValueError('nuScenes bilingual source search failed')
        for row in store.db.execute("SELECT ref FROM evidence WHERE kind='publisher_track_annotations'"): store.inspect(row['ref'])
        ego_ref = store.db.execute("SELECT ref FROM objects WHERE path='/world/ego'").fetchone()['ref']
    labels = [dict(names={'en': 'Recording vehicle', 'zh': '采集车辆'}, reference=ego_ref,
        anchor={'space': 'recording_root', 'frame': 'world', 'target_entity': '/world/ego', 'mode': 'original_transform_origin'},
        validity={'timeline': 'timestamp', 'start': poses[0]['time'], 'end': poses[-1]['time']},
        review='original_source_pose_rows_verified', presentation_status='requires_runtime_anchor_binding')]
    result = dict(binding=artifact['binding'], semantic_revision=digest(output / 'manifest.json'), portable=mobile, publisher_tracks=len(tracks), ego_pose_samples=len(poses), radar_samples=len(radars), bilingual_search=checks, labels=labels, actual_anatomy_available=False, traffic_action_classification_available=False)
    output.with_name(output.name + '.verification.json').write_bytes(canonical(result))
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ('source', 'package', 'source-root', 'provenance', 'output'): parser.add_argument('--' + name, type=Path, required=True)
    args = parser.parse_args(); print(json.dumps(prepare(args.source, args.package, args.source_root, args.provenance, args.output), indent=2))


if __name__ == '__main__': main()
