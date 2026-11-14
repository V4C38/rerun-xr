#!/usr/bin/env python3
"""Compile published HO-Cap annotations into a source-bound semantic companion.

The appended annotation container supplies real Rerun RowIds. Original released
NPZ labels and calibration independently supply values and valid joint slots.
No learned model, everyday object-class guess or sensor timestamp is introduced.
"""
from pathlib import Path
import argparse
import json
import struct
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from assistant.semantic.package import canonical, digest, VerifiedPackage
from assistant.semantic.bundle import prepare_semantics, SemanticStore, _ref, _text, _coverage
from assistant.semantic.preparation_specialists import SpecialistRegistry
from assistant.semantic.mobile import export_recording
from selection_hocap_annotations import AnnotationSource, HAND_ORDER_SOURCE

WORLD = '/world/workbench/annotations'
CAMERA = '105322251564'


def selected_indices(selection):
    """Validate the explicit source selection, including an unaligned last frame."""
    fields = [selection.get(key) for key in ('start', 'stop_exclusive', 'step')]
    if any(type(value) is not int for value in fields):
        raise ValueError('Invalid original annotation selection')
    start, stop, step = fields
    if start < 0 or stop <= start or step < 1:
        raise ValueError('Invalid original annotation selection')
    regular = list(range(start, stop, step))
    indices = selection.get('frame_indices', regular)
    with_last = regular if regular[-1] == stop - 1 else regular + [stop - 1]
    if (not isinstance(indices, list) or any(type(value) is not int for value in indices)
            or indices not in (regular, with_last)):
        raise ValueError('Explicit annotation frames differ from original selection')
    return indices


def expected_vectors(frame):
    """Keep source validity masks: a missing joint never becomes a zero vector."""
    import numpy as np
    if not frame['available']:
        raise ValueError('Selected source annotation is missing')
    result = {}
    for index, side in enumerate(frame['hand_sides']):
        valid = frame['hand_valid_3d'][index]
        if valid.any():
            result[WORLD + '/hands/' + side + '/joints'] = dict(
                component='Points3D:positions', values=frame['hands_world'][index][valid].astype(np.float32).reshape(-1),
                source_valid_joint_indices=np.flatnonzero(valid).tolist(), source_side=side)
    for index, name in enumerate(frame['object_ids']):
        if frame['object_valid'][index]:
            result[WORLD + '/objects/' + name] = dict(component='Transform3D:translation',
                values=frame['object_world_poses'][index, :3, 3].astype(np.float32), source_object_id=name)
    return result


def annotation_rows(overlay, expected):
    """Require a one-to-one match between source-valid vectors and actual rows."""
    import numpy as np
    from rerun.chunk import RrdReader
    paths = sorted({path for frame in expected.values() for path in frame})
    found = {path: {} for path in paths}
    for chunk in RrdReader(overlay).stream().filter(content=paths, has_timeline='frame_index'):
        batch = chunk.to_record_batch()
        path = batch.schema.metadata[b'rerun:entity_path'].decode()
        component = 'Points3D:positions' if '/hands/' in path else 'Transform3D:translation'
        if component not in batch.schema.names:
            continue  # A publisher-invalid slot can have a Clear row, not data.
        for index in range(batch.num_rows):
            frame = batch.column('frame_index')[index].as_py()
            value = batch.column(component)[index].as_py()
            if value is None:
                continue
            if frame not in expected or path not in expected[frame] or frame in found[path]:
                raise ValueError('Unexpected, invalid or duplicate source annotation row')
            original = expected[frame][path]
            vector = np.asarray(value, dtype=np.float32).reshape(-1)
            if not np.isfinite(vector).all() or not np.array_equal(vector, original['values']):
                raise ValueError('Annotation RRD vector differs from original calibrated NPZ')
            found[path][frame] = dict(original_frame_index=frame, component=component,
                row_id=batch.column('rerun.controls.RowId')[index].as_py().hex(),
                values=vector.tolist(), **{k:v for k,v in original.items() if k not in ('values', 'component')})
    for path in paths:
        if set(found[path]) != {index for index, frame in expected.items() if path in frame}:
            raise ValueError('Source-valid annotation samples missing from RRD')
    return {path: [rows[index] for index in sorted(rows)] for path, rows in found.items()}


def payload(values):
    return struct.pack('<I' + 'f' * len(values), len(values), *values)


def prepare(source, package_path, variant_path, rawroot, archive, output, *, development=False, source_reference_qualified=False):
    source, package_path, variant_path, rawroot, archive, output = map(Path,
        (source, package_path, variant_path, rawroot, archive, output))
    package = VerifiedPackage(package_path)
    variant = json.loads(variant_path.read_bytes())
    source_sha = digest(source)
    overlay = Path(variant['overlay'])
    report = json.loads((package.root / 'metadata/report.json').read_bytes())
    if (source_sha != package.source_sha or variant['output_sha256'] != source_sha
            or digest(overlay) != variant['overlay_sha256'] or not variant['original_rowids_preserved']
            or (report.get('reference_verified') is not True and not development and not source_reference_qualified)):
        raise ValueError('Immutable source/overlay/native reference proof binding differs')
    timeline = next(t for t in package.timelines if t['name'] == 'frame_index')
    lo, hi = map(int, timeline['range'])
    selection = variant['original_indices']
    indices = selected_indices(selection)
    if not indices or indices[0] != lo or indices[-1] != hi:
        raise ValueError('Original annotation selection differs from replay boundaries')
    expected, evidence_frames = {}, []
    with AnnotationSource(rawroot, archive) as original:
        if original.meta['mano_sides'] != ['right', 'left']:
            raise ValueError('Source physical hand order differs from pinned publisher convention')
        for index in indices:
            frame = original.frame(index, CAMERA)
            expected[index] = expected_vectors(frame)
            evidence_frames.append(dict(original_frame_index=index, source_camera=CAMERA,
                source_member=frame['source_member'], source_member_sha256=frame['source_member_sha256'],
                validation=frame['validation'], classes=frame['classes'],
                valid_joint_indices={side: expected[index].get(WORLD+'/hands/'+side+'/joints', {}).get('source_valid_joint_indices', [])
                                     for side in frame['hand_sides']}))
        source_files = original.source_files
    rows = annotation_rows(overlay, expected)
    identity = dict(source_sha256=source_sha, replay_manifest_sha256=package.identity, store_id=package.store_id)
    artifact = dict(format='rerun-xr-hocap-source-annotations/1', binding=identity,
        original_archive_sha256=digest(archive), overlay_sha256=digest(overlay),
        variant_receipt_sha256=digest(variant_path), source_files=source_files,
        source_revision='2b24836d5e51ad39e56ed4db3fc0c166e755332e',
        hand_order_source=HAND_ORDER_SOURCE, timeline='frame_index', sensor_timestamps=False,
        units='metres', coordinate_frame='released calibrated workbench world',
        measurement_origin='original camera-frame annotations transformed by released camera_to_world; float32 SDK storage',
        row_identity='actual appended annotation RRD RowIds', observations=evidence_frames, streams=rows,
        masks='Original NPZ seg_mask is preserved externally; pixel-mask query/render integration is not qualified')

    class HocapSourceAnnotations:
        name = 'hocap_source_annotations'
        def prepare(self, context, input_artifact):
            db, refs = context.database, context.entity_refs
            target = context.staging / 'assets/hocap-source-annotations.json'
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_bytes(canonical(artifact))
            evidence = _ref('hocap_source_annotations', source_sha, digest(target))
            db.execute('INSERT INTO evidence VALUES(?,?,?,?)', (evidence, 'original_hocap_published_annotations',
                _text({'asset':'assets/hocap-source-annotations.json'}), _text({k:v for k,v in artifact.items() if k not in ('observations','streams')})))
            stream_refs = []
            for path, samples in rows.items():
                if path not in refs:
                    raise ValueError('Published annotation entity absent from prepared replay')
                if '/hands/' in path:
                    side = samples[0]['source_side']
                    names = ['Right hand', '右手'] if side == 'right' else ['Left hand', '左手']
                else:
                    object_id = samples[0]['source_object_id']
                    names = ['Publisher object ' + object_id, '发布数据物体 ' + object_id]
                for name in names:
                    db.execute('INSERT OR IGNORE INTO aliases VALUES(?,?)', (refs[path], name))
                    db.execute('INSERT INTO search_index VALUES(?,?)', (refs[path], name))
                component = samples[0]['component']
                stream = _ref('stream', source_sha, package.store_id, path, 'frame_index', component)
                stream_refs.append(stream)
                descriptor = dict(entity_path=path, component=component, encoding='f32', timeline='frame_index',
                    units='m', coordinate_frame='released calibrated world', source_evidence=evidence,
                    hand_joint_slots='See source_valid_joint_indices per original frame; invalid slots are omitted',
                    source_npz_key='hand_joints_3d' if '/hands/' in path else 'obj_poses')
                db.execute('INSERT INTO streams VALUES(?,?,?,?,?,?,?)',
                    (stream, refs[path], 'frame_index', component, 'f32', _text(descriptor), len(samples)))
                for sample in samples:
                    db.execute('INSERT INTO measurements VALUES(?,?,?,?)',
                        (stream, sample['original_frame_index'], sample['row_id'], payload(sample['values'])))
                db.execute('INSERT INTO evidence VALUES(?,?,?,?)', (stream, 'typed_component_stream', _text(descriptor),
                    _text(dict(exact_values=True, original_rrd_row_ids=True, row_count=len(samples), source_evidence=evidence))))
                db.execute('INSERT INTO relations VALUES(?,?,?,?)', (refs[path], 'has_published_annotation', stream, evidence))
            db.execute('INSERT INTO knowledge VALUES(?,?,?,?,?,?)', (_ref('knowledge', source_sha, 'hocap_scope'), 'hocap_source_scope',
                'Published right/left hand joints and object translations are queryable in metres using released calibration. Objects retain publisher IDs G18_1 to G18_4. frame_index is original; 30 Hz playback is inferred and is not a sensor clock. Original segmentation masks are preserved, but portable pixel-mask queries and camera annotation rendering are not qualified.',
                '可按米查询发布的左右手关节和物体平移，使用发布的标定。物体保留G18_1至G18_4编号。frame_index是原始索引；30 Hz播放是推定值，并非传感器时钟。保留原始分割掩码，但便携像素掩码查询及相机标注渲染尚未验证。',
                'https://irvlutd.github.io/HOCap/', 'source_annotations_and_limitations'))
            _coverage(db, 'typed_components', 'available', 'Published calibrated hand-joint vectors and object translations, matched to actual appended RRD rows', stream_refs)
            _coverage(db, 'physical_hand_identity', 'available', 'Publisher mano_sides and pinned official viewer establish source hand order', [evidence])
            _coverage(db, 'published_segmentation_metadata', 'available', 'Per-frame original NPZ SHA and source class/mask IDs retained in source evidence', [evidence])
            for capability in ('pixel_mask_queries', 'camera_annotation_rendering', 'sensor_timestamps', 'object_mesh_geometry'):
                _coverage(db, capability, 'unavailable', 'Not qualified in this portable companion; original source evidence retained')

    prepare_semantics(package.root, output, profile='generic', source_path=source, allow_preview=True,
        specialist_registry=SpecialistRegistry((HocapSourceAnnotations(),), revision='hocap-published-annotations/1'),
        specialist_inputs={'hocap_source_annotations': variant_path})
    mobile = export_recording(output, package.root, output.with_name(output.name + '.local.json'))
    with SemanticStore(output, package.root) as store:
        streams = store.measurement_streams()['streams']
        if len(streams) != len(rows):
            raise ValueError('Published annotation stream count differs')
        for stream in streams:
            path = store.db.execute('SELECT path FROM objects WHERE ref=?', (stream['entity_ref'],)).fetchone()[0]
            actual = list(store.db.execute('SELECT t,row_id,payload FROM measurements WHERE stream=? ORDER BY t,row_id', (stream['ref'],)))
            if len(actual) != len(rows[path]):
                raise ValueError('Compiled source annotation count differs')
            for saved, original in zip(actual, rows[path]):
                if (saved['t'] != original['original_frame_index'] or saved['row_id'] != original['row_id']
                        or bytes(saved['payload']) != payload(original['values'])):
                    raise ValueError('Compiled annotation values or RowId differ from original')
            first = store.query_measurements(stream['ref'], limit=1)['rows'][0]
            if first['values'] != rows[path][0]['values'] or first['row_id'] != rows[path][0]['row_id']:
                raise ValueError('Production measurement query differs from source')
        searches = {name:len(store.search(name)['matches']) for name in ('Right hand','右手','Left hand','左手','Publisher object G18_1','发布数据物体 G18_1')}
        if not all(searches.values()):
            raise ValueError('Bilingual annotation aliases unavailable')
        coverage = store.coverage()
    receipt = dict(binding=identity, semantic_revision=digest(output/'manifest.json'), portable=mobile,
        typed_streams=len(rows), measurement_rows=sum(map(len,rows.values())), source_frames=len(indices),
        source_range_inclusive=[lo,hi], source_step=selection['step'],
        all_typed_rows_verified_against_original_source=True, bilingual_search=searches, coverage=coverage,
        pixel_mask_queries_qualified=False, runtime_label_presentation_qualified=False,
        native_reference_qualification='Separate source-bound artifact pipeline; not certified by semantic preparation',
        application_modified=False)
    output.with_name(output.name+'.verification.json').write_bytes(canonical(receipt))
    return receipt


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ('source','package','variant','rawroot','archive','output'):
        parser.add_argument('--'+name, type=Path, required=True)
    parser.add_argument('--development',action='store_true',help='Compile source annotations before final native reference qualification without qualifying the package')
    args = parser.parse_args()
    print(json.dumps(prepare(args.source,args.package,args.variant,args.rawroot,args.archive,args.output,development=args.development), indent=2))


if __name__ == '__main__': main()
