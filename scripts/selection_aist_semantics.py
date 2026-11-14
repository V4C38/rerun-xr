#!/usr/bin/env python3
"""Compile original AIST qpos and reviewed visual bookmarks into real knowledge.

Uses the production SpecialistRegistry, semantic compiler and mobile exporter.
No cloth mask, gripper identity, metric geometry or continuous tracking is added.
"""
from pathlib import Path
import argparse
import hashlib
import json
import math
import struct
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from assistant.semantic.package import canonical, digest, VerifiedPackage
from assistant.semantic.bundle import prepare_semantics, SemanticStore, _ref, _text, _coverage
from assistant.semantic.preparation_specialists import SpecialistRegistry
from assistant.semantic.mobile import export_recording
from selection_aist import jpeg_payload, nominal_time_ns

FRAME_BOOKMARKS = (0, 200, 400, 600, 800, 999)
BOOKMARK_ZH = ('可见皱成一团的灰色织物', '织物在画面中展开拉伸', '桌面上可见宽矩形织物',
               '可见长条折叠织物', '正在进一步折叠', '桌面上可见紧凑折好的织物')


def joint_rows(source, hdf5):
    """Read actual converted RRD RowIds and compare all values to original qpos."""
    import h5py
    import pyarrow as pa
    from rerun.chunk import RrdReader
    with h5py.File(hdf5, 'r') as original:
        qpos = original['observations/qpos'][:]
        rate = float(original.attrs['frame_rate'])
    if qpos.ndim != 2 or qpos.shape[1] != 14 or not math.isfinite(rate) or rate <= 0:
        raise ValueError('Expected original fourteen-channel qpos and declared rate')
    paths = [f'/joints/measured/{channel}' for channel in range(14)]
    rows = {path: {} for path in paths}
    stream = RrdReader(source).stream().filter(content=paths, has_timeline='nominal_time')
    for chunk in stream:
        batch = chunk.to_record_batch()
        path = batch.schema.metadata[b'rerun:entity_path'].decode()
        channel = int(path.rsplit('/', 1)[1])
        frames = batch.column('frame_index')
        ticks = batch.column('nominal_time').cast(pa.int64())
        values = batch.column('Scalars:scalars')
        row_ids = batch.column('rerun.controls.RowId')
        for row in range(batch.num_rows):
            frame = frames[row].as_py()
            tick = ticks[row].as_py()
            value = values[row].as_py()
            if frame in rows[path] or not 0 <= frame < len(qpos) or tick != nominal_time_ns(frame, rate):
                raise ValueError('Duplicate, missing or inconsistent original frame/derived clock')
            if value != [float(qpos[frame, channel])] or not math.isfinite(value[0]):
                raise ValueError('RRD measured channel differs from original qpos')
            rows[path][frame] = dict(original_frame_index=frame, nominal_time_ns=str(tick),
                                    converted_rrd_row_id=row_ids[row].as_py().hex(), value=value[0])
    expected = set(range(len(qpos)))
    if any(set(values) != expected for values in rows.values()):
        raise ValueError('Incomplete source joint history')
    return {path: [values[i] for i in range(len(qpos))] for path, values in rows.items()}, rate


def reviewed_bookmarks(review, enrichment, enrichment_sha, source_sha, hdf5_sha, hdf5):
    import h5py
    if (review.get('enrichment_sha256') != enrichment_sha or review.get('source_hdf5_sha256') != hdf5_sha
            or review.get('showcase_rrd_sha256') != source_sha or enrichment.get('source_hdf5_sha256') != hdf5_sha
            or enrichment.get('showcase_rrd_sha256') != source_sha):
        raise ValueError('Review/source/enrichment binding differs')
    accepted = review.get('bookmarks', [])
    if tuple(int(row['frame_index']) for row in accepted) != FRAME_BOOKMARKS:
        raise ValueError('Expected six explicitly reviewed source observations')
    evidence_rows = {int(row['frame_index']): row for row in enrichment['rows']}
    result = []
    with h5py.File(hdf5, 'r') as original:
        rate = float(original.attrs['frame_rate'])
        for reviewed in accepted:
            frame = int(reviewed['frame_index'])
            if reviewed.get('review') != 'passed_as_visual_observation':
                raise ValueError('Bookmark lacks visual review')
            observed = evidence_rows[frame]
            raw = original['observations/images/cam_high'][frame].tobytes()
            padded_sha = hashlib.sha256(raw).hexdigest()
            jpeg_sha = hashlib.sha256(jpeg_payload(raw)).hexdigest()
            nominal = str(nominal_time_ns(frame, rate))
            if (observed['camera'] != 'cam_high' or observed['entity_path'] != '/cameras/cam_high/rgb'
                    or observed['original_padded_payload_sha256'] != padded_sha or observed['jpeg_container_sha256'] != jpeg_sha
                    or observed['nominal_time_ns'] != nominal or reviewed['nominal_time_ns'] != nominal):
                raise ValueError('Reviewed bookmark image payload/clock differs from original')
            result.append(dict(original_frame_index=frame, nominal_time_ns=nominal, camera='cam_high',
                               camera_entity='/cameras/cam_high/rgb', original_padded_payload_sha256=padded_sha,
                               jpeg_container_sha256=jpeg_sha, description=reviewed['description'],
                               review='passed_as_visual_observation', validity='exact_source_sample_only'))
    return result


def prepare(source, package_path, hdf5, gate_path, review_path, enrichment_path, output):
    source, package_path, hdf5, gate_path, review_path, enrichment_path, output = map(Path,
        (source, package_path, hdf5, gate_path, review_path, enrichment_path, output))
    package = VerifiedPackage(package_path)
    source_sha, hdf5_sha = digest(source), digest(hdf5)
    gate = json.loads(gate_path.read_bytes())
    if (source_sha != package.source_sha or gate.get('output_sha256') != source_sha
            or gate.get('source_sha256') != hdf5_sha or gate.get('result') != 'passed'
            or gate.get('nominal_time', {}).get('verified') is not True):
        raise ValueError('Source/package/independent fidelity proof binding differs')
    review = json.loads(review_path.read_bytes())
    enrichment = json.loads(enrichment_path.read_bytes())
    bookmarks = reviewed_bookmarks(review, enrichment, digest(enrichment_path), source_sha, hdf5_sha, hdf5)
    rows, rate = joint_rows(source, hdf5)
    timeline = next(t for t in package.timelines if t['name'] == 'nominal_time')
    lo, hi = map(int, timeline['range'])
    if any(not lo <= int(row['nominal_time_ns']) <= hi for values in rows.values() for row in values):
        raise ValueError('Source measurement escapes immutable replay range')
    identity = dict(source_sha256=source_sha, replay_manifest_sha256=package.identity, store_id=package.store_id)
    artifact = dict(format='rerun-xr-aist-source-observations/1', binding=identity,
                    source_hdf5_sha256=hdf5_sha, independent_gate_sha256=digest(gate_path),
                    review_sha256=digest(review_path), enrichment_sha256=digest(enrichment_path),
                    timeline='nominal_time', source_index='frame_index', declared_frame_rate=rate,
                    sensor_timestamps=False, nominal_time_formula='floor(frame_index*1e9/declared_file_frame_rate)',
                    qpos=rows, bookmarks=bookmarks,
                    row_identity='Actual converted RRD RowIds; the original HDF5 supplies sample indices, not Rerun RowIds',
                    excluded=['unapproved masks', 'physical gripper assignment', 'metric cloth geometry', 'continuous tracking'])

    class AistSourceObservations:
        name = 'aist_source_observations'
        def prepare(self, context, input_artifact):
            db, refs = context.database, context.entity_refs
            target = context.staging / 'assets/aist-source-observations.json'
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_bytes(canonical(artifact))
            evidence = _ref('aist_source_observations', source_sha, digest(target))
            db.execute('INSERT INTO evidence VALUES(?,?,?,?)', (evidence, 'original_aist_qpos_and_reviewed_images',
                _text({'asset': 'assets/aist-source-observations.json'}), _text({k:v for k,v in artifact.items() if k != 'qpos'})))
            for path, names in [('/cameras/cam_high/rgb', ['Overhead camera', '俯视相机', 'Cloth-folding overhead view', '织物折叠俯视画面']),
                                ('/cameras/cam_left_wrist/rgb', ['Dataset left wrist camera', '数据集左腕相机']),
                                ('/cameras/cam_right_wrist/rgb', ['Dataset right wrist camera', '数据集右腕相机'])]:
                for name in names:
                    db.execute('INSERT OR IGNORE INTO aliases VALUES(?,?)', (refs[path], name))
                    db.execute('INSERT INTO search_index VALUES(?,?)', (refs[path], name))
            stream_refs = []
            for path, samples in rows.items():
                ref = refs[path]
                channel = int(path.rsplit('/', 1)[1])
                for name in [f'Measured joint channel {channel}', f'关节测量通道{channel}']:
                    db.execute('INSERT OR IGNORE INTO aliases VALUES(?,?)', (ref, name))
                    db.execute('INSERT INTO search_index VALUES(?,?)', (ref, name))
                stream_ref = _ref('stream', source_sha, package.store_id, path, 'nominal_time', 'Scalars:scalars')
                stream_refs.append(stream_ref)
                descriptor = dict(entity_path=path, component='Scalars:scalars', encoding='f64', timeline='nominal_time',
                                  source_hdf5_dataset='/observations/qpos', source_channel=channel,
                                  units='source_native_position_units', physical_unit_verified=False,
                                  row_id_origin='converted RRD', source_evidence=evidence)
                db.execute('INSERT INTO streams VALUES(?,?,?,?,?,?,?)',
                    (stream_ref, ref, 'nominal_time', 'Scalars:scalars', 'f64', _text(descriptor), len(samples)))
                for sample in samples:
                    db.execute('INSERT INTO measurements VALUES(?,?,?,?)', (stream_ref, int(sample['nominal_time_ns']),
                        sample['converted_rrd_row_id'], struct.pack('<Id', 1, sample['value'])))
                db.execute('INSERT INTO evidence VALUES(?,?,?,?)', (stream_ref, 'typed_component_stream', _text(descriptor),
                    _text(dict(exact_values=True, original_rrd_row_ids=True, row_count=len(samples), source_evidence=evidence))))
            for index, bookmark in enumerate(bookmarks):
                ref = _ref('aist_visual_bookmark', source_sha, bookmark['original_frame_index'])
                db.execute('INSERT INTO evidence VALUES(?,?,?,?)', (ref, 'reviewed_source_image_bookmark',
                    _text({'source_evidence': evidence, 'original_frame_index': bookmark['original_frame_index']}), _text(bookmark)))
                db.execute('INSERT INTO knowledge VALUES(?,?,?,?,?,?)', (_ref('knowledge', ref), 'aist_visual_bookmark_' + str(index),
                    bookmark['description'] + '; original frame ' + str(bookmark['original_frame_index']) + '; nominal playback tick ' + bookmark['nominal_time_ns'] + '. Exact visual observation only.',
                    BOOKMARK_ZH[index] + '；原始帧' + str(bookmark['original_frame_index']) + '；标称播放时间刻度' + bookmark['nominal_time_ns'] + '。仅为该帧的视觉观察。',
                    'https://aistairc.github.io/aist_bimanip_site/', 'reviewed_exact_sample_observation'))
                db.execute('INSERT INTO relations VALUES(?,?,?,?)', (refs['/cameras/cam_high/rgb'], 'has_reviewed_bookmark', ref, evidence))
            db.execute('INSERT INTO knowledge VALUES(?,?,?,?,?,?)', (_ref('knowledge', source_sha, 'aist_scope'), 'aist_source_scope',
                'The source task is fold_big_towel. Original measured qpos values and camera labels are available. Joint units and gripper distances are not calibrated. nominal_time derives from the file-declared 50 Hz and is not a sensor clock. No cloth mask or 3D cloth model is qualified.',
                '源任务是fold_big_towel。可查询原始qpos测量值和相机标注。未校准关节物理单位或夹爪距离。nominal_time由文件声明的50 Hz推导，不是传感器时钟。没有合格的织物掩码或三维织物模型。',
                'https://aistairc.github.io/aist_bimanip_site/', 'source_limitations'))
            _coverage(db, 'typed_components', 'available', 'Fourteen original qpos channels matched to actual converted RRD Scalar rows; source-native units only', stream_refs)
            _coverage(db, 'reviewed_visual_bookmarks', 'available', 'Six exact source-image observations with original sample/payload hashes', [evidence])
            for capability in ('object_segmentation', 'metric_cloth_geometry', 'physical_gripper_targets', 'continuous_object_tracking'):
                _coverage(db, capability, 'unavailable', 'Not qualified by source review; no masks or physical/metric anchors installed')

    registry = SpecialistRegistry((AistSourceObservations(),), revision='aist-original-qpos-reviewed-images/1')
    prepare_semantics(package.root, output, profile='generic', source_path=source, allow_preview=True,
                      specialist_registry=registry, specialist_inputs={'aist_source_observations': hdf5})
    portable = output.with_name(output.name + '.local.json')
    mobile = export_recording(output, package.root, portable)
    with SemanticStore(output, package.root) as store:
        streams = store.measurement_streams()['streams']
        if len(streams) != 14 or any(s['row_count'] != len(next(iter(rows.values()))) for s in streams):
            raise ValueError('Typed source stream import incomplete')
        checks = {q: len(store.search(q)['matches']) for q in ('Overhead camera', '俯视相机', 'Measured joint channel 0', '关节测量通道0')}
        if not all(checks.values()): raise ValueError('Bilingual source aliases unavailable')
        for stream in streams:
            sample = store.query_measurements(stream['ref'], limit=1)['rows'][0]
            path = store.db.execute('SELECT path FROM objects WHERE ref=?', (stream['entity_ref'],)).fetchone()[0]
            if sample['row_id'] != rows[path][0]['converted_rrd_row_id'] or sample['values'] != [rows[path][0]['value']]:
                raise ValueError('Typed API query differs from original source row')
            stored = list(store.db.execute('SELECT t,row_id,payload FROM measurements WHERE stream=? ORDER BY t,row_id', (stream['ref'],)))
            if len(stored) != len(rows[path]): raise ValueError('Stored source measurement count differs')
            for actual_row, original_row in zip(stored, rows[path]):
                if (actual_row['t'] != int(original_row['nominal_time_ns'])
                        or actual_row['row_id'] != original_row['converted_rrd_row_id']
                        or bytes(actual_row['payload']) != struct.pack('<Id', 1, original_row['value'])):
                    raise ValueError('Compiled typed measurement differs from original source observation')
        bookmark_refs = [r[0] for r in store.db.execute("SELECT ref FROM evidence WHERE kind='reviewed_source_image_bookmark'")]
        for ref in bookmark_refs: store.inspect(ref)
        coverage = store.coverage()
    receipt = dict(binding=identity, semantic_revision=digest(output / 'manifest.json'), portable=mobile,
                   source_hdf5_sha256=hdf5_sha, typed_streams=14, measurement_rows=sum(map(len, rows.values())),
                   all_typed_rows_verified_against_original_source=True,
                   reviewed_exact_sample_bookmarks=len(bookmarks), bookmark_refs=bookmark_refs,
                   bilingual_search=checks, coverage=coverage, physical_unit_verified=False,
                   application_modified=False, runtime_label_presentation_qualified=False)
    output.with_name(output.name + '.verification.json').write_bytes(canonical(receipt))
    return receipt


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ('source', 'package', 'hdf5', 'gate', 'review', 'enrichment', 'output'):
        parser.add_argument('--' + name, type=Path, required=True)
    args = parser.parse_args()
    print(json.dumps(prepare(args.source, args.package, args.hdf5, args.gate, args.review, args.enrichment, args.output), indent=2))


if __name__ == '__main__': main()
