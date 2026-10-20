#!/usr/bin/env python3
"""Verify real registered TUM RGB-D through the public wire against original PNGs.

Run through scripts/dev with a Python environment containing websockets/numpy/Pillow.
This is source/transport acceptance; Unity and physical-device gates remain separate.
"""
import argparse
import asyncio
from bisect import bisect_left, bisect_right
from decimal import Decimal
import hashlib
import io
import json
import os
from pathlib import Path
import struct
import time


def digest(path):
    return hashlib.file_digest(path.open('rb'), 'sha256').hexdigest()


def index(root, name):
    rows = []
    for line in (root / (name + '.txt')).read_text().splitlines():
        if line.strip() and not line.lstrip().startswith('#'):
            timestamp, relative = line.split()
            rows.append((int(Decimal(timestamp) * 1_000_000_000), root / relative))
    return rows


def parts(scene):
    for entity in scene['entities']:
        yield entity
        for part in entity.get('attachments', []):
            yield dict(entity, **part)


def references(scene):
    return sorted({blob for entity in parts(scene)
                   for blob in entity.get('blob_ids', []) + entity.get('resource_blob_ids', [])})


def median_reference(source, stride):
    """Independent vectorized value + smallest original index among tied medians."""
    import numpy as np
    height, width = source.shape
    out_width = (width + stride - 1) // stride
    out_height = (height + stride - 1) // stride
    padded = np.zeros((out_height * stride, out_width * stride), dtype=np.uint32)
    padded[:height, :width] = source
    blocks = padded.reshape(out_height, stride, out_width, stride).transpose(0, 2, 1, 3).reshape(out_height, out_width, -1)
    counts = (blocks > 0).sum(axis=2)
    ordered = np.sort(np.where(blocks > 0, blocks, 65536), axis=2)
    medians = np.take_along_axis(ordered, (np.maximum(counts - 1, 0) // 2)[:, :, None], axis=2)[:, :, 0]
    medians = np.where(counts > 0, medians, 0)
    y, x = np.indices(padded.shape)
    indices = (y * width + x).astype(np.uint32)
    indices[(y >= height) | (x >= width)] = np.iinfo(np.uint32).max
    indices = indices.reshape(out_height, stride, out_width, stride).transpose(0, 2, 1, 3).reshape(out_height, out_width, -1)
    selected = np.where(blocks == medians[:, :, None], indices, np.iinfo(np.uint32).max).min(axis=2)
    return medians, selected


async def verify(args):
    import numpy as np
    from PIL import Image
    import websockets
    depth_rows, rgb_rows = index(args.source, 'depth'), index(args.source, 'rgb')
    depth_times, rgb_times = [t for t, _ in depth_rows], [t for t, _ in rgb_rows]
    first, last = depth_times[0], depth_times[-1]
    source_frames = {}
    samples, identities = [], {}
    async with websockets.connect(args.endpoint, max_size=64 * 1024 * 1024 + 24) as ws:
        async def send(message):
            await ws.send(json.dumps(message) + '\n')

        async def receive(kind, forbidden=()):
            for _ in range(200):
                raw = await asyncio.wait_for(ws.recv(), 90)
                assert isinstance(raw, str), 'Unexpected binary outside blob request'
                value = json.loads(raw)
                assert value['type'] not in forbidden, 'Hidden view emitted ' + value['type']
                assert value['type'] != 'error' or kind == 'error', value
                if value['type'] == kind:
                    return value
            raise AssertionError('Missing reply: ' + kind)

        async def seek(cursor):
            await send(dict(type='time_request', timeline='recording', t=cursor, mode='paused'))
            assert (await receive('time'))['t'] == cursor
            return await receive('scene')

        await send(dict(type='hello_request', protocol='rerun-xr/1', token=args.token,
                        max_minor=1, extensions=['typed_depth', 'entity_attachments', 'multi_view'], ts_client=time.time()))
        hello = await receive('hello')
        assert hello['minor'] == 1 and 'typed_depth' in hello['extensions']
        recording = await receive('recording')
        assert any(t['name'] == 'recording' for t in recording['timelines'])
        blueprint = await receive('blueprint')
        await receive('scene')
        assert blueprint['views'][0]['view_coordinates'] == 'RDF', 'Converted TUM camera-local frame must be explicit'
        depth_view = next(v['view_id'] for v in blueprint['views'] if v.get('presentation') == 'depth_panel')
        all_views = [v['view_id'] for v in blueprint['views']]
        matrix = sorted({first, last, *(first + (last - first) * i // 10 for i in range(11))})
        sequence = matrix + [matrix[-1], matrix[4], matrix[0], matrix[-1]]
        for cursor in sequence:
            scene = await seek(cursor)
            cloud = next(e for e in parts(scene) if e['kind'] == 'depth')
            panel = next(e for e in parts(scene) if e['kind'] == 'depth_panel')
            assert panel['view_id'] == depth_view and cloud['view_id'] == 0
            assert panel['entity_idx'] == cloud['entity_idx'] and panel['blob_ids'] == cloud['blob_ids']
            assert cloud['rate']['delivered_hz'] == 5 and panel['rate']['delivered_hz'] == 5
            grid = max(first, cursor // 200_000_000 * 200_000_000)
            expected_depth_time = depth_times[bisect_right(depth_times, grid) - 1]
            parameters = cloud['params']
            assert parameters['sample_time'] == expected_depth_time, 'Depth does not follow the independent 5 Hz grid'
            at = bisect_left(rgb_times, expected_depth_time)
            nearest = min(range(max(0, at - 1), min(len(rgb_times), at + 1)), key=lambda i: (abs(rgb_times[i] - expected_depth_time), rgb_times[i]))
            assert abs(rgb_times[nearest] - expected_depth_time) <= 34_000_000
            assert parameters['color_sample_time'] == rgb_times[nearest]
            assert parameters['color_depth_sample_time'] == expected_depth_time
            color_id = parameters['color_blob_id']
            assert color_id in cloud['resource_blob_ids']
            ids = references(scene)
            if cursor in identities:
                assert ids == identities[cursor], 'Reverse/repeat seek changed immutable identity'
            identities[cursor] = ids
            await send(dict(type='blob_request', blob_ids=ids))
            frames = {}
            while len(frames) < len(ids):
                frame = await asyncio.wait_for(ws.recv(), 90)
                assert isinstance(frame, bytes)
                fourcc, minor, flags, blob, _, size = struct.unpack_from('<4sHHQII', frame)
                assert flags == 0 and len(frame) == size + 24 and minor in (0, 1)
                frames[blob] = frame
            frame = frames[cloud['blob_ids'][0]]
            assert frame[:4] == b'DPTH' and struct.unpack_from('<H', frame, 4)[0] == 1
            width, height, fmt, datatype, flags, meter = struct.unpack_from('<HHBBHd', frame, 24)
            assert fmt == 2 and datatype == 8 and meter == 5000 and flags == 1
            assert (width, height) == (320, 240)
            assert panel['params']['source_range'][0] == 0
            tile_values = np.frombuffer(frame, '<u2', width * height, 40).reshape(height, width)
            tile_indices = np.frombuffer(frame, '<u4', width * height, 40 + width * height * 2).reshape(height, width)
            source_path = depth_rows[bisect_left(depth_times, expected_depth_time)][1]
            with Image.open(source_path) as image:
                source = np.asarray(image, dtype=np.uint32)
            expected, selected = median_reference(source, 2)
            assert np.array_equal(expected, tile_values), 'Typed depth values differ from original PNG medians'
            assert np.array_equal(selected, tile_indices), 'Selected source coordinates differ from independent medians'
            source_frames[str(source_path)] = digest(source_path)
            fx, fy, cx, cy = parameters['intrinsics']
            assert np.allclose([fx, fy, cx, cy], np.array([535.4, 539.2, 320.1, 247.6]) / 2, rtol=0, atol=2e-5)
            assert parameters['source_resolution'] == [640, 480] and parameters['sample_stride'] == 2
            color_frame = frames[color_id]
            assert color_frame[:4] == b'IMG '
            color_width, color_height, color_format = struct.unpack_from('<HHB', color_frame, 24)
            assert (color_width, color_height) == (640, 480)
            if color_format in (1, 2):
                with Image.open(io.BytesIO(color_frame[32:])) as image:
                    actual_rgb = np.asarray(image.convert('RGBA'))
            else:
                assert color_format == 4
                actual_rgb = np.frombuffer(color_frame, 'u1', color_width * color_height * 4, 32).reshape(color_height, color_width, 4)
            rgb_path = rgb_rows[nearest][1]
            with Image.open(rgb_path) as image:
                assert np.array_equal(actual_rgb, np.asarray(image.convert('RGBA'))), 'Paired RGB differs from original PNG'
            source_frames[str(rgb_path)] = digest(rgb_path)
            gpu_samples = []
            for pixel in sorted({0, width - 1, width * height - 1, width * (height // 2) + width // 2,
                                 *(int(v) for v in np.linspace(0, width * height - 1, 64))}):
                raw = int(expected.flat[pixel])
                source_index = int(selected.flat[pixel])
                x, y = source_index % 640, source_index // 640
                z = raw / 5000
                gpu_samples.append(dict(pixel=pixel, raw=raw, source_index=source_index,
                                        rdf=[(x - 320.1) * z / 535.4, (y - 247.6) * z / 539.2, z],
                                        rgb=[int(v) for v in actual_rgb[y, x, :3]]))
            samples.append(dict(cursor=cursor, depth_time=expected_depth_time, color_time=rgb_times[nearest],
                                depth_id=cloud['blob_ids'][0], color_id=color_id, pixels=width * height,
                                selected_source_indices_match=True, original_color_matches=True, gpu_samples=gpu_samples))
        await send(dict(type='subscribe_request', views=[depth_view]))
        await receive('subscription')
        panel_only = await receive('scene')
        assert {e['kind'] for e in parts(panel_only)} == {'depth_panel'}
        assert len(references(panel_only)) == 1
        await seek(matrix[3])
        await send(dict(type='subscribe_request', views=[]))
        await receive('subscription')
        await send(dict(type='time_request', timeline='recording', t=first, mode='paused'))
        await receive('time', forbidden=('scene', 'blueprint'))
        await send(dict(type='subscribe_request', views=[]))
        await receive('subscription', forbidden=('scene', 'blueprint'))
        await send(dict(type='subscribe_request', views=all_views))
        await receive('subscription')
        await receive('scene')
        restored = await seek(first)
        assert references(restored) == identities[first]
        await send(dict(type='budget_request', rates={'depth': 0}))
        await receive('error')
        after = await seek(first)
        assert references(after) == identities[first] and after['class_rates']['depth'] == 5
    return dict(result='passed', scope='authentic TUM source and transport; Unity/device gates separate',
                source=str(args.source), recording=str(args.recording), recording_sha256=digest(args.recording),
                original_frame_hashes=source_frames, samples=samples, depth_hz=5,
                exact_medians=True, exact_representative_pixels=True, calibrated_nearest_rgb=True,
                reverse_seek=True, independent_depth_panel=True, hidden_delivery_suppressed=True,
                transactional_budget=True, hardware_verified=False)


def main():
    root = Path(os.environ['RERUN_XR_DATASETS']) / 'm2'
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--source', type=Path, default=root / 'rgbd_dataset_freiburg3_sitting_xyz')
    parser.add_argument('--recording', type=Path, default=root / 'tum-fr3-sitting-xyz-rdf.rrd')
    parser.add_argument('--endpoint', default='ws://127.0.0.1:8788/ws')
    parser.add_argument('--token', default=os.environ.get('RERUN_XR_TOKEN'))
    parser.add_argument('--output', type=Path, default=Path(os.environ['RERUN_XR_BUILDS']) / 'rgbd/transport-verification.json')
    args = parser.parse_args()
    if not args.token:
        parser.error('RERUN_XR_TOKEN required')
    if not args.output.resolve().is_relative_to(Path(os.environ['RERUN_XR_BUILDS']).resolve()):
        parser.error('Reports must stay on the SSD builds volume')
    report = asyncio.run(verify(args))
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(report, indent=2) + '\n')
    print('PASS: authentic TUM RGB-D values, representative pixels, RGB pairing, 5 Hz grid, reverse seeks and independent panels')


if __name__ == '__main__':
    main()
