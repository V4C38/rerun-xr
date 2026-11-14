#!/usr/bin/env python3
"""Selective, pinned PandaSet acquisition and original-sensor Rerun conversion.

inspect reads ZIP metadata and the embedded data license (default network cap 5 MiB).
acquire downloads only the expected scene members, never the 44.5 GB archive.
convert requires pandas, numpy, Pillow and rerun-sdk, and a verified acquire receipt.
Generated RRDs are source-derived previews until the application's reference/render
gates pass. A source receipt alone does not qualify an APK or headset runtime.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import math
from pathlib import Path, PurePosixPath
import re
import shutil
import struct
import subprocess
import urllib.request
import zlib

REVISION = 'e2e123aea3b3132c67f4b395ec6120f63e190271'
URL = f'https://huggingface.co/datasets/georghess/pandaset/resolve/{REVISION}/pandaset.zip'
ARCHIVE_BYTES = 44520528731
ARCHIVE_SHA256 = '6e2f978fe8e98a8708ca00acae86415096868eccc2effe9826db57514582433e'
CAMERAS = ('front_camera', 'front_left_camera', 'front_right_camera', 'left_camera', 'right_camera', 'back_camera')
DEFAULT_CAMERAS = ('front_left_camera', 'front_camera', 'front_right_camera')
LICENSE_MARKER = 'Creative Commons Attribution 4.0 International Public License'
DEFAULT_OUTPUT = Path('/Volumes/M2_EXT_1/Development/Builds/selection-seven/vision/pandaset')
MIB = 1024 * 1024


def sha256(path):
    with Path(path).open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def write_json(path, data):
    path = Path(path)
    path.parent.mkdir(parents=True, exist_ok=True)
    temporary = path.with_name(path.name + '.part')
    temporary.write_text(json.dumps(data, indent=2) + '\n')
    temporary.replace(path)


def require_space(output, required=0, minimum_free=30 * 1024**3):
    parent = Path(output).resolve()
    while not parent.exists():
        parent = parent.parent
    free = shutil.disk_usage(parent).free
    if free - required < minimum_free:
        raise ValueError(f'Insufficient free space: {free} bytes; need {required} plus {minimum_free} reserve')
    return free


class Ranges:
    """Strict bounded HTTP ranges: an ignored Range never downloads the archive."""
    def __init__(self, url=URL, size=ARCHIVE_BYTES, budget=5 * MIB, opener=urllib.request.urlopen):
        self.url, self.size, self.budget, self.opener = url, size, budget, opener
        self.received = 0

    def read(self, offset, length):
        if length < 0 or offset < 0 or offset + length > self.size:
            raise ValueError('Range outside pinned archive')
        if not length:
            return b''
        if self.received + length > self.budget:
            raise ValueError('Network byte budget exceeded; no full archive fallback')
        separator = '&' if '?' in self.url else '?'
        url = self.url + separator + f'range_start={offset}&range_length={length}'
        request = urllib.request.Request(url, headers={'Range': f'bytes={offset}-{offset + length - 1}', 'Accept-Encoding': 'identity'})
        with self.opener(request, timeout=45) as response:
            expected = f'bytes {offset}-{offset + length - 1}/{self.size}'
            if response.status != 206 or response.headers.get('Content-Range') != expected:
                raise ValueError('Server ignored or changed requested range')
            data = response.read(length + 1)
        self.received += len(data)
        if len(data) != length:
            raise ValueError('Truncated/oversized range response')
        return data


def expected_paths(scene='001', frames=80, semseg=True):
    if not re.fullmatch(r'\d{3}', scene) or not 1 <= frames <= 80:
        raise ValueError('Scene must be three digits; frames must be 1..80')
    root = f'pandaset/{scene}/'
    paths = {root + 'LICENSE.txt', root + 'lidar/poses.json', root + 'lidar/timestamps.json', root + 'meta/gps.json', root + 'meta/timestamps.json'}
    for camera in CAMERAS:
        paths.update(root + f'camera/{camera}/{name}.json' for name in ('intrinsics', 'poses', 'timestamps'))
        paths.update(root + f'camera/{camera}/{index:02}.jpg' for index in range(frames))
    for index in range(frames):
        paths.add(root + f'lidar/{index:02}.pkl.gz')
        paths.add(root + f'annotations/cuboids/{index:02}.pkl.gz')
        if semseg:
            paths.add(root + f'annotations/semseg/{index:02}.pkl.gz')
    if semseg:
        paths.add(root + 'annotations/semseg/classes.json')
    return paths


def central_location(remote):
    length = min(remote.size, 65557)
    tail = remote.read(remote.size - length, length)
    index = tail.rfind(b'PK\x05\x06')
    if index < 0 or index + 22 > len(tail):
        raise ValueError('ZIP end record missing')
    _, disk, central_disk, disk_count, count, size, offset, comment = struct.unpack_from('<4s4H2LH', tail, index)
    if disk or central_disk or index + 22 + comment != len(tail):
        raise ValueError('Unsupported ZIP end record')
    if count == 65535 or offset == 0xffffffff or size == 0xffffffff:
        if index < 20 or tail[index-20:index-16] != b'PK\x06\x07':
            raise ValueError('ZIP64 locator missing')
        _, start_disk, end_offset, disks = struct.unpack_from('<4sLQL', tail, index-20)
        if start_disk or disks != 1:
            raise ValueError('Multi-disk ZIP unsupported')
        record = remote.read(end_offset, 56)
        values = struct.unpack('<4sQ2H2L4Q', record)
        if values[0] != b'PK\x06\x06' or values[4] or values[5]:
            raise ValueError('Invalid ZIP64 end record')
        count, size, offset = values[7], values[8], values[9]
    if offset + size > remote.size:
        raise ValueError('Invalid central directory bounds')
    return offset, size, count


def zip64_values(extra, uncompressed, compressed, offset):
    position = 0
    while position + 4 <= len(extra):
        tag, length = struct.unpack_from('<HH', extra, position)
        payload = extra[position+4:position+4+length]
        if len(payload) != length:
            raise ValueError('Truncated ZIP extra field')
        if tag == 1:
            cursor = 0
            values = []
            for value in (uncompressed, compressed, offset):
                if value == 0xffffffff:
                    if cursor + 8 > len(payload):
                        raise ValueError('Truncated ZIP64 field')
                    value = struct.unpack_from('<Q', payload, cursor)[0]
                    cursor += 8
                values.append(value)
            return values
        position += 4 + length
    if 0xffffffff in (uncompressed, compressed, offset):
        raise ValueError('Required ZIP64 sizes absent')
    return uncompressed, compressed, offset


def inventory(remote, wanted):
    """Stop when every exact expected member is found; no full-catalog assumption."""
    offset, size, count = central_location(remote)
    buffer, cursor, loaded = b'', 0, 0
    found = {}
    def ensure(length):
        nonlocal buffer, cursor, loaded
        if len(buffer) - cursor >= length:
            return
        buffer = buffer[cursor:]
        cursor = 0
        while len(buffer) < length and loaded < size:
            amount = min(256 * 1024, size - loaded)
            buffer += remote.read(offset + loaded, amount)
            loaded += amount
        if len(buffer) < length:
            raise ValueError('Truncated central directory')
    for _ in range(count):
        ensure(46)
        fields = struct.unpack_from('<4s6H3L5H2L', buffer, cursor)
        if fields[0] != b'PK\x01\x02':
            raise ValueError('Invalid central directory entry')
        flags, method, crc, compressed, uncompressed = fields[3], fields[4], fields[7], fields[8], fields[9]
        name_length, extra_length, comment_length = fields[10:13]
        total = 46 + name_length + extra_length + comment_length
        ensure(total)
        name = buffer[cursor+46:cursor+46+name_length].decode('utf-8' if flags & 0x800 else 'cp437')
        if name in wanted:
            if name in found or flags & 1 or method not in (0, 8) or fields[13]:
                raise ValueError('Duplicate, encrypted or unsupported selected member')
            extra = buffer[cursor+46+name_length:cursor+46+name_length+extra_length]
            uncompressed, compressed, member_offset = zip64_values(extra, uncompressed, compressed, fields[16])
            if uncompressed > 32 * MIB or compressed > 32 * MIB:
                raise ValueError('Selected member exceeds bounded decode size')
            found[name] = dict(path=name, offset=member_offset, compressed_bytes=compressed, bytes=uncompressed, crc32=crc, method=method)
        cursor += total
        if found.keys() >= wanted:
            break
    missing = wanted - found.keys()
    if missing:
        raise ValueError(f'Missing {len(missing)} requested members: {sorted(missing)[:3]}')
    return [found[name] for name in sorted(found)]


def member_bytes(remote, entry):
    offset = entry['offset']
    header = remote.read(offset, 30)
    fields = struct.unpack('<4s5H3L2H', header)
    if fields[0] != b'PK\x03\x04' or fields[2] & 1 or fields[3] != entry['method']:
        raise ValueError('Invalid selected local header')
    name = remote.read(offset+30, fields[-2]).decode('utf-8' if fields[2] & 0x800 else 'cp437')
    if name != entry['path']:
        raise ValueError('Local/central filename mismatch')
    data = remote.read(offset+30+fields[-2]+fields[-1], entry['compressed_bytes'])
    if entry['method'] == 8:
        decoder = zlib.decompressobj(-15)
        data = decoder.decompress(data, entry['bytes'] + 1)
        if not decoder.eof or decoder.unused_data or decoder.unconsumed_tail:
            raise ValueError('Invalid/oversized compressed member')
    if len(data) != entry['bytes'] or zlib.crc32(data) & 0xffffffff != entry['crc32']:
        raise ValueError('Member size/CRC mismatch')
    return data


def relative_path(name, scene):
    prefix = f'pandaset/{scene}/'
    if not name.startswith(prefix):
        raise ValueError('Wrong source scene')
    path = PurePosixPath(name[len(prefix):])
    if path.is_absolute() or '..' in path.parts or '\\' in name or not path.parts:
        raise ValueError('Unsafe source path')
    return Path(*path.parts)


def inspect_source(remote, scene='001', frames=80, semseg=True):
    entries = inventory(remote, expected_paths(scene, frames, semseg))
    license_entry = next(entry for entry in entries if entry['path'].endswith('/LICENSE.txt'))
    license_bytes = member_bytes(remote, license_entry)
    text = license_bytes.decode('utf-8')
    if LICENSE_MARKER not in text or 'creativecommons.org/licenses/by/4.0/' not in text:
        raise ValueError('Pinned data license changed or unrecognized')
    return dict(schema=1, dataset='PandaSet', scene=scene, frames=frames, semseg=semseg,
                source_url=URL, source_revision=REVISION, archive_bytes=ARCHIVE_BYTES,
                archive_sha256=ARCHIVE_SHA256, archive_sha256_verified=False,
                selection_complete=True, full_archive_catalog_read=False,
                license='CC BY 4.0 + PandaSet Dataset Terms', license_sha256=hashlib.sha256(license_bytes).hexdigest(),
                license_text=text, attribution='PandaSet — Scale AI, Inc. and Hesai Photonics Technology Co., Ltd.',
                compressed_member_bytes=sum(entry['compressed_bytes'] for entry in entries),
                extracted_member_bytes=sum(entry['bytes'] for entry in entries),
                metadata_network_bytes=remote.received, members=entries,
                status='source_inventory_only', physical_headset=False)


def acquire(remote, report, output):
    require_space(output, report['extracted_member_bytes'])
    output = Path(output)
    root = output / 'source' / report['scene']
    previous = {}
    receipt_path = output / 'acquisition.json'
    if receipt_path.exists():
        receipt = json.loads(receipt_path.read_text())
        if receipt.get('source_revision') == REVISION and receipt.get('scene') == report['scene']:
            previous = {item['path']: item for item in receipt.get('files', [])}
    files, pending = [], []
    for entry in report['members']:
        relative = relative_path(entry['path'], report['scene'])
        path = root / relative
        cached = previous.get(entry['path'])
        if cached and path.is_file() and path.stat().st_size == entry['bytes'] and sha256(path) == cached['sha256']:
            files.append(cached)
            continue
        if path.exists():
            raise ValueError(f'Unverified existing source preserved: {path}')
        pending.append(entry)
    # A source member has at most 65535 local-extra bytes. Coalesce nearby members
    # into bounded requests, then validate every local header/CRC independently.
    # No compressed staging archive is created, even transiently.
    groups = []
    for entry in sorted(pending, key=lambda value: value['offset']):
        end = min(remote.size, entry['offset'] + 30 + len(entry['path'].encode('utf-8')) + 65535 + entry['compressed_bytes'])
        if groups and end - groups[-1][0] <= 8*MIB and entry['offset'] - groups[-1][1] < 256*1024:
            groups[-1][1] = max(end, groups[-1][1])
            groups[-1][2].append(entry)
        else:
            groups.append([entry['offset'], end, [entry]])
    remaining = sum(entry['bytes'] for entry in pending)
    for start, end, entries in groups:
        require_space(output, remaining)
        encoded = remote.read(start, end-start)
        class BufferedRanges:
            def read(self, offset, length):
                if offset < start or offset+length > end:
                    raise ValueError('Selected member outside bounded fetched span')
                return encoded[offset-start:offset-start+length]
        for entry in entries:
            data = member_bytes(BufferedRanges(), entry)
            path = root / relative_path(entry['path'], report['scene'])
            path.parent.mkdir(parents=True, exist_ok=True)
            temporary = path.with_name(path.name + '.part')
            try:
                temporary.write_bytes(data)
                temporary.replace(path)
            finally:
                temporary.unlink(missing_ok=True)
            files.append(dict(path=entry['path'], bytes=len(data), sha256=hashlib.sha256(data).hexdigest()))
            remaining -= len(data)
            # A checkpoint receipt makes interruption recoverable without source replacement.
            write_json(receipt_path, dict(schema=1, source_revision=REVISION, scene=report['scene'], complete=False, files=files))
        print(f'Acquired {len(files)}/{len(report["members"])} members; {remaining} source bytes remain', flush=True)
    receipt = {key: value for key, value in report.items() if key not in ('members', 'license_text')}
    receipt.update(complete=True, files=files, network_bytes=remote.received, source_root=str(root.resolve()), status='acquired_not_render_qualified')
    write_json(receipt_path, receipt)
    return receipt


def verified_source(output):
    output = Path(output)
    receipt = json.loads((output / 'acquisition.json').read_text())
    if not receipt.get('complete') or receipt.get('source_revision') != REVISION:
        raise ValueError('Complete pinned acquisition receipt required')
    root = output / 'source' / receipt['scene']
    paths = {item['path'] for item in receipt['files']}
    if paths != expected_paths(receipt['scene'], receipt['frames'], receipt['semseg']):
        raise ValueError('Acquisition member inventory differs from expected selection')
    for item in receipt['files']:
        path = root / relative_path(item['path'], receipt['scene'])
        if path.stat().st_size != item['bytes'] or sha256(path) != item['sha256']:
            raise ValueError(f'Source hash mismatch: {path}')
    return root, receipt


def pose_fields(pose):
    """Source poses are world-from-sensor, quaternion dictionaries are w,x,y,z."""
    p, q = pose['position'], pose['heading']
    translation = [float(p[axis]) for axis in ('x', 'y', 'z')]
    quaternion = [float(q[axis]) for axis in ('x', 'y', 'z', 'w')]
    if not all(math.isfinite(x) for x in translation + quaternion) or abs(sum(x*x for x in quaternion)-1) > .02:
        raise ValueError('Invalid source pose')
    return translation, quaternion


def source_timestamp_ns(value):
    # Source stores floating-point epoch seconds. Use the actual value, never a frame-rate clock.
    if not math.isfinite(float(value)):
        raise ValueError('Non-finite sensor timestamp')
    return round(float(value) * 1_000_000_000)


def project_world(points, pose, intrinsics):
    """Source camera projection with independent rigid/homogeneous arithmetic check."""
    import numpy as np
    translation, quaternion = pose_fields(pose)
    x, y, z, w = quaternion
    rotation = np.array([[1-2*(y*y+z*z), 2*(x*y-z*w), 2*(x*z+y*w)],
                         [2*(x*y+z*w), 1-2*(x*x+z*z), 2*(y*z-x*w)],
                         [2*(x*z-y*w), 2*(y*z+x*w), 1-2*(x*x+y*y)]])
    if not np.allclose(rotation.T@rotation, np.eye(3), atol=1e-5) or abs(np.linalg.det(rotation)-1) > 1e-5:
        raise ValueError('Camera rotation is not orthonormal')
    transform = np.eye(4)
    transform[:3,:3], transform[:3,3] = rotation, translation
    direct = (np.asarray(points)-translation)@rotation
    homogeneous = np.column_stack([points, np.ones(len(points))])@np.linalg.inv(transform).T
    error = float(np.max(np.abs(direct-homogeneous[:,:3]))) if len(points) else 0.
    if error > 1e-8:
        raise ValueError('Camera projection matrix arithmetic disagrees')
    depth = direct[:,2]
    uv = np.full((len(points),2), np.nan)
    front = depth > .1
    uv[front] = direct[front,:2]/depth[front,None]*[intrinsics['fx'],intrinsics['fy']]+[intrinsics['cx'],intrinsics['cy']]
    return uv, depth, dict(world_from_camera=transform.tolist(), arithmetic_error_m=error,
                          qualification='Source projection arithmetic only; no independent calibration or Unity render claim')


def preview(output, destination, cameras=DEFAULT_CAMERAS):
    import collections
    import numpy as np
    import pandas as pd
    from PIL import Image, ImageDraw
    root, receipt = verified_source(output)
    destination = Path(destination)
    destination.mkdir(parents=True, exist_ok=True)
    frames = sorted(set([0, (receipt['frames']-1)//2, receipt['frames']-1]))
    width, height, header = 640, 360, 30
    sheet = Image.new('RGB', (len(cameras)*width, len(frames)*(height+header)), '#111824')
    overlay = sheet.copy()
    draw, overlay_draw = ImageDraw.Draw(sheet), ImageDraw.Draw(overlay)
    projection_checks = []
    for row, index in enumerate(frames):
        points = pd.read_pickle(root/'lidar'/f'{index:02}.pkl.gz')[['x','y','z']].to_numpy(dtype=np.float64)
        points = points[np.linspace(0,len(points)-1,min(16000,len(points)),dtype=np.int64)]
        for col, camera in enumerate(cameras):
            folder = root/'camera'/camera
            source_image = folder/f'{index:02}.jpg'
            with Image.open(source_image) as image:
                source_width, source_height = image.size
                reduced = image.resize((width,height))
            location = (col*width, row*(height+header)+header)
            sheet.paste(reduced, location)
            overlay.paste(reduced, location)
            caption = f'{camera} | original frame {index:02}'
            draw.text((col*width+8,row*(height+header)+8),caption,fill='white')
            overlay_draw.text((col*width+8,row*(height+header)+8),caption+' | LiDAR projection',fill='white')
            poses = json.loads((folder/'poses.json').read_text())
            intrinsics = json.loads((folder/'intrinsics.json').read_text())
            uv, depth, check = project_world(points, poses[index], intrinsics)
            visible = (depth>.1)&(uv[:,0]>=0)&(uv[:,0]<source_width)&(uv[:,1]>=0)&(uv[:,1]<source_height)
            for x,y in uv[visible]:
                px,py = location[0]+x*width/source_width,location[1]+y*height/source_height
                overlay_draw.ellipse((px-1,py-1,px+1,py+1),fill=(255,210,40))
            check.update(camera=camera,frame=index,source_image_sha256=sha256(source_image),
                         source_points_tested=len(points),positive_depth_points=int((depth>.1).sum()),visible_points=int(visible.sum()),
                         intrinsic=intrinsics,source_resolution=[source_width,source_height])
            projection_checks.append(check)
    sheet.save(destination/'source-contact-sheet.jpg',quality=92)
    overlay.save(destination/'source-lidar-registration.jpg',quality=92)
    labels, tracks, bindings = collections.Counter(), {}, []
    times = json.loads((root/'lidar/timestamps.json').read_text())
    for index in range(receipt['frames']):
        boxes = pd.read_pickle(root/'annotations/cuboids'/f'{index:02}.pkl.gz')
        for _,box in boxes.iterrows():
            identity,label = str(box['uuid']),str(box['label'])
            labels[label] += 1
            track = tracks.setdefault(identity,dict(source_uuid=identity,label=label,first_frame=index,last_frame=index,observations=0))
            if track['label'] != label:
                raise ValueError('Source track changed label; manual review required')
            track.update(last_frame=index, observations=track['observations']+1)
            bindings.append(dict(frame=index,timestamp_ns=str(source_timestamp_ns(times[index])),source_uuid=identity,
                                 label=label,center=[float(box['position.'+axis]) for axis in 'xyz'],
                                 dimensions=[float(box['dimensions.'+axis]) for axis in 'xyz'],yaw=float(box['yaw']),
                                 source_sensor_id=int(box['cuboids.sensor_id']) if 'cuboids.sensor_id' in box else None))
    write_json(destination/'source-object-bindings.json',dict(schema=1,scene=receipt['scene'],source_revision=REVISION,
               source_acquisition_sha256=sha256(Path(output)/'acquisition.json'),label_origin='Original publisher cuboid labels and UUIDs, no inferred classifications',
               class_observation_counts=dict(labels),tracks=list(tracks.values()),bindings=bindings))
    report=dict(schema=1,scene=receipt['scene'],frames=frames,cameras=list(cameras),projection_checks=projection_checks,
                class_observation_counts=dict(labels),unique_tracks=len(tracks),
                source_acquisition_sha256=sha256(Path(output)/'acquisition.json'),
                contact_sheet_sha256=sha256(destination/'source-contact-sheet.jpg'),
                registration_image_sha256=sha256(destination/'source-lidar-registration.jpg'),
                status='source_preview_not_unity_render_qualified',physical_headset=False)
    write_json(destination/'preview.json', report)
    return report


def convert(output, destination, max_points=50000, cameras=DEFAULT_CAMERAS):
    import numpy as np
    import pandas as pd
    from PIL import Image
    import rerun as rr
    import rerun.blueprint as rrb

    if max_points < 1 or not cameras or len(set(cameras)) != len(cameras) or set(cameras) - set(CAMERAS):
        raise ValueError('Invalid point budget/camera selection')
    root, receipt = verified_source(output)
    destination = Path(destination)
    if destination.exists():
        raise ValueError('Preserve existing RRD; choose an unused destination')
    require_space(destination, 256 * MIB)
    destination.parent.mkdir(parents=True, exist_ok=True)
    temporary = destination.with_name(destination.name + '.part')
    camera_data = {}
    for camera in cameras:
        folder = root / 'camera' / camera
        camera_data[camera] = {key: json.loads((folder / (key+'.json')).read_text()) for key in ('poses', 'timestamps', 'intrinsics')}
        if min(len(camera_data[camera][key]) for key in ('poses', 'timestamps')) < receipt['frames']:
            raise ValueError('Source camera stream shorter than selection')
    times = json.loads((root / 'lidar/timestamps.json').read_text())
    poses = json.loads((root / 'lidar/poses.json').read_text())
    if min(len(times), len(poses)) < receipt['frames']:
        raise ValueError('Source LiDAR stream shorter than selection')
    rec = rr.RecordingStream('rerun_xr_selection_pandaset_' + receipt['scene'])
    rec.save(str(temporary))
    source_rows = []
    try:
        rec.log('world', rr.ViewCoordinates.RIGHT_HAND_Z_UP, static=True)
        rec.log('provenance', rr.TextDocument(json.dumps({k: receipt[k] for k in ('source_url', 'source_revision', 'license', 'attribution')}, indent=2)), static=True)
        sensor_views = []
        for camera, data in camera_data.items():
            entity = f'world/cameras/{camera}'
            with Image.open(root/'camera'/camera/'00.jpg') as image:
                width, height = image.size
            intrinsics = data['intrinsics']
            rec.log(entity+'/image', rr.Pinhole(focal_length=[intrinsics['fx'], intrinsics['fy']], principal_point=[intrinsics['cx'], intrinsics['cy']], resolution=[width, height]), static=True)
            sensor_views.append(rrb.Spatial2DView(name=camera.replace('_camera','').replace('_',' ').title(), origin=entity+'/image'))
        rec.send_blueprint(rrb.Horizontal(rrb.Spatial3DView(name='PandaSet street', origin='world'), rrb.Vertical(*sensor_views), column_shares=[3, 1]))
        for index in range(receipt['frames']):
            filename = f'{index:02}.pkl.gz'
            frame = pd.read_pickle(root/'lidar'/filename)
            columns = ['x', 'y', 'z', 'i', 't', 'd']
            if set(columns) - set(frame.columns):
                raise ValueError('Unexpected PandaSet LiDAR schema')
            ids = np.linspace(0, len(frame)-1, min(max_points, len(frame)), dtype=np.int64)
            points = frame[['x','y','z']].to_numpy(dtype=np.float32)[ids]
            if not np.isfinite(points).all():
                raise ValueError('Invalid source LiDAR positions')
            if receipt['semseg']:
                classes = pd.read_pickle(root/'annotations/semseg'/filename)
                if len(classes) != len(frame):
                    raise ValueError('Semantic point association mismatch')
                labels = classes['class'].to_numpy()[ids].astype(np.uint32)
                # Explicitly derived display colors; positions remain original world coordinates.
                colors = np.column_stack([(labels*73+59)%206+40, (labels*151+31)%206+40, (labels*199+17)%206+40]).astype(np.uint8)
            else:
                intensity = np.clip(frame['i'].to_numpy()[ids], 0, 255).astype(np.uint8)
                colors = np.repeat(intensity[:,None], 3, axis=1)
            time = source_timestamp_ns(times[index])
            rec.set_time('timestamp', timestamp=np.datetime64(time, 'ns'))
            rec.set_time('frame_index', sequence=index)
            metadata = dict(source_point_index=ids, sensor_id=frame['d'].to_numpy()[ids], source_point_timestamp=frame['t'].to_numpy()[ids])
            if receipt['semseg']:
                metadata['source_semantic_class'] = labels
            rec.log('world/lidar', rr.Points3D(points, colors=colors, radii=.025), rr.AnyValues(**metadata))
            translation, quaternion = pose_fields(poses[index])
            rec.log('world/ego', rr.Transform3D(translation=translation, quaternion=quaternion))
            boxes = pd.read_pickle(root/'annotations/cuboids'/filename)
            # Both sensors' original boxes are retained, including any overlap duplicates.
            required = ['position.x','position.y','position.z','dimensions.x','dimensions.y','dimensions.z','yaw','uuid','label']
            if set(required) - set(boxes.columns):
                raise ValueError('Unexpected source cuboid schema')
            centers = boxes[required[:3]].to_numpy(dtype=np.float32)
            sizes = boxes[required[3:6]].to_numpy(dtype=np.float32)
            yaw = boxes['yaw'].to_numpy(dtype=np.float64)
            if not np.isfinite(centers).all() or not np.isfinite(sizes).all() or not np.isfinite(yaw).all() or (sizes <= 0).any():
                raise ValueError('Invalid source cuboid geometry')
            rotations = np.column_stack([np.zeros(len(yaw)), np.zeros(len(yaw)), np.sin(yaw/2), np.cos(yaw/2)])
            rec.log('world/boxes', rr.Boxes3D(centers=centers, sizes=sizes, quaternions=rotations, labels=boxes['label'].astype(str).tolist()), rr.AnyValues(source_uuid=boxes['uuid'].astype(str).tolist()))
            for camera, data in camera_data.items():
                camera_time = source_timestamp_ns(data['timestamps'][index])
                rec.set_time('timestamp', timestamp=np.datetime64(camera_time, 'ns'))
                translation, quaternion = pose_fields(data['poses'][index])
                entity = f'world/cameras/{camera}'
                rec.log(entity, rr.Transform3D(translation=translation, quaternion=quaternion))
                rec.log(entity+'/image', rr.EncodedImage(path=root/'camera'/camera/f'{index:02}.jpg'))
            source_rows.append(dict(frame=index, lidar_timestamp_ns=str(time), source_points=len(frame), delivered_points=len(ids), boxes=len(boxes)))
        rec.flush()
        rec.disconnect()
        temporary.replace(destination)
    finally:
        rec.disconnect()
        temporary.unlink(missing_ok=True)
    report = dict(schema=1, source_acquisition_sha256=sha256(Path(output)/'acquisition.json'),
                  source_revision=REVISION, scene=receipt['scene'], rrd_sha256=sha256(destination), rrd_bytes=destination.stat().st_size,
                  rrd=str(destination.resolve()), sdk_version=rr.__version__, rows=source_rows,
                  cameras=list(cameras), max_points=max_points, timeline='timestamp',
                  source_coordinate_policy='Original world XYZ, right-handed Z-up; cameras world-from-sensor RDF; original yaw boxes',
                  derived='Evenly spaced original point subset; semantic/intensity display colors; authored layout. JPEG bytes retained. Source epoch float seconds rounded to ns.',
                  rights='CC BY 4.0 + PandaSet Dataset Terms; retain source LICENSE.txt and attribution',
                  status='converted_not_render_qualified', physical_headset=False)
    write_json(destination.with_suffix('.provenance.json'), report)
    return report


def verify_archive_stream(stream, package):
    """Compare every decompressed RXBA member with the immutable package inventory."""
    package = Path(package)
    original = (package/'manifest.json').read_bytes()
    manifest = json.loads(original)
    expected = {item['path']: (item['length'], item['sha256']) for item in manifest['files']}
    if len(expected) != len(manifest['files']) or 'manifest.json' in expected:
        raise ValueError('Duplicate package inventory path')
    expected['manifest.json'] = (len(original), hashlib.sha256(original).hexdigest())
    def exact(size):
        value = stream.read(size)
        if len(value) != size:
            raise ValueError('Truncated RXBA archive')
        return value
    if exact(8) != b'RXBA0001':
        raise ValueError('Invalid RXBA archive magic')
    count, = struct.unpack('<I', exact(4))
    if count != len(expected) or count > 4096:
        raise ValueError('RXBA inventory count mismatch')
    seen, total = set(), 0
    for _ in range(count):
        name_bytes, size = struct.unpack('<HQ', exact(10))
        digest = exact(32).hex()
        if not 0 < name_bytes <= 1024:
            raise ValueError('Invalid RXBA path length')
        name = exact(name_bytes).decode('utf-8')
        if name in seen or name not in expected or PurePosixPath(name).is_absolute() or '..' in PurePosixPath(name).parts:
            raise ValueError('Unexpected or duplicate RXBA member')
        seen.add(name)
        if (size,digest) != expected[name] or size > 1024**3 or total+size > 1024**3:
            raise ValueError('RXBA member differs from source manifest')
        actual = hashlib.sha256()
        remaining = size
        while remaining:
            chunk = exact(min(1024*1024,remaining))
            actual.update(chunk); remaining -= len(chunk)
        if actual.hexdigest() != digest or sha256(package/name) != digest:
            raise ValueError('RXBA member checksum differs from source package')
        total += size
    if stream.read(1):
        raise ValueError('Trailing RXBA archive data')
    if (package/'manifest.json').read_bytes() != original:
        raise ValueError('Source package manifest changed during verification')
    return dict(schema=1,result='all_archive_members_match_source_package',files=count,
                unpacked_bytes=total,package_manifest_sha256=hashlib.sha256(original).hexdigest(),
                package_complete=manifest['complete'],source_package_unchanged=True,
                rendered_in_app=False,physical_headset=False)


def verify_archive(archive, package, output):
    process = subprocess.Popen(['zstd','-q','-d','-c',str(archive)],stdout=subprocess.PIPE)
    try:
        report = verify_archive_stream(process.stdout,package)
        if process.wait():
            raise ValueError('Zstandard integrity verification failed')
    except BaseException:
        process.kill(); process.wait(); raise
    finally:
        process.stdout.close()
    report.update(archive=str(Path(archive).resolve()),archive_bytes=Path(archive).stat().st_size,
                  archive_sha256=sha256(Path(archive)))
    write_json(output,report)
    return report


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('action', choices=['inspect', 'acquire', 'preview', 'convert', 'verify-archive'])
    parser.add_argument('--output', type=Path, default=DEFAULT_OUTPUT)
    parser.add_argument('--scene', default='001')
    parser.add_argument('--frames', type=int, default=80)
    parser.add_argument('--no-semseg', action='store_true')
    parser.add_argument('--metadata-mib', type=int, default=5)
    parser.add_argument('--destination', type=Path)
    parser.add_argument('--package', type=Path)
    parser.add_argument('--archive', type=Path)
    parser.add_argument('--max-points', type=int, default=50000)
    parser.add_argument('--cameras', nargs='+', choices=CAMERAS, default=list(DEFAULT_CAMERAS))
    args = parser.parse_args()
    # Generated source and receipts stay on the configured external development drive.
    if not args.output.resolve().is_relative_to(Path('/Volumes/M2_EXT_1/Development')):
        parser.error('--output must be beneath /Volumes/M2_EXT_1/Development')
    if args.action == 'verify-archive':
        if not args.package or not args.archive:
            parser.error('verify-archive requires --package and --archive')
        report = verify_archive(args.archive,args.package,args.output/'archive-roundtrip.json')
    elif args.action == 'preview':
        destination = args.destination or DEFAULT_OUTPUT/'preview'
        if not destination.resolve().is_relative_to(Path('/Volumes/M2_EXT_1/Development')):
            parser.error('--destination must be on the external development drive')
        report = preview(args.output, destination, tuple(args.cameras[:3]))
    elif args.action == 'convert':
        destination = args.destination or args.output / f'pandaset-{args.scene}.rrd'
        if not destination.resolve().is_relative_to(Path('/Volumes/M2_EXT_1/Development')):
            parser.error('--destination must be on the external development drive')
        report = convert(args.output, destination, args.max_points, tuple(args.cameras))
    else:
        remote = Ranges(budget=args.metadata_mib*MIB)
        report = inspect_source(remote, args.scene, args.frames, not args.no_semseg)
        write_json(args.output/'inventory.json', report)
        if args.action == 'acquire':
            remote.budget += report['compressed_member_bytes'] + len(report['members'])*131072
            report = acquire(remote, report, args.output)
    print(json.dumps({key:value for key,value in report.items() if key not in ('members','files','license_text','rows')}, indent=2))


if __name__ == '__main__':
    main()
