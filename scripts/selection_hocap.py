#!/usr/bin/env python3
"""Acquire/inventory/convert one HO-Cap sequence from pinned original artifacts.

Uses the publisher's HF per-sequence TAR, not a whole subject. Implements raw
format reading independently; does not import GPL toolkit or restricted MANO
models. Geometry is source RGB-D only. Timeline retains original frame indices.
"""
from __future__ import annotations

import argparse
import hashlib
import io
import json
from pathlib import Path, PurePosixPath
import re
import shutil
import subprocess
import tarfile
import urllib.request

from selection_aist import digest, require_space, write_json

REVISION = '2b24836d5e51ad39e56ed4db3fc0c166e755332e'
REPOSITORY = 'JWRoboticsVision/HO-Cap-Dataset'
SEQUENCE = 'subject_5/20231027_113202'
ARTIFACTS = {
    'images': ('subject_5-20231027_113202.tar', 1286563840, 'aeb77f4be3d14157f75b3f583ad9eaa122e6ad871f6fe3ccbc121d9f59f443ef'),
    'calibration': ('calibration.tar', 51200, '4f06f92b8d3e86586794bf33ed22bf97010716c212afcb76ef7199e640566fdb'),
    'labels': ('sequence_labels.tar', 40478720, 'be3be5f9e5beacab45d75d996c96d3fc959a6d822e31e402214ca899342416e2'),
    'models': ('models.tar', 135690240, '122d6b50120bbebbf6c9f8ee0514e27860db6791dd66b1d18fc19766ee716a15'),
}
FORMAT_SOURCE = 'https://github.com/IRVLUTD/HO-Cap/blob/main/hocap_toolkit/loaders/sequence_loader.py'
PANEL_CAMERAS = ('105322251564', '105322251225', '108222250342')
TABLE_BOUNDS = (-0.60, 0.60, -0.35, 0.35, -0.01, 0.80)


def table_cloud(depth, rgb, camera, stride=2):
    """Explicitly derived, cropped calibrated RGB-D geometry in publisher world.

    The publisher loader backprojects released depth with color intrinsics and
    millimetres/1000, then transforms by inv(tag_1) @ camera_to_master. Original
    inputs are logged separately. No hole filling, learned depth or MANO model.
    """
    import numpy as np
    if stride < 1: raise ValueError('Cloud stride must be positive')
    intr = camera['intrinsics']['color']
    sampled = np.asarray(depth)[::stride, ::stride]
    v, u = np.mgrid[0:depth.shape[0]:stride, 0:depth.shape[1]:stride]
    z = sampled.astype(np.float64) / 1000
    positions = np.stack(((u - intr['ppx']) * z / intr['fx'],
                          (v - intr['ppy']) * z / intr['fy'], z), axis=-1).reshape(-1, 3)
    transform = np.asarray(camera['camera_to_world'])
    positions = positions @ transform[:3, :3].T + transform[:3, 3]
    colors = np.asarray(rgb)[::stride, ::stride].reshape(-1, 3)
    keep = sampled.reshape(-1) > 0
    for axis in range(3):
        keep &= (positions[:, axis] > TABLE_BOUNDS[axis * 2]) & (positions[:, axis] < TABLE_BOUNDS[axis * 2 + 1])
    keep &= np.isfinite(positions).all(axis=1)
    return positions[keep].astype(np.float32), colors[keep]


def frame_selection(count, start=0, stop=None, step=3, include_last=True):
    stop = count if stop is None else stop
    if step < 1 or start < 0 or not start < stop <= count:
        raise ValueError('Invalid original frame selection')
    indices = list(range(start, stop, step))
    if include_last and indices[-1] != stop - 1:
        indices.append(stop - 1)
    return indices


def table_depth(depth, camera):
    """Original full-grid scalar samples, zero outside the calibrated table ROI.

    Keep the original pixel grid and K so native registered RGB-D pairing can
    reduce samples while preserving the original pixel index for every point.
    """
    import numpy as np
    depth = np.asarray(depth)
    if depth.ndim != 2 or depth.dtype.kind not in 'ui' or depth.min() < 0 or depth.max() > 65535:
        raise ValueError('Expected original uint16 metric depth grid')
    intr = camera['intrinsics']['color']
    v, u = np.mgrid[:depth.shape[0], :depth.shape[1]]
    z = depth.astype(np.float64) / 1000
    positions = np.stack(((u - intr['ppx']) * z / intr['fx'],
                          (v - intr['ppy']) * z / intr['fy'], z), axis=-1)
    transform = np.asarray(camera['camera_to_world'])
    positions = positions @ transform[:3, :3].T + transform[:3, 3]
    keep = depth > 0
    for axis in range(3):
        keep &= (positions[:, :, axis] > TABLE_BOUNDS[axis * 2]) & (positions[:, :, axis] < TABLE_BOUNDS[axis * 2 + 1])
    keep &= np.isfinite(positions).all(axis=2)
    return np.where(keep, depth, 0).astype(np.uint16)


def presentation_jpeg(path, quality=85, stride=1):
    from PIL import Image
    with Image.open(path) as image:
        output = io.BytesIO()
        image = image.convert('RGB')
        if stride != 1:
            import numpy as np
            image = Image.fromarray(np.asarray(image)[::stride, ::stride])
        image.save(output, format='JPEG', quality=quality, optimize=True)
    return output.getvalue()


def convert_rgbd(root, output, start=0, stop=None, step=3, include_last=True, all_cameras=True):
    """Full-span registered RGB-D: genuine depth, no baked PNTS duplication."""
    import numpy as np
    from PIL import Image
    import rerun as rr
    import rerun.blueprint as rrb
    report = inventory(root)
    indices = frame_selection(int(report['metadata']['num_frames']), start, stop, step, include_last)
    output = Path(output)
    temporary = output.with_name(output.name + '.part')
    if output.exists() or temporary.exists():
        raise ValueError('Output or unfinished output already exists')
    output.parent.mkdir(parents=True, exist_ok=True)
    require_space(output, 512 * 1024**2)
    sequence = Path(root) / SEQUENCE
    serials = list(report['cameras']) if all_cameras else list(PANEL_CAMERAS)
    recording = rr.RecordingStream('selection-hocap-hand-object-interaction')
    recording.save(str(temporary))
    completed = False
    try:
        recording.send_blueprint(rrb.Blueprint(rrb.Horizontal(
            rrb.Spatial3DView(name='Calibrated RGB-D workbench', origin='/world',
                contents=[f'/world/cameras/{s}/depth' for s in serials]),
            rrb.Vertical(*[rrb.Spatial2DView(name=f'RGB camera {s}', origin=f'/world/cameras/{s}',
                contents=[f'/world/cameras/{s}/rgb']) for s in PANEL_CAMERAS]), column_shares=[2, 1])))
        recording.log('/world', rr.ViewCoordinates.RIGHT_HAND_Z_UP, static=True)
        recording.log('/provenance', rr.TextDocument(json.dumps(report, indent=2)), static=True)
        for serial in serials:
            camera = report['cameras'][serial]
            transform, intr = np.asarray(camera['camera_to_world']), camera['intrinsics']['color']
            stride = 1 if serial in PANEL_CAMERAS else 2
            path = '/world/cameras/' + serial
            recording.log(path, rr.Transform3D(translation=transform[:3, 3], mat3x3=transform[:3, :3]), static=True)
            recording.log(path, rr.Pinhole(focal_length=[intr['fx']/stride, intr['fy']/stride], principal_point=[intr['ppx']/stride, intr['ppy']/stride],
                resolution=[intr['width']//stride, intr['height']//stride], camera_xyz=rr.ViewCoordinates.RDF), static=True)
        for index in indices:
            recording.set_time('frame_index', sequence=index)
            for serial in serials:
                path = '/world/cameras/' + serial
                stride = 1 if serial in PANEL_CAMERAS else 2
                recording.log(path + '/rgb', rr.EncodedImage(contents=presentation_jpeg(sequence / serial / f'color_{index:06d}.jpg', stride=stride), media_type='image/jpeg'))
                with Image.open(sequence / serial / f'depth_{index:06d}.png') as source:
                    depth = table_depth(np.asarray(source), report['cameras'][serial])[::stride, ::stride]
                recording.log(path + '/depth', rr.DepthImage(depth, meter=1000, point_fill_ratio=.6))
        recording.flush()
        recording.disconnect()
        temporary.rename(output)
        completed = True
    finally:
        if not completed:
            recording.disconnect()
            temporary.unlink(missing_ok=True)
    report.update(output=str(output.resolve()), output_sha256=digest(output), output_bytes=output.stat().st_size,
        source_selection=dict(start=indices[0], stop_exclusive=indices[-1] + 1, step=step, frame_indices=indices),
        selected_rgb_panels=list(PANEL_CAMERAS), selected_depth_cameras=serials, rerun_sdk=rr.__version__,
        presentation_cadence=dict(source_fps=None, inferred_nominal_fps=30, duration_seconds=(indices[-1]-indices[0])/30),
        derived_workbench=dict(representation='native registered scalar depth', table_bounds_m=list(TABLE_BOUNDS),
            depth_source_resolutions={s:[report['metadata']['realsense']['width']//(1 if s in PANEL_CAMERAS else 2),report['metadata']['realsense']['height']//(1 if s in PANEL_CAMERAS else 2)] for s in serials},
            recommended_max_depth_px=76800, recommended_depth_rate=10,
            original_uint16_values_retained_inside_bounds=True, outside_bounds=0, baked_point_clouds=False),
        modifications='All eight source camera perspectives retained when all_cameras enabled. Three visible RGB streams re-encoded JPEG quality85 optimize at original 640x480. Five supplemental hidden RGB/depth streams sample exact source pixels [::2,::2] at320x240 with K divided by2 and unchanged calibrated world poses. RGB is not masked. Calibrated table ROI masks depth outside bounds to zero; native sample reduction is declared separately; original source files retained externally')
    write_json(output.with_suffix('.provenance.json'), report)
    return report


def verify_rgbd(root, recording, start=0, stop=None, step=3, include_last=True, all_cameras=True):
    """Compare every scalar and encoded RGB sample to the declared source recipe."""
    import numpy as np
    from PIL import Image
    from rerun.chunk import RrdReader
    root, recording = Path(root), Path(recording)
    sequence = root / SEQUENCE
    meta = load_yaml(sequence / 'meta.yaml')
    cameras = calibration(root, meta)
    indices = frame_selection(int(meta['num_frames']), start, stop, step, include_last)
    expected = set(indices)
    serials = list(cameras) if all_cameras else list(PANEL_CAMERAS)
    seen = {f'/world/cameras/{s}/{kind}':set() for s in serials for kind in ('rgb','depth')}
    seen_pinholes = set()
    identity = digest(recording)
    for chunk in RrdReader(recording).stream():
        batch = chunk.to_record_batch()
        path = batch.schema.metadata[b'rerun:entity_path'].decode()
        if path.rsplit('/', 1)[-1] in serials and 'Pinhole:image_from_camera' in batch.schema.names:
            serial = path.rsplit('/', 1)[-1]
            stride = 1 if serial in PANEL_CAMERAS else 2
            intr = cameras[serial]['intrinsics']['color']
            expected_k = np.asarray([intr['fx']/stride,0,0,0,intr['fy']/stride,0,intr['ppx']/stride,intr['ppy']/stride,1],dtype=np.float32)
            actual_k = np.asarray(batch.column('Pinhole:image_from_camera')[0].as_py(),dtype=np.float32).reshape(-1)
            actual_size = np.asarray(batch.column('Pinhole:resolution')[0].as_py()).reshape(-1)
            if serial in seen_pinholes or not np.array_equal(actual_k,expected_k) or actual_size.tolist() != [intr['width']//stride,intr['height']//stride]:
                raise ValueError('Source-calibrated pinhole does not match the declared pixel grid')
            seen_pinholes.add(serial)
        if path == '/world/workbench/points':
            raise ValueError('Baked point clouds must not duplicate registered depth')
        if path not in seen:
            continue
        serial, kind = path.split('/')[-2:]
        stride = 1 if serial in PANEL_CAMERAS else 2
        for row in range(batch.num_rows):
            index = batch.column('frame_index')[row].as_py()
            if index not in expected or index in seen[path]:
                raise ValueError('Unexpected or duplicate source sample')
            seen[path].add(index)
            component = 'EncodedImage:blob' if kind == 'rgb' else 'DepthImage:buffer'
            actual = batch.column(component)[row].values[0].values.to_numpy(zero_copy_only=False).tobytes()
            if kind == 'rgb':
                correct = presentation_jpeg(sequence / serial / f'color_{index:06d}.jpg', stride=stride)
            else:
                if batch.column('DepthImage:meter')[row].as_py() != [1000.0]:
                    raise ValueError('Metric depth scale differs')
                formats = batch.column('DepthImage:format')[row].as_py()
                if len(formats) != 1 or (formats[0]['width'], formats[0]['height'], formats[0]['channel_datatype']) != (meta['realsense']['width']//stride, meta['realsense']['height']//stride, 8):
                    raise ValueError('Original depth grid or uint16 datatype differs')
                with Image.open(sequence / serial / f'depth_{index:06d}.png') as image:
                    correct = table_depth(np.asarray(image), cameras[serial])[::stride, ::stride].tobytes()
            if actual != correct:
                raise ValueError(f'RGB-D payload differs from declared recipe: {path}/{index}')
    if seen_pinholes != set(serials) or any(found != expected for found in seen.values()) or digest(recording) != identity:
        raise ValueError('Missing sample or recording changed during verification')
    return dict(result='passed', output_sha256=identity, selected_indices=indices, samples_per_stream=len(indices),
        streams={path:len(found) for path,found in seen.items()}, baked_point_clouds=False,
        fidelity='Every JPEG equals deterministic quality85 encoding of its declared source pixel grid (full primary; stride2 supplemental); every retained depth uint16 equals its original source value; only calibrated outside-table depth pixels become zero',
        sensor_timestamps=False, sensor_fps=None, qualification='source-to-RRD recipe fidelity; runtime/device qualification separate')


def artifact_url(kind):
    return f'https://huggingface.co/datasets/{REPOSITORY}/resolve/{REVISION}/{ARTIFACTS[kind][0]}'


def probe():
    """Bounded publisher metadata and small calibration check; no raw acquisition."""
    url = f'https://huggingface.co/api/datasets/{REPOSITORY}/tree/{REVISION}?recursive=true&limit=1000'
    with urllib.request.urlopen(url, timeout=60) as response:
        payload = response.read(1024**2 + 1)
    if len(payload) > 1024**2: raise ValueError('Publisher metadata exceeds probe budget')
    entries = {item['path']: item for item in json.loads(payload)}
    results = {}
    for kind, (name, size, checksum) in ARTIFACTS.items():
        entry = entries[name]
        if entry['size'] != size or entry.get('lfs', {}).get('oid') != checksum:
            raise ValueError('Publisher LFS metadata differs from source pins')
        results[kind] = dict(name=name, bytes=size, sha256=checksum, source_url=artifact_url(kind))
    with urllib.request.urlopen(artifact_url('calibration'), timeout=60) as response:
        calibration_bytes = response.read(65537)
    import hashlib
    if len(calibration_bytes) != ARTIFACTS['calibration'][1] or hashlib.sha256(calibration_bytes).hexdigest() != ARTIFACTS['calibration'][2]:
        raise ValueError('Small calibration artifact differs from source pin')
    with tarfile.open(fileobj=io.BytesIO(calibration_bytes), mode='r:') as archive:
        members = [dict(name=m.name, bytes=m.size) for m in archive if m.isfile()]
    return dict(source_revision=REVISION, selected_sequence=SEQUENCE, artifacts=results,
                calibration_archive_members=members, network_payload_bytes=len(payload) + len(calibration_bytes),
                qualification='publisher metadata and calibration archive verified; selected episode not acquired, duration and rendering not validated')


def acquire(kind, directory):
    name, expected_bytes, expected_sha = ARTIFACTS[kind]
    target = Path(directory) / name
    if target.exists():
        if target.stat().st_size != expected_bytes or digest(target) != expected_sha:
            raise ValueError('Existing artifact differs from pinned source')
        return dict(path=str(target.resolve()), sha256=expected_sha, bytes=expected_bytes, reused=True)
    free = require_space(target, expected_bytes)
    target.parent.mkdir(parents=True, exist_ok=True)
    partial = target.with_name(target.name + '.part')
    try:
        with urllib.request.urlopen(artifact_url(kind), timeout=120) as source:
            if source.headers.get('Content-Length') and int(source.headers['Content-Length']) != expected_bytes:
                raise ValueError('Remote length differs from pin')
            with partial.open('xb') as sink:
                remaining = expected_bytes
                while remaining:
                    data = source.read(min(1024**2, remaining))
                    if not data: raise ValueError('Truncated artifact')
                    sink.write(data)
                    remaining -= len(data)
                if source.read(1): raise ValueError('Artifact exceeds pinned size')
        if digest(partial) != expected_sha:
            raise ValueError('Source SHA256 differs from immutable HF LFS pin')
        partial.rename(target)
    finally:
        partial.unlink(missing_ok=True)
    receipt = dict(path=str(target.resolve()), source_url=artifact_url(kind), source_revision=REVISION,
                   sha256=expected_sha, bytes=expected_bytes, free_before_bytes=free,
                   free_after_bytes=shutil.disk_usage(target.parent).free,
                   qualification='source acquisition only')
    write_json(target.with_suffix('.acquisition.json'), receipt)
    return receipt


def normalized_member(name, kind):
    """Normalize HF's flattened TAR naming without trusting archive paths."""
    parts = PurePosixPath(name).parts
    if not parts or name.startswith('/') or '..' in parts or '\\' in name:
        raise ValueError('Unsafe archive member')
    if kind == 'images':
        m = re.fullmatch(r'([0-9]{12}|hololens_[\w]+)-(\d{6})\.(color\.jpg|depth\.png)', name)
        if m:
            suffix = 'color' if m[3] == 'color.jpg' else 'depth'
            extension = 'jpg' if suffix == 'color' else 'png'
            return Path(SEQUENCE) / m[1] / f'{suffix}_{m[2]}.{extension}'
        if name.startswith(SEQUENCE + '/'):
            return Path(name)
    elif kind == 'calibration':
        m = re.fullmatch(r'(intrinsics|extrinsics|mano)\.(.+\.yaml)', name)
        if m:
            return Path('calibration') / m[1] / m[2]
        if name.startswith('calibration/'):
            return Path(name)
    elif kind == 'labels':
        prefix = SEQUENCE.replace('/', '-') + '.'
        if name.startswith(prefix):
            suffix = name[len(prefix):]
            if suffix in ('meta.yaml', 'poses_m.npy', 'poses_o.npy', 'poses_pv.npy'):
                return Path(SEQUENCE) / suffix
        if name.startswith(SEQUENCE + '/'):
            return Path(name)
    return None


def unpack(archive, kind, root, verify_pin=True):
    """Only regular selected-sequence data are written, atomically per file."""
    archive, root = Path(archive), Path(root).resolve()
    if kind == 'models':
        raise ValueError('Models are not required for RGB-D; restricted hand model assets are not imported')
    if verify_pin:
        _, size, checksum = ARTIFACTS[kind]
        if archive.stat().st_size != size or digest(archive) != checksum:
            raise ValueError('Staged TAR does not match pinned artifact')
    manifest = []
    with tarfile.open(archive, 'r:') as tar:
        selected = []
        for member in tar:
            if member.isdir(): continue
            relative = normalized_member(member.name, kind)
            if relative is None: continue
            if not member.isfile(): raise ValueError('Archive links and special files are forbidden')
            selected.append((member, relative))
        require_space(root / 'unpack-marker', sum(m.size for m, _ in selected))
        if not selected: raise ValueError('No selected sequence files in archive')
        seen = set()
        for member, relative in selected:
            if relative in seen: raise ValueError('Duplicate normalized archive member')
            seen.add(relative)
            output = root / relative
            if output.exists(): raise ValueError('Refusing to replace an existing staged source: ' + str(relative))
            output.parent.mkdir(parents=True, exist_ok=True)
            partial = output.with_name(output.name + '.part')
            try:
                with tar.extractfile(member) as source, partial.open('xb') as sink:
                    shutil.copyfileobj(source, sink, 1024**2)
                if partial.stat().st_size != member.size: raise ValueError('Truncated TAR member')
                sha = digest(partial)
                partial.rename(output)
            finally:
                partial.unlink(missing_ok=True)
            manifest.append(dict(path=str(relative), source_member=member.name, bytes=member.size, sha256=sha))
    receipt = dict(archive=str(archive.resolve()), archive_sha256=digest(archive),
                   source_revision=REVISION, selected_sequence=SEQUENCE, files=manifest,
                   qualification='source extraction only; no application/device qualification')
    write_json(root / ('unpack-' + kind + '.json'), receipt)
    return receipt


def load_yaml(path):
    import yaml
    with Path(path).open() as stream:
        return yaml.safe_load(stream)


def calibration(root, meta):
    import numpy as np
    root = Path(root)
    extr = load_yaml(root / 'calibration/extrinsics' / meta['extrinsics'])
    def matrix(values):
        if len(values) != 12: raise ValueError('Expected publisher 3x4 extrinsic')
        result = np.eye(4)
        result[:3] = np.asarray(values, dtype=float).reshape(3, 4)
        if not np.isfinite(result).all(): raise ValueError('Non-finite calibration')
        return result
    master_to_world = np.linalg.inv(matrix(extr['extrinsics']['tag_1']))
    cameras = {}
    for serial in meta['realsense']['serials']:
        intr = load_yaml(root / 'calibration/intrinsics' / (serial + '.yaml'))
        color = intr['color']
        if float(color['fx']) <= 0 or float(color['fy']) <= 0:
            raise ValueError('Invalid camera intrinsics')
        cameras[serial] = dict(intrinsics=intr,
                               camera_to_world=(master_to_world @ matrix(extr['extrinsics'][serial])).tolist())
    return cameras


def inventory(root):
    root = Path(root)
    sequence = root / SEQUENCE
    meta_path = sequence / 'meta.yaml'
    meta = load_yaml(meta_path)
    if meta['subject_id'] != 'subject_5' or not int(meta['num_frames']) > 0:
        raise ValueError('Wrong subject or invalid frame count')
    cameras = calibration(root, meta)
    count = int(meta['num_frames'])
    streams, files = {}, []
    for serial in meta['realsense']['serials']:
        for kind, extension in [('color', 'jpg'), ('depth', 'png')]:
            paths = sorted((sequence / serial).glob(f'{kind}_*.{extension}'))
            indices = [int(p.stem.split('_')[1]) for p in paths]
            if indices != list(range(count)):
                raise ValueError(f'Missing or extra source frames: {serial}/{kind}')
            streams[f'{serial}/{kind}'] = dict(samples=count, first_frame=0, last_frame=count - 1)
            for path in paths:
                files.append(dict(path=str(path.relative_to(root)), bytes=path.stat().st_size, sha256=digest(path)))
    import numpy as np
    from PIL import Image
    for serial in cameras:
        depth = np.asarray(Image.open(sequence / serial / 'depth_000000.png'))
        # Pillow may expose uint16 PNG as int32 on some versions; inspect pixels and bit depth.
        if depth.ndim != 2 or depth.dtype.kind not in 'ui' or depth.dtype.itemsize < 2:
            raise ValueError('Expected original integer 16-bit metric depth PNG')
        with Image.open(sequence / serial / 'color_000000.jpg') as rgb:
            expected = (int(meta['realsense']['width']), int(meta['realsense']['height']))
            if rgb.size != expected or depth.shape[::-1] != expected:
                raise ValueError('Image resolution does not match source metadata')
    return dict(source_root=str(root.resolve()), selected_sequence=SEQUENCE,
                metadata=meta, metadata_sha256=digest(meta_path), streams=streams,
                cameras=cameras, files=files,
                timeline=dict(kind='original frame index', sensor_timestamps_available=False,
                              fps=None, note='No 30 Hz sensor clock is fabricated from frame count'),
                depth=dict(meter=1000, basis=FORMAT_SOURCE,
                           policy='publisher toolkit uses color intrinsics for released depth backprojection; distortion coefficients retained, not applied'),
                license='CC-BY-4.0', license_url='https://irvlutd.github.io/HOCap/',
                attribution='Wang, Zhang, Chao, Wen, Guo, Xiang. HO-Cap, 2025.',
                mano='omitted: no restricted MANO models or toolkit dependencies',
                qualification='source inventory only; rendering/device qualification not run')


def convert(root, output, start=0, stop=None, step=1):
    import numpy as np
    from PIL import Image
    import rerun as rr
    import rerun.blueprint as rrb
    report = inventory(root)
    meta = report['metadata']
    stop = int(meta['num_frames']) if stop is None else stop
    if step < 1 or start < 0 or not start < stop <= int(meta['num_frames']):
        raise ValueError('Invalid original frame selection')
    output = Path(output)
    if output.exists(): raise ValueError('Output already exists')
    temporary = output.with_name(output.name + '.part')
    if temporary.exists(): raise ValueError('Unfinished output already exists')
    output.parent.mkdir(parents=True, exist_ok=True)
    sequence = Path(root) / SEQUENCE
    recording = rr.RecordingStream('selection-hocap-hand-object-interaction')
    recording.save(str(temporary))
    serials = meta['realsense']['serials']
    panels = [s for s in PANEL_CAMERAS if s in serials] or serials[:3]
    blueprint = rrb.Blueprint(rrb.Horizontal(
        rrb.Spatial3DView(name='Calibrated RGB-D workbench', origin='/world/workbench'),
        rrb.Vertical(*[rrb.Spatial2DView(name=f'Camera {s}', origin=f'/world/cameras/{s}') for s in panels]),
        column_shares=[2, 1]))
    completed = False
    try:
        recording.send_blueprint(blueprint)
        recording.log('/world', rr.ViewCoordinates.RIGHT_HAND_Z_UP, static=True)
        recording.log('/provenance', rr.TextDocument(json.dumps(report, indent=2)), static=True)
        for serial, camera in report['cameras'].items():
            path = '/world/cameras/' + serial
            transform = np.asarray(camera['camera_to_world'])
            intr = camera['intrinsics']['color']
            recording.log(path, rr.Transform3D(translation=transform[:3, 3], mat3x3=transform[:3, :3]), static=True)
            recording.log(path, rr.Pinhole(focal_length=[intr['fx'], intr['fy']], principal_point=[intr['ppx'], intr['ppy']],
                                           resolution=[intr['width'], intr['height']], camera_xyz=rr.ViewCoordinates.RDF), static=True)
        for index in range(start, stop, step):
            recording.set_time('frame_index', sequence=index)
            table_points, table_colors = [], []
            for serial in serials:
                path = '/world/cameras/' + serial
                rgb_path = sequence / serial / f'color_{index:06d}.jpg'
                recording.log(path + '/rgb', rr.EncodedImage(path=rgb_path))
                with Image.open(sequence / serial / f'depth_{index:06d}.png') as source:
                    depth = np.asarray(source)
                    expected = (int(meta['realsense']['height']), int(meta['realsense']['width']))
                    if depth.shape != expected or depth.dtype.kind not in 'ui' or depth.dtype.itemsize < 2 or depth.min() < 0 or depth.max() > 65535:
                        raise ValueError('Invalid original depth values')
                    recording.log(path + '/depth', rr.DepthImage(depth.astype(np.uint16), meter=1000))
                    with Image.open(rgb_path) as rgb_source:
                        points, colors = table_cloud(depth, np.asarray(rgb_source.convert('RGB')), report['cameras'][serial])
                    table_points.append(points)
                    table_colors.append(colors)
            recording.log('/world/workbench/points', rr.Points3D(np.concatenate(table_points), colors=np.concatenate(table_colors), radii=0.0015))
        recording.flush()
        recording.disconnect()
        temporary.rename(output)
        completed = True
    finally:
        if not completed:
            recording.disconnect()
            temporary.unlink(missing_ok=True)
    report.update(output=str(output.resolve()), output_sha256=digest(output), output_bytes=output.stat().st_size,
                  source_selection=dict(start=start, stop_exclusive=stop, step=step), rerun_sdk=rr.__version__,
                  derived_workbench=dict(entity_path='/world/workbench/points', table_bounds_m=list(TABLE_BOUNDS),
                                         depth_grid_stride=2, depth_meter=1000, method_source=FORMAT_SOURCE,
                                         geometry='calibrated original depth backprojection; source table bounds; no inpainting or estimated depth'),
                  selected_rgb_panels=panels,
                  modifications='original frame indices, RGB and depth values retained; derived table-only cloud from source calibration relative to tag_1; no MANO geometry')
    write_json(output.with_suffix('.provenance.json'), report)
    return report


def verify_rrd(root, recording, start=0, stop=None, step=1):
    """Verify all selected original RGB/depth values and derived table geometry."""
    import numpy as np
    from PIL import Image
    from rerun.chunk import RrdReader
    root = Path(root)
    sequence = root / SEQUENCE
    meta = load_yaml(sequence / 'meta.yaml')
    cameras = calibration(root, meta)
    stop = int(meta['num_frames']) if stop is None else stop
    if step < 1 or start < 0 or not start < stop <= int(meta['num_frames']):
        raise ValueError('Invalid source frame selection')
    expected = set(range(start, stop, step))
    source_paths = {f'/world/cameras/{s}/{kind}' for s in cameras for kind in ('rgb', 'depth')}
    seen = {p: set() for p in source_paths | {'/world/workbench/points'}}
    before = digest(recording)
    for chunk in RrdReader(recording).stream():
        batch = chunk.to_record_batch()
        path = batch.schema.metadata[b'rerun:entity_path'].decode()
        if path not in seen: continue
        frames = batch.column('frame_index')
        for row in range(batch.num_rows):
            index = frames[row].as_py()
            if index not in expected or index in seen[path]:
                raise ValueError('Unexpected or duplicated original frame index')
            seen[path].add(index)
            if path == '/world/workbench/points':
                points, colors = [], []
                for serial, camera in cameras.items():
                    with Image.open(sequence / serial / f'depth_{index:06d}.png') as image:
                        depth = np.asarray(image)
                    with Image.open(sequence / serial / f'color_{index:06d}.jpg') as image:
                        rgb = np.asarray(image.convert('RGB'))
                    p, c = table_cloud(depth, rgb, camera)
                    points.append(p)
                    colors.append(c)
                expected_points = np.concatenate(points)
                rgb = np.concatenate(colors).astype(np.uint32)
                expected_colors = (rgb[:, 0] << 24) | (rgb[:, 1] << 16) | (rgb[:, 2] << 8) | 255
                actual_points = batch.column('Points3D:positions')[row].values.flatten().to_numpy(zero_copy_only=False).reshape(-1, 3)
                actual_colors = batch.column('Points3D:colors')[row].values.to_numpy(zero_copy_only=False)
                if not np.array_equal(actual_points, expected_points) or not np.array_equal(actual_colors, expected_colors):
                    raise ValueError(f'Derived calibrated workbench differs from source formula at frame {index}')
            else:
                serial, kind = path.split('/')[-2:]
                component = 'EncodedImage:blob' if kind == 'rgb' else 'DepthImage:buffer'
                actual = batch.column(component)[row].values[0].values.to_numpy(zero_copy_only=False).tobytes()
                if kind == 'rgb':
                    correct = (sequence / serial / f'color_{index:06d}.jpg').read_bytes()
                else:
                    if batch.column('DepthImage:meter')[row].as_py() != [1000.0]:
                        raise ValueError('Original metric depth scale changed')
                    with Image.open(sequence / serial / f'depth_{index:06d}.png') as image:
                        correct = np.asarray(image).astype(np.uint16).tobytes()
                if actual != correct:
                    raise ValueError(f'Original source payload differs: {path} frame {index}')
    if any(frames != expected for frames in seen.values()):
        raise ValueError('RRD is missing expected original samples/derived workbench frames')
    if digest(recording) != before:
        raise ValueError('Recording changed during verification')
    return dict(result='passed', output_sha256=before, selected_sequence=SEQUENCE,
                streams={p: len(v) for p, v in sorted(seen.items())},
                original_payload_samples=sum(len(v) for p, v in seen.items() if p in source_paths),
                derived_cloud_frames=len(expected), selected_indices=dict(start=start, stop_exclusive=stop, step=step),
                fidelity='all original JPEG bitstreams, metric uint16 depth values/scale and original frame indices; every derived table point/color matches calibrated source formula',
                sensor_timestamps=False, sensor_fps=None,
                qualification='source-to-RRD fidelity only; application/device rendering not qualified')


def append_variant(source, output, annotation_root=None, annotation_archive=None, start=45, stop=496, step=3, include_last=False, native_rgbd=False):
    """APFS-clone the immutable source, append a complete SDK overlay container.

    The original RRD prefix, StoreID and every original RowId/chunk remain
    byte-identical. Rerun XR's indexed concatenated-container reader merges the
    source store and the additive overlay. No expensive sensor re-import.
    """
    import rerun as rr
    import rerun.blueprint as rrb
    from rerun.chunk import RrdReader
    source, output = Path(source).resolve(), Path(output).resolve()
    if output.exists() or source == output: raise ValueError('Variant must be a new immutable file')
    if (annotation_root is None) != (annotation_archive is None):
        raise ValueError('Supply both annotation root and original label archive')
    indices = frame_selection(stop, start, stop, step, include_last)
    entries = RrdReader(source).recordings()
    if len(entries) != 1: raise ValueError('Expected one original sensor recording')
    original = entries[0]
    source_sha, source_size = digest(source), source.stat().st_size
    output.parent.mkdir(parents=True, exist_ok=True)
    overlay = output.with_name(output.name + '.overlay.rrd')
    if overlay.exists(): raise ValueError('Overlay artifact already exists')
    recording = rr.RecordingStream(original.application_id, recording_id=original.recording_id, send_properties=False)
    recording.save(str(overlay))
    annotations = None
    annotated_frames = 0
    try:
        depth_cameras = list(PANEL_CAMERAS)
        provenance = source.with_suffix('.provenance.json')
        if native_rgbd and provenance.is_file():
            depth_cameras = json.loads(provenance.read_text()).get('selected_depth_cameras', depth_cameras)
        recording.send_blueprint(rrb.Blueprint(rrb.Horizontal(
            rrb.Spatial3DView(name='Calibrated workbench and publisher annotations', origin='/world' if native_rgbd else '/world/workbench',
                **(dict(contents=[f'/world/cameras/{s}/depth' for s in depth_cameras]+['/world/workbench/**']) if native_rgbd else {})),
            rrb.Vertical(*[rrb.Spatial2DView(name=f'RGB camera {serial}', origin=f'/world/cameras/{serial}',
                contents=[f'/world/cameras/{serial}/rgb']) for serial in PANEL_CAMERAS]),
            column_shares=[2, 1])))
        if annotation_root is not None:
            from selection_hocap_annotations import AnnotationSource, log_annotation_frame
            annotations = AnnotationSource(annotation_root, annotation_archive, verify_pin=True)
            for index in indices:
                for camera_index, serial in enumerate(PANEL_CAMERAS):
                    frame = annotations.frame(index, serial)
                    log_annotation_frame(recording, frame, log_world=camera_index == 0, log_camera=True, log_mask=False)
                annotated_frames += 1
        recording.flush()
    finally:
        recording.disconnect()
        if annotations is not None and hasattr(annotations, 'close'): annotations.close()
    temporary = output.with_name(output.name + '.part')
    if temporary.exists(): raise ValueError('Unfinished variant already exists')
    free_before = require_space(output, overlay.stat().st_size + 1024**2)
    try:
        subprocess.run(['/bin/cp', '-c', str(source), str(temporary)], check=True)
        with temporary.open('ab') as target, overlay.open('rb') as extra:
            shutil.copyfileobj(extra, target, 1024**2)
        with temporary.open('rb') as target:
            prefix = hashlib.sha256()
            remaining = source_size
            while remaining:
                data = target.read(min(1024**2, remaining))
                if not data: raise ValueError('Truncated original sensor prefix')
                prefix.update(data)
                remaining -= len(data)
        if prefix.hexdigest() != source_sha or digest(source) != source_sha:
            raise ValueError('Original sensor bytes changed')
        # Upstream Python SDK 0.39 does not relocate concatenated-footer offsets.
        # Validate each independent container here; the project's native indexed
        # reader performs combined-container CRC/StoreID admission during export.
        stores = set(RrdReader(overlay).recordings())
        if stores - {original} or not RrdReader(overlay).blueprints():
            raise ValueError('Overlay changed sensor StoreID or omitted the new blueprint')
        if annotation_root is not None and stores != {original}:
            raise ValueError('Annotation overlay lacks the original sensor StoreID')
        temporary.rename(output)
    finally:
        temporary.unlink(missing_ok=True)
    receipt = dict(source=str(source), source_sha256=source_sha, source_prefix_bytes=source_size,
                   output=str(output), output_bytes=output.stat().st_size, output_sha256=digest(output),
                   overlay=str(overlay), overlay_sha256=digest(overlay), overlay_bytes=overlay.stat().st_size,
                   sensor_application_id=original.application_id, sensor_recording_id=original.recording_id,
                   original_sensor_prefix_sha256=prefix.hexdigest(), original_rowids_preserved=True,
                   container_validation='source and overlay SDK containers independently checked; combined-container admission requires native indexed loader',
                   python_sdk_concatenated_reader_supported=False,
                   clone_method='APFS cp -c; no full-copy fallback',
                   annotation_frames=annotated_frames, original_indices=dict(start=start, stop_exclusive=stop, step=step, frame_indices=indices),
                   rgb_panels=list(PANEL_CAMERAS), depth_panels_in_blueprint=False,
                   camera_annotation_rendering=False,
                   camera_annotation_reason='Published 2D data retained; cursor-dependent native overlay metadata has not passed reference qualification',
                   free_before_bytes=free_before, free_after_bytes=shutil.disk_usage(output.parent).free,
                   qualification='additive source/presentation variant; fresh native reference and rendering gates required')
    write_json(output.with_suffix('.variant.json'), receipt)
    return receipt


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    sub = parser.add_subparsers(dest='command', required=True)
    probe_parser = sub.add_parser('probe')
    probe_parser.add_argument('--output', type=Path, required=True)
    variant_parser = sub.add_parser('variant')
    variant_parser.add_argument('source', type=Path)
    variant_parser.add_argument('--output', type=Path, required=True)
    variant_parser.add_argument('--annotation-root', type=Path)
    variant_parser.add_argument('--annotation-archive', type=Path)
    variant_parser.add_argument('--start', type=int, default=45)
    variant_parser.add_argument('--stop', type=int, default=496)
    variant_parser.add_argument('--step', type=int, default=3)
    variant_parser.add_argument('--include-last', action='store_true')
    variant_parser.add_argument('--native-rgbd', action='store_true')
    acquire_parser = sub.add_parser('acquire')
    acquire_parser.add_argument('--artifact', choices=ARTIFACTS, required=True)
    acquire_parser.add_argument('--output', type=Path, required=True, help='External source staging directory')
    unpack_parser = sub.add_parser('unpack')
    unpack_parser.add_argument('archive', type=Path)
    unpack_parser.add_argument('--artifact', choices=ARTIFACTS, required=True)
    unpack_parser.add_argument('--output', type=Path, required=True, help='Canonical raw dataset root')
    for command in ('inventory', 'convert', 'verify', 'convert-rgbd', 'verify-rgbd'):
        p = sub.add_parser(command)
        p.add_argument('source', type=Path, help='Canonical raw dataset root containing calibration and subject_5')
        p.add_argument('--output', type=Path, required=True)
        if command != 'inventory':
            p.add_argument('--start', type=int, default=0)
            p.add_argument('--stop', type=int)
            p.add_argument('--step', type=int, default=3 if command.endswith('rgbd') else 1)
        if command.endswith('rgbd'):
            p.add_argument('--panel-cameras-only', action='store_true', help='Comparison only: omit the five supplemental 3D camera perspectives')
        if command.startswith('verify'):
            p.add_argument('--rrd', type=Path, required=True)
    args = parser.parse_args()
    if args.command == 'probe':
        report = probe()
        write_json(args.output, report)
    elif args.command == 'variant':
        report = append_variant(args.source, args.output, args.annotation_root, args.annotation_archive,
                                args.start, args.stop, args.step, args.include_last, args.native_rgbd)
    elif args.command == 'acquire': report = acquire(args.artifact, args.output)
    elif args.command == 'unpack': report = unpack(args.archive, args.artifact, args.output)
    elif args.command == 'inventory':
        report = inventory(args.source)
        write_json(args.output, report)
    elif args.command == 'verify-rgbd':
        report = verify_rgbd(args.source, args.rrd, args.start, args.stop, args.step, all_cameras=not args.panel_cameras_only)
        write_json(args.output, report)
    elif args.command == 'convert-rgbd':
        report = convert_rgbd(args.source, args.output, args.start, args.stop, args.step, all_cameras=not args.panel_cameras_only)
    elif args.command == 'verify':
        report = verify_rrd(args.source, args.rrd, args.start, args.stop, args.step)
        write_json(args.output, report)
    else: report = convert(args.source, args.output, args.start, args.stop, args.step)
    print(json.dumps(report, indent=2))


if __name__ == '__main__':
    main()
