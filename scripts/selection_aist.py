#!/usr/bin/env python3
"""Select one genuine AIST episode without fetching its 13 GB ZIP.

Network acquisition is explicit. ``catalog`` reads bounded ZIP metadata only;
``acquire`` streams and CRC-verifies just the selected ZIP member. Inventory and
conversion operate on staged local inputs. uint8 depth is NEVER metric geometry.
"""
from __future__ import annotations

import argparse
from collections import OrderedDict
from decimal import Decimal
import hashlib
import io
import json
import math
import os
from pathlib import Path
import re
import shutil
import urllib.request
import zipfile

AIST_URL = 'https://www.dropbox.com/scl/fi/6xl9p8isaqafawiacwbql/fold_big_towel.zip?rlkey=mu8c0l0plg0g5ji1zfti2pxp6&dl=1'
AIST_BYTES = 12_974_207_671
AIST_MEMBER = 'fold_big_towel/episode_23.hdf5'
CAMERAS = ('cam_high', 'cam_low', 'cam_left_wrist', 'cam_right_wrist')
MIN_FREE = 30 * 1024**3


def digest(path):
    with Path(path).open('rb') as f:
        return hashlib.file_digest(f, 'sha256').hexdigest()


def write_json(path, value):
    path = Path(path)
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(value, indent=2, allow_nan=False) + '\n')


def require_space(destination, bytes_needed):
    parent = Path(destination).resolve().parent
    while not parent.exists():
        parent = parent.parent
    free = shutil.disk_usage(parent).free
    if free - bytes_needed < MIN_FREE:
        raise ValueError(f'Insufficient free space before acquisition: {free} bytes; need {bytes_needed} and must retain at least 30 GiB free')
    return free


class HttpRangeFile(io.RawIOBase):
    """Seekable, bounded HTTP reader; never silently accepts a full-file reply.

    zipfile handles central-directory ZIP64 offsets and validates member CRCs.
    ETag/Last-Modified is bound across requests; changed objects fail closed.
    """
    def __init__(self, url, expected_size=None, budget=5 * 1024**2, block_size=65536):
        self.url, self.pos, self.budget = url, 0, budget
        self.block_size, self.downloaded, self.cache = block_size, 0, OrderedDict()
        with urllib.request.urlopen(urllib.request.Request(url, method='HEAD'), timeout=60) as r:
            self.size = int(r.headers['Content-Length'])
            self.etag = r.headers.get('ETag')
            self.modified = r.headers.get('Last-Modified')
        if expected_size is not None and self.size != expected_size:
            raise ValueError(f'Source length changed: {self.size} != {expected_size}')

    def readable(self): return True
    def seekable(self): return True
    def tell(self): return self.pos

    def seek(self, offset, whence=0):
        target = offset if whence == 0 else self.pos + offset if whence == 1 else self.size + offset if whence == 2 else -1
        if target < 0:
            raise ValueError('Invalid seek')
        self.pos = target
        return target

    def _block(self, index):
        if index in self.cache:
            self.cache.move_to_end(index)
            return self.cache[index]
        start = index * self.block_size
        end = min(start + self.block_size, self.size) - 1
        length = end - start + 1
        if self.downloaded + length > self.budget:
            raise ValueError('HTTP range byte budget exceeded')
        headers = {'Range': f'bytes={start}-{end}', 'Accept-Encoding': 'identity'}
        if self.etag:
            headers['If-Match'] = self.etag
        with urllib.request.urlopen(urllib.request.Request(self.url, headers=headers), timeout=90) as r:
            if r.status != 206 or r.headers.get('Content-Range') != f'bytes {start}-{end}/{self.size}':
                raise ValueError('Server did not honor the exact HTTP byte range')
            if self.etag and r.headers.get('ETag') != self.etag:
                raise ValueError('Remote source ETag changed')
            if self.modified and r.headers.get('Last-Modified') != self.modified:
                raise ValueError('Remote source modification time changed')
            data = r.read(length + 1)
        if len(data) != length:
            raise ValueError('Truncated or oversized HTTP range')
        self.downloaded += len(data)
        self.cache[index] = data
        while len(self.cache) > 8:
            self.cache.popitem(last=False)
        return data

    def read(self, size=-1):
        size = max(0, self.size - self.pos) if size < 0 else min(size, max(0, self.size - self.pos))
        output = bytearray()
        while size:
            index, offset = divmod(self.pos, self.block_size)
            block = self._block(index)
            count = min(size, len(block) - offset)
            output.extend(block[offset:offset + count])
            self.pos += count
            size -= count
        return bytes(output)

    def readinto(self, buffer):
        data = self.read(len(buffer))
        buffer[:len(data)] = data
        return len(data)


def member_inventory(archive):
    with zipfile.ZipFile(archive) as z:
        return [dict(name=i.filename, compressed_bytes=i.compress_size,
                     source_bytes=i.file_size, crc32=f'{i.CRC:08x}', compression=i.compress_type,
                     header_offset=i.header_offset) for i in z.infolist() if not i.is_dir()]


def extract_episode(archive, output, member=AIST_MEMBER):
    """Atomic extraction of exactly one selected member; arbitrary paths never used."""
    output = Path(output)
    if output.exists():
        raise ValueError('Refusing to replace an existing source')
    with zipfile.ZipFile(archive) as z:
        info = z.getinfo(member)
        if info.is_dir() or info.flag_bits & 1:
            raise ValueError('Selected episode must be an unencrypted regular file')
        free_before = require_space(output, info.file_size)
        output.parent.mkdir(parents=True, exist_ok=True)
        partial = output.with_name(output.name + '.part')
        try:
            with z.open(info) as source, partial.open('xb') as target:
                shutil.copyfileobj(source, target, 1024**2)
            if partial.stat().st_size != info.file_size:
                raise ValueError('Extracted size mismatch')
            checksum = digest(partial)
            partial.rename(output)
        finally:
            partial.unlink(missing_ok=True)
    return dict(source_member=member, source_bytes=info.file_size,
                compressed_member_bytes=info.compress_size, zip_crc32=f'{info.CRC:08x}',
                sha256=checksum, path=str(output.resolve()), free_before_bytes=free_before,
                free_after_bytes=shutil.disk_usage(output.parent).free,
                qualification='source extraction only; no application/device validation')


def _plain(value):
    if hasattr(value, 'tolist'): return value.tolist()
    if isinstance(value, bytes): return value.decode('utf8')
    return value


def jpeg_payload(row):
    data = bytes(row)
    end = data.rfind(b'\xff\xd9')
    if not data.startswith(b'\xff\xd8') or end < 2 or any(data[end + 2:]):
        raise ValueError('Expected JPEG bitstream with only zero padding')
    return data[:end + 2]


def nominal_time_ns(frame_index, declared_rate):
    """Derived playback coordinate, never a claimed sensor timestamp."""
    return int(Decimal(frame_index) * Decimal(1_000_000_000) / Decimal(str(declared_rate)))


def inventory_episode(source):
    import h5py
    source = Path(source)
    before = digest(source)
    datasets = {}
    with h5py.File(source, 'r') as f:
        attrs = {k: _plain(v) for k, v in f.attrs.items()}
        def visit(name, item):
            if isinstance(item, h5py.Dataset):
                datasets[name] = dict(shape=list(item.shape), dtype=str(item.dtype),
                                      attributes={k: _plain(v) for k, v in item.attrs.items()})
        f.visititems(visit)
        steps = f['observations/qpos'].shape[0]
        for cam in CAMERAS:
            data = f['observations/images/' + cam]
            if data.shape[0] != steps:
                raise ValueError('Camera and qpos sample counts differ')
        rate = float(attrs['frame_rate'])
        if not math.isfinite(rate) or rate <= 0:
            raise ValueError('Invalid source frame_rate')
    if digest(source) != before:
        raise ValueError('Source changed during inventory')
    return dict(source=str(source.resolve()), sha256=before, source_bytes=source.stat().st_size,
                source_attributes=attrs, datasets=datasets, samples=steps,
                nominal_duration_seconds=steps / rate,
                timeline=dict(kind='original sample index', source_frame_rate=rate,
                              sensor_timestamps_available=False,
                              derived_playback=dict(name='nominal_time', kind='duration',
                                                    formula='floor(frame_index * 1000000000 / declared file frame_rate) nanoseconds',
                                                    source='declared file frame_rate only; public camera cadence differs',
                                                    sensor_timestamps=False),
                              duration_basis='sample count / declared file frame_rate; not independently observed camera timing'),
                license='CC-BY-4.0', source_url='https://aistairc.github.io/aist_bimanip_site/',
                calibration_status='unavailable: no verified intrinsics, extrinsics, depth scale or RGB/depth registration',
                depth_policy='uint8 observations are image panels only; never backprojected as metric depth',
                qualification='inventory only; not rendered or device qualified')


def convert_episode(source, output, start=0, stop=None, step=1):
    import h5py
    import numpy as np
    import rerun as rr
    import rerun.blueprint as rrb
    report = inventory_episode(source)
    count = report['samples']
    stop = count if stop is None else stop
    if step < 1 or start < 0 or not start < stop <= count:
        raise ValueError('Invalid source frame selection')
    for cam in ('dcam_high', 'dcam_low'):
        depth = report['datasets']['observations/depth/' + cam]
        if depth['dtype'] != 'uint8' or depth['shape'][0] != count:
            raise ValueError('Unexpected depth encoding/count: inspect units/calibration before conversion')
    output = Path(output)
    if output.exists(): raise ValueError('Output already exists')
    temporary = output.with_name(output.name + '.part')
    if temporary.exists(): raise ValueError('Unfinished output already exists')
    output.parent.mkdir(parents=True, exist_ok=True)
    recording = rr.RecordingStream('selection-aist-fold-big-towel')
    recording.save(str(temporary))
    layout = rrb.Horizontal(rrb.Spatial2DView(name='Overhead cloth folding', origin='/cameras/cam_high'),
                            rrb.Vertical(*[rrb.Spatial2DView(name=name, origin='/cameras/' + cam)
                                           for name, cam in [('Left wrist', 'cam_left_wrist'), ('Right wrist', 'cam_right_wrist')]]),
                            column_shares=[2, 1])
    completed = False
    try:
        recording.send_blueprint(rrb.Blueprint(layout))
        with h5py.File(source, 'r') as f:
            recording.log('/provenance', rr.TextDocument(json.dumps(report, indent=2)), static=True)
            for i in range(start, stop, step):
                recording.set_time('frame_index', sequence=i)
                recording.set_time('nominal_time', duration=np.timedelta64(nominal_time_ns(i, report['timeline']['source_frame_rate']), 'ns'))
                for cam in CAMERAS:
                    payload = jpeg_payload(f['observations/images/' + cam][i])
                    recording.log('/cameras/' + cam + '/rgb', rr.EncodedImage(contents=payload, media_type='image/jpeg'))
                for cam in ('dcam_high', 'dcam_low'):
                    dataset = f['observations/depth/' + cam]
                    recording.log('/uncalibrated_depth_visualization/' + cam, rr.Image(dataset[i]))
                for joint, value in enumerate(f['observations/qpos'][i]):
                    recording.log(f'/joints/measured/{joint}', rr.Scalars(float(value)))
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
                  modifications='encoded RGB zero padding removed; original samples/indices retained; nominal_time is derived playback from declared file rate, never sensor timestamps; no invented 3D')
    write_json(output.with_suffix('.provenance.json'), report)
    return report


def verify_rrd(source, recording, start=0, stop=None, step=1):
    """Compare every converted sample against independent original HDF5 reads.

    Read one Arrow cell at a time: materializing an entire depth chunk as Python
    lists would need gigabytes. RRD log_time is SDK metadata, not a source clock.
    """
    import h5py
    import pyarrow as pa
    from rerun.chunk import RrdReader
    original_sha, recording_sha = digest(source), digest(recording)
    seen = {}
    with h5py.File(source, 'r') as original:
        count = original['observations/qpos'].shape[0]
        declared_rate = float(original.attrs['frame_rate'])
        stop = count if stop is None else stop
        if step < 1 or start < 0 or not start < stop <= count:
            raise ValueError('Invalid source frame selection')
        expected = set(range(start, stop, step))
        paths = {f'/cameras/{c}/rgb' for c in CAMERAS}
        paths |= {f'/uncalibrated_depth_visualization/{c}' for c in ('dcam_high', 'dcam_low')}
        paths |= {f'/joints/measured/{i}' for i in range(14)}
        for chunk in RrdReader(recording).stream():
            batch = chunk.to_record_batch()
            path = batch.schema.metadata[b'rerun:entity_path'].decode()
            if any(name.startswith('DepthImage:') for name in batch.schema.names):
                raise ValueError('Uncalibrated AIST depth was incorrectly emitted as metric depth')
            if path not in paths:
                continue
            indices = batch.column('frame_index')
            playback = batch.column('nominal_time').cast(pa.int64())
            frames = seen.setdefault(path, set())
            if path.startswith('/cameras/'):
                column = batch.column('EncodedImage:blob')
                camera = path.split('/')[2]
            elif path.startswith('/uncalibrated_depth_visualization/'):
                column = batch.column('Image:buffer')
                camera = path.rsplit('/', 1)[1]
            else:
                column = batch.column('Scalars:scalars')
                joint = int(path.rsplit('/', 1)[1])
            for row in range(batch.num_rows):
                index = indices[row].as_py()
                if playback[row].as_py() != nominal_time_ns(index, declared_rate):
                    raise ValueError('Derived nominal playback time differs from declared source formula')
                if index not in expected or index in frames:
                    raise ValueError('Unexpected or duplicated original frame index')
                frames.add(index)
                if path.startswith('/joints/'):
                    actual = column[row].as_py()
                    correct = [float(original['observations/qpos'][index, joint])]
                else:
                    actual = column[row].values[0].values.to_numpy(zero_copy_only=False).tobytes()
                    correct = (jpeg_payload(original['observations/images/' + camera][index])
                               if path.startswith('/cameras/') else original['observations/depth/' + camera][index].tobytes())
                if actual != correct:
                    raise ValueError(f'Original source payload differs: {path} frame {index}')
        if set(seen) != paths or any(frames != expected for frames in seen.values()):
            raise ValueError('Converted recording is missing expected source samples/entities')
    if digest(source) != original_sha or digest(recording) != recording_sha:
        raise ValueError('Input changed during verification')
    return dict(result='passed', source_sha256=original_sha, output_sha256=recording_sha,
                streams={path: len(frames) for path, frames in sorted(seen.items())},
                compared_samples=sum(map(len, seen.values())), selected_indices=dict(start=start, stop_exclusive=stop, step=step),
                fidelity='every encoded JPEG bitstream, uint8 depth visualization and measured joint value matches original source at original frame index',
                depth_metric=False, timeline='frame_index; SDK-generated log_time is conversion metadata only',
                nominal_time=dict(verified=True, declared_rate=declared_rate, sensor_timestamps=False,
                                  formula='floor(frame_index * 1000000000 / declared file frame_rate) nanoseconds'),
                qualification='source-to-RRD fidelity only; application rendering/device qualification not run')


def main():
    p = argparse.ArgumentParser(description=__doc__)
    sub = p.add_subparsers(dest='command', required=True)
    for command in ('catalog', 'acquire'):
        s = sub.add_parser(command)
        s.add_argument('--archive', type=Path, help='Use an offline original ZIP')
        s.add_argument('--url', default=AIST_URL)
        s.add_argument('--output', type=Path, required=True)
    for command in ('inventory', 'convert', 'verify'):
        s = sub.add_parser(command)
        s.add_argument('source', type=Path)
        s.add_argument('--output', type=Path, required=True)
        if command in ('convert', 'verify'):
            s.add_argument('--start', type=int, default=0)
            s.add_argument('--stop', type=int)
            s.add_argument('--step', type=int, default=1)
        if command == 'verify':
            s.add_argument('--rrd', type=Path, required=True)
    a = p.parse_args()
    if a.command in ('catalog', 'acquire'):
        archive = a.archive or HttpRangeFile(a.url, expected_size=AIST_BYTES,
                                            budget=5 * 1024**2 if a.command == 'catalog' else 300 * 1024**2,
                                            block_size=65536 if a.command == 'catalog' else 8 * 1024**2)
        if a.command == 'catalog':
            report = dict(source_url=a.url, archive_bytes=AIST_BYTES, members=member_inventory(archive))
            if isinstance(archive, HttpRangeFile):
                report.update(http_etag=archive.etag, metadata_network_bytes=archive.downloaded,
                              qualification='bounded remote ZIP metadata; episode not acquired')
            write_json(a.output, report)
        else:
            report = extract_episode(archive, a.output)
            report.update(source_url=a.url, archive_bytes=AIST_BYTES)
            if isinstance(archive, HttpRangeFile):
                report.update(http_etag=archive.etag, network_payload_bytes=archive.downloaded,
                              archive_retained=False, extraction='selective HTTP range reads; member CRC verified by zipfile')
            write_json(a.output.with_suffix('.acquisition.json'), report)
    elif a.command == 'inventory':
        report = inventory_episode(a.source)
        write_json(a.output, report)
    elif a.command == 'verify':
        report = verify_rrd(a.source, a.rrd, a.start, a.stop, a.step)
        write_json(a.output, report)
    else:
        report = convert_episode(a.source, a.output, a.start, a.stop, a.step)
    print(json.dumps(report, indent=2))


if __name__ == '__main__':
    main()
