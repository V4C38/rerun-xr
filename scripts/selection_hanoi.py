#!/usr/bin/env python3
"""Pinned real UR5e RGB-D acquisition and calibrated, source-clock replay.

Original multi-megabyte PNG/NPY files are hashed in memory, then encoded into
bounded external staging. Depth values remain lossless after exact stride-two
sampling. No estimated depth, inpainting, robot FK or wrist extrinsics.
"""
from __future__ import annotations

import argparse
from concurrent.futures import ThreadPoolExecutor
import hashlib
import io
import json
from pathlib import Path
import shutil
import ssl
import time
import urllib.request
import urllib.error

REPOSITORY = 'ChangChrisLiu/GNN_Disassembly_WorldModel'
REVISION = '25acbbffa280702cc321be51c965b847f0924b13'
EPISODE = 'hanoi/session_hanoi_0417_133613/episode_00'
FRAME_COUNT = 3087
INDICES = tuple(sorted(set(range(0, FRAME_COUNT, 3)) | {FRAME_COUNT - 1}))
MIN_FREE = 30 * 1024**3
TLS_CONTEXT = ssl.create_default_context()
STATE_NAMES = ('joint_0', 'joint_1', 'joint_2', 'joint_3', 'joint_4', 'joint_5',
               'tcp_x', 'tcp_y', 'tcp_z', 'tcp_rx', 'tcp_ry', 'tcp_rz', 'gripper_pos')
# One fixed presentation transform fitted from actual frame342 tabletop. Camera
# coordinates are RDF; world is Z-up. Never refit per-frame (would cause jitter).
PREVIEW_BASIS = [[-0.9960131484326784, -0.08916088119387551, -0.0028540171609162425],
                 [-0.07350411051600958, 0.802143231537776, 0.5925903997158443],
                 [-0.05054655167737396, 0.5904376117447679, -0.8054988968028828]]
PREVIEW_ORIGIN = [-0.03933951326294658, -0.11785353598052285, 0.7027626472626473]
WORKBENCH_BOUNDS = (-.5, .5, -.42, .42, -.025, .65)
SIDE_INTRINSICS = (516.8881225585938, 516.8414306640625, 316.456298828125, 179.932861328125)


def sha(data):
    return hashlib.sha256(data).hexdigest()


def file_sha(path):
    with Path(path).open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def write_json(path, data):
    path = Path(path)
    path.parent.mkdir(parents=True, exist_ok=True)
    temporary = path.with_suffix(path.suffix + '.part')
    temporary.write_text(json.dumps(data, indent=2, allow_nan=False) + '\n')
    temporary.replace(path)


def recording_tick(seconds, epoch):
    """Exact shared SDK/semantic timestamp policy, in integer nanoseconds."""
    return int(round((float(seconds) - float(epoch)) * 1_000_000_000))


def reserve(root, needed=64 * 1024**2):
    parent = Path(root)
    while not parent.exists():
        parent = parent.parent
    if shutil.disk_usage(parent).free - needed < MIN_FREE:
        raise ValueError('Acquisition must preserve 30 GiB external free space')


def url(path, episode=True):
    suffix = f'{EPISODE}/{path}' if episode else path
    return f'https://huggingface.co/datasets/{REPOSITORY}/resolve/{REVISION}/{suffix}'


def fetch(path, episode=True, limit=4 * 1024**2):
    for attempt in range(5):
        try:
            with urllib.request.urlopen(url(path, episode), timeout=90, context=TLS_CONTEXT) as response:
                data = response.read(limit + 1)
            if len(data) > limit:
                raise ValueError(f'Pinned source exceeded bounded read: {path}')
            return data
        except urllib.error.HTTPError as error:
            if error.code not in (408, 429, 500, 502, 503, 504) or attempt == 4:
                raise
            retry_after = error.headers.get('Retry-After')
            delay = float(retry_after) if retry_after and retry_after.isdecimal() else 2 ** attempt
            time.sleep(min(60, max(1, delay)))
        except (OSError, TimeoutError):
            if attempt == 4:
                raise
            time.sleep(2 ** attempt)


def validate_metadata(metadata, timestamps, states):
    import numpy as np
    if metadata['num_frames'] != FRAME_COUNT or metadata['depth_unit'] != 'mm' or metadata['depth_dtype'] != 'uint16':
        raise ValueError('Pinned source frame count or metric depth changed')
    if timestamps.shape != (FRAME_COUNT, 3) or states.shape != (FRAME_COUNT, 13):
        raise ValueError('Source clock/state shapes changed')
    if not np.isfinite(timestamps).all() or not np.isfinite(states).all() or (np.diff(timestamps, axis=0) < 0).any():
        raise ValueError('Invalid source clocks/states')
    intr = metadata['intrinsics_side']
    if (intr['width'], intr['height']) != (1280, 720) or any(not np.isfinite(intr[k]) or intr[k] <= 0 for k in ('fx', 'fy')):
        raise ValueError('Pinned camera intrinsics changed')
    if not np.allclose([intr[k] / 2 for k in ('fx', 'fy', 'cx', 'cy')], SIDE_INTRINSICS, rtol=0, atol=1e-8):
        raise ValueError('Camera calibration differs from qualified metric workbench')


def encode_depth(data):
    import numpy as np
    from PIL import Image
    depth = np.load(io.BytesIO(data), allow_pickle=False)
    if depth.shape != (720, 1280, 1) or depth.dtype != np.uint16:
        raise ValueError('Expected original 720x1280x1 uint16 metric depth')
    sampled = depth[::2, ::2, 0]
    output = io.BytesIO()
    Image.fromarray(sampled).save(output, format='PNG', optimize=True)
    # Check actual lossless encode, not only metadata.
    if not np.array_equal(np.asarray(Image.open(io.BytesIO(output.getvalue()))), sampled):
        raise ValueError('Depth PNG encoding changed metric values')
    return output.getvalue()


def encode_rgb(data):
    import numpy as np
    from PIL import Image
    image = np.asarray(Image.open(io.BytesIO(data)).convert('RGB'))
    if image.shape != (720, 1280, 3):
        raise ValueError('Original RGB/depth registration dimensions differ')
    output = io.BytesIO()
    Image.fromarray(image[::2, ::2]).save(output, format='JPEG', quality=85, optimize=True)
    return output.getvalue()


def render_depth_png(data, crop_workbench=True):
    """Publisher's valid50–2000mm range; retain sampled source PNG separately."""
    import numpy as np
    from PIL import Image
    depth = np.asarray(Image.open(io.BytesIO(data))).astype(np.uint16)
    if depth.shape != (360, 640):
        raise ValueError('Prepared depth resolution changed')
    valid = (depth >= 50) & (depth <= 2000)
    if crop_workbench:
        v, u = np.mgrid[:360, :640]
        fx, fy, cx, cy = SIDE_INTRINSICS
        z = depth.astype(float) / 1000
        points = np.stack(((u - cx) * z / fx, (v - cy) * z / fy, z), axis=-1)
        world = (points - np.asarray(PREVIEW_ORIGIN)) @ np.asarray(PREVIEW_BASIS)
        for axis in range(3):
            valid &= (world[..., axis] >= WORKBENCH_BOUNDS[axis * 2]) & (world[..., axis] <= WORKBENCH_BOUNDS[axis * 2 + 1])
    selected = np.where(valid, depth, 0).astype(np.uint16)
    result = io.BytesIO()
    Image.fromarray(selected).save(result, format='PNG', optimize=True)
    return result.getvalue()


def acquire(root, workers=4):
    import numpy as np
    root = Path(root)
    reserve(root, 256 * 1024**2)
    root.mkdir(parents=True, exist_ok=True)
    originals = {}
    for source, destination, episode in [('metadata.json', 'source-metadata.json', True),
                                          ('timestamps.npy', 'timestamps.npy', True),
                                          ('robot_states.npy', 'robot_states.npy', True),
                                          ('README.md', 'README.md', False)]:
        data = fetch(source, episode)
        (root / destination).write_bytes(data)
        originals[source] = dict(url=url(source, episode), sha256=sha(data), bytes=len(data), local=destination)
    metadata = json.loads((root / 'source-metadata.json').read_text())
    validate_metadata(metadata, np.load(root / 'timestamps.npy', allow_pickle=False), np.load(root / 'robot_states.npy', allow_pickle=False))
    write_json(root / 'notices/source-rights.json', dict(repository=REPOSITORY, revision=REVISION,
               license='CC-BY-4.0', license_url='https://creativecommons.org/licenses/by/4.0/',
               attribution='ChangChrisLiu / Texas A&M University, GNN Constraint-Aware World Model Dataset (v3)',
               declaration=dict(path='README.md', sha256=originals['README.md']['sha256']),
               modifications='Selected every third original frame plus endpoint; exact stride-two registered RGB-D; JPEG quality85 RGB; lossless metric depth PNG; fixed tabletop presentation transform.'))

    def frame(index):
        reserve(root)
        receipt = root / f'frames/{index:06d}/source.json'
        if receipt.exists():
            previous = json.loads(receipt.read_text())
            if previous.get('revision') == REVISION and all((root / a['local']).exists() and file_sha(root / a['local']) == a['sha256'] for a in previous['derived'].values()):
                return previous
        original, derived = {}, {}
        for kind, source in [('side', f'side/rgb/frame_{index:06d}.png'),
                             ('depth', f'side/depth/frame_{index:06d}.npy'),
                             ('wrist', f'wrist/rgb/frame_{index:06d}.png')]:
            for attempt in range(3):
                raw = fetch(source)
                try:
                    encoded = encode_depth(raw) if kind == 'depth' else encode_rgb(raw)
                    break
                except (OSError, EOFError) as error:
                    if attempt == 2:
                        raise ValueError(f'Corrupt source after retries: {source}, {len(raw)} bytes, sha256={sha(raw)}') from error
                    time.sleep(2 ** attempt)
            extension = 'png' if kind == 'depth' else 'jpg'
            local = f'frames/{index:06d}/{kind}.{extension}'
            target = root / local
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_bytes(encoded)
            original[kind] = dict(url=url(source), sha256=sha(raw), bytes=len(raw))
            derived[kind] = dict(local=local, sha256=sha(encoded), bytes=len(encoded))
        result = dict(index=index, revision=REVISION, original=original, derived=derived)
        write_json(receipt, result)
        return result

    with ThreadPoolExecutor(max_workers=workers) as executor:
        receipts = list(executor.map(frame, INDICES))
    report = dict(repository=REPOSITORY, revision=REVISION, episode=EPISODE, indices=list(INDICES),
                  source_metadata=originals, frames=receipts, selected_frames=len(receipts),
                  encoded_bytes=sum(a['bytes'] for r in receipts for a in r['derived'].values()),
                  depth_scale=1000, spatial_stride=2, rgb_quality=85,
                  recorded_duration_s=metadata['duration_s'], free_bytes=shutil.disk_usage(root).free)
    write_json(root / 'acquisition.json', report)
    return report


def inspect_inputs(root):
    import numpy as np
    root = Path(root)
    report = json.loads((root / 'acquisition.json').read_text())
    if (report['repository'], report['revision'], report['episode'], report['indices']) != (REPOSITORY, REVISION, EPISODE, list(INDICES)):
        raise ValueError('Acquired source does not match pinned selection')
    for source in report['source_metadata'].values():
        if file_sha(root / source['local']) != source['sha256']:
            raise ValueError('Original metadata/state/clock source hash changed')
    for frame in report['frames']:
        for source in frame['derived'].values():
            if file_sha(root / source['local']) != source['sha256']:
                raise ValueError('Prepared selected RGB-D frame hash changed')
    metadata = json.loads((root / 'source-metadata.json').read_text())
    timestamps = np.load(root / 'timestamps.npy', allow_pickle=False)
    states = np.load(root / 'robot_states.npy', allow_pickle=False)
    validate_metadata(metadata, timestamps, states)
    return report, metadata, timestamps, states


def source_pins(root):
    """Independently match every downloaded original against pinned HF LFS OIDs."""
    root = Path(root)
    output = root / 'source-pins.json'
    if output.exists():
        pins = json.loads(output.read_text())
        if pins.get('revision') != REVISION:
            raise ValueError('Source pin revision differs')
        return pins
    wanted = {f'{EPISODE}/{view}/{kind}/frame_{index:06d}.{extension}'
              for index in INDICES for view, kind, extension in
              [('side', 'rgb', 'png'), ('side', 'depth', 'npy'), ('wrist', 'rgb', 'png')]}
    values = {}
    for directory in ('side/rgb', 'side/depth', 'wrist/rgb'):
        address = f'https://huggingface.co/api/datasets/{REPOSITORY}/tree/{REVISION}/{EPISODE}/{directory}?limit=1000'
        while address:
            with urllib.request.urlopen(address, timeout=90, context=TLS_CONTEXT) as response:
                data = response.read(2 * 1024**2 + 1)
                link = response.headers.get('Link', '')
            if len(data) > 2 * 1024**2:
                raise ValueError('Source pin listing exceeded bounded metadata budget')
            for entry in json.loads(data):
                if entry['path'] in wanted:
                    values[entry['path']] = dict(bytes=entry['size'], sha256=entry['lfs']['oid'])
            address = next((part.split('>')[0].strip('< ') for part in link.split(',') if 'rel="next"' in part), None)
    if set(values) != wanted:
        raise ValueError('Pinned source directory omitted selected frame objects')
    pins = dict(repository=REPOSITORY, revision=REVISION, objects=values)
    write_json(output, pins)
    return pins


def convert(root, output):
    import numpy as np
    import rerun as rr
    import rerun.blueprint as rrb
    root, output = Path(root), Path(output)
    acquisition, metadata, times, states = inspect_inputs(root)
    pins = source_pins(root)
    for frame in acquisition['frames']:
        for original in frame['original'].values():
            path = original['url'].split('/' + REVISION + '/', 1)[1]
            if pins['objects'][path] != dict(bytes=original['bytes'], sha256=original['sha256']):
                raise ValueError('Downloaded original differs from pinned publisher LFS object')
    reserve(output.parent, 160 * 1024**2)
    if output.exists():
        raise ValueError('Output already exists; preserve validated artifacts')
    output.parent.mkdir(parents=True, exist_ok=True)
    temporary = output.with_suffix('.rrd.part')
    if temporary.exists():
        raise ValueError('Unfinished conversion exists')
    basis = np.asarray(PREVIEW_BASIS)
    rotation = basis.T
    translation = -rotation @ np.asarray(PREVIEW_ORIGIN)
    intrinsics = {name: metadata['intrinsics_side'][name] / 2 for name in ('fx', 'fy', 'cx', 'cy')}
    record = rr.RecordingStream('ur5-hanoi-rgbd')
    record.save(str(temporary))
    try:
        record.send_blueprint(rrb.Blueprint(rrb.Horizontal(
            rrb.Spatial3DView(name='RGB-D robot workbench', origin='/world',
                              contents=['/world/cameras/side/depth']),
            rrb.Vertical(rrb.Spatial2DView(name='Workbench camera', origin='/world/cameras/side/rgb'),
                         rrb.Spatial2DView(name='Wrist camera', origin='/panels/wrist/rgb')),
            column_shares=[2, 1])))
        record.log('/world', rr.ViewCoordinates.RIGHT_HAND_Z_UP, static=True)
        record.log('/world/cameras/side', rr.Transform3D(mat3x3=rotation, translation=translation), static=True)
        record.log('/world/cameras/side', rr.Pinhole(focal_length=[intrinsics['fx'], intrinsics['fy']],
                   principal_point=[intrinsics['cx'], intrinsics['cy']], resolution=[640, 360],
                   camera_xyz=rr.ViewCoordinates.RDF), static=True)
        record.log('/provenance', rr.TextDocument(json.dumps(dict(repository=REPOSITORY, revision=REVISION,
                   episode=EPISODE, license='CC-BY-4.0', calibrated_depth=True, wrist_extrinsics=False,
                   source_acquisition_sha256=file_sha(root / 'acquisition.json')))), static=True)
        origin = float(times[0, 0])
        for index in INDICES:
            directory = root / f'frames/{index:06d}'
            record.set_time('source_frame_index', sequence=index)
            record.set_time('recording_time', duration=np.timedelta64(recording_tick(times[index, 1], origin), 'ns'))
            record.log('/world/cameras/side/rgb', rr.EncodedImage(path=directory / 'side.jpg'))
            record.log('/world/cameras/side/depth', rr.EncodedDepthImage(render_depth_png((directory / 'depth.png').read_bytes()),
                       media_type='image/png', meter=1000, depth_range=[50, 2000], point_fill_ratio=.9))
            record.set_time('recording_time', duration=np.timedelta64(recording_tick(times[index, 2], origin), 'ns'))
            record.log('/panels/wrist/rgb', rr.EncodedImage(path=directory / 'wrist.jpg'))
            record.set_time('recording_time', duration=np.timedelta64(recording_tick(times[index, 0], origin), 'ns'))
            for name, value in zip(STATE_NAMES, states[index]):
                record.log('/robot/state/' + name, rr.Scalars(float(value)))
        record.flush()
    finally:
        record.disconnect()
    temporary.replace(output)
    manifest = dict(repository=REPOSITORY, revision=REVISION, episode=EPISODE,
                    source_acquisition=str(root / 'acquisition.json'), source_acquisition_sha256=file_sha(root / 'acquisition.json'),
                    source_pins_sha256=file_sha(root / 'source-pins.json'),
                    output=str(output), output_sha256=file_sha(output), output_bytes=output.stat().st_size,
                    source_root=str(root), original_indices=list(INDICES), selected_frames=len(INDICES),
                    source_duration_s=metadata['duration_s'], source_frame_count=FRAME_COUNT,
                    initial_cursor_ns=max(0, recording_tick(times[0, 1], origin), recording_tick(times[0, 2], origin)),
                    initial_cursor_s=max(0.0, float(times[0, 1]) - origin, float(times[0, 2]) - origin),
                    time=dict(timeline='recording_time', units='seconds', epoch_origin=origin,
                              side='timestamps[:,1]', wrist='timestamps[:,2]', robot='timestamps[:,0]'),
                    intrinsics=intrinsics, resolution=[640, 360], depth_meter=1000,
                    camera_to_world=dict(rotation=rotation.tolist(), translation=translation.tolist()),
                    world_frame='authored fixed tabletop presentation frame; source metric scale preserved',
                    state_columns=list(STATE_NAMES), wrist_extrinsics=False, rerun_sdk=rr.__version__,
                    rgb_panels=['/world/cameras/side/rgb', '/panels/wrist/rgb'],
                    workbench_bounds_m=list(WORKBENCH_BOUNDS),
                    geometry='Registered original metric RGB-D; source50–2000mm validity and fixedworkbenchROI masks set outsidepixels to0; no learned depth, filling or unqualified FK',
                    rights='CC-BY-4.0; application MIT does not relicense source data')
    write_json(output.with_suffix('.manifest.json'), manifest)
    return manifest


def verify(root, source, output):
    """Compare every stored image/depth/state row against hashed prepared inputs."""
    import numpy as np
    import pyarrow as pa
    from rerun.chunk import RrdReader
    root, source = Path(root), Path(source)
    acquisition, _, times, states = inspect_inputs(root)
    manifest = json.loads(source.with_suffix('.manifest.json').read_text())
    if file_sha(source) != manifest['output_sha256'] or file_sha(root / 'acquisition.json') != manifest['source_acquisition_sha256']:
        raise ValueError('Source RRD or acquisition identity changed')
    reader = RrdReader(source)
    seen = {kind: set() for kind in ('side', 'depth', 'wrist')}
    seen_states = {name: set() for name in STATE_NAMES}
    for chunk in reader.stream():
        batch = chunk.to_record_batch()
        path = batch.schema.metadata[b'rerun:entity_path'].decode()
        names = batch.schema.names
        for row in range(batch.num_rows):
            time_name = 'source_frame_index'
            if time_name not in names or batch.column(time_name)[row].as_py() is None:
                continue
            index = batch.column(time_name)[row].as_py()
            if index not in INDICES:
                raise ValueError('Unexpected retained source frame')
            clock_column = 1 if path.startswith('/world/cameras/side/') else 2 if path == '/panels/wrist/rgb' else 0
            actual_tick = batch.column('recording_time').cast(pa.int64())[row].as_py()
            if actual_tick != recording_tick(times[index, clock_column], times[0, 0]):
                raise ValueError('Stored replay source camera/state clock differs')
            for kind, entity, component, extension in [
                ('side', '/world/cameras/side/rgb', 'EncodedImage:blob', 'jpg'),
                ('depth', '/world/cameras/side/depth', 'EncodedDepthImage:blob', 'png'),
                ('wrist', '/panels/wrist/rgb', 'EncodedImage:blob', 'jpg')]:
                if path == entity and component in names:
                    values = batch.column(component)[row].as_py()
                    if values is not None:
                        expected = (root / f'frames/{index:06d}/{kind}.{extension}').read_bytes()
                        if kind == 'depth':
                            expected = render_depth_png(expected)
                            if batch.column('EncodedDepthImage:meter')[row].as_py() != [1000.0]:
                                raise ValueError('Metric depth scale changed')
                            if batch.column('EncodedDepthImage:depth_range')[row].as_py() != [[50.0, 2000.0]]:
                                raise ValueError('Depth display range source units changed')
                        if bytes(values[0]) != expected:
                            raise ValueError('Stored calibrated source image differs')
                        seen[kind].add(index)
            if path.startswith('/robot/state/') and 'Scalars:scalars' in names:
                name = path.rsplit('/', 1)[-1]
                value = batch.column('Scalars:scalars')[row].as_py()
                if value is not None:
                    if value != [float(states[index, STATE_NAMES.index(name)])]:
                        raise ValueError('Measured source robot state differs')
                    seen_states[name].add(index)
    if any(values != set(INDICES) for values in [*seen.values(), *seen_states.values()]):
        raise ValueError('Stored replay omitted selected source samples')
    result = dict(source=str(source), source_sha256=file_sha(source), acquisition_sha256=file_sha(root / 'acquisition.json'),
                  selected_frames=len(INDICES), verified_images={k: len(v) for k, v in seen.items()},
                  verified_state_columns=len(seen_states), passed=True)
    write_json(output, result)
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    sub = parser.add_subparsers(dest='command', required=True)
    p = sub.add_parser('acquire')
    p.add_argument('--output', type=Path, required=True)
    p.add_argument('--workers', type=int, choices=range(1, 33), default=4)
    for command in ('convert', 'verify'):
        p = sub.add_parser(command)
        p.add_argument('root', type=Path)
        p.add_argument('--output', type=Path, required=True)
        if command == 'verify':
            p.add_argument('--source', type=Path, required=True)
    args = parser.parse_args()
    if args.command == 'acquire':
        result = acquire(args.output, args.workers)
    elif args.command == 'convert':
        result = convert(args.root, args.output)
    else:
        result = verify(args.root, args.source, args.output)
    print(json.dumps({k: v for k, v in result.items() if k not in ('frames', 'original_indices', 'indices')}, indent=2))


if __name__ == '__main__':
    main()
