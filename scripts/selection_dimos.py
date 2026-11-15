#!/usr/bin/env python3
"""Selective DimOS acquisition and honest inventory/crop recipes; no robot startup.

Metadata probes are bounded. Fetch is an explicit command, verifies the pinned
LFS object and extracts exactly one SQLite file. Reports are preparation inputs,
never proof of rendering, calibration or rights clearance.
"""
from __future__ import annotations
import argparse
from collections import OrderedDict
from contextlib import closing
import hashlib
import heapq
import importlib.metadata
import importlib.util
import json
import math
from pathlib import Path
import shutil
import sqlite3
import tarfile
import urllib.error
import urllib.request
import urllib.parse

GITHUB = 'https://github.com/dimensionalOS/dimos'
SOURCES = {
    'hongkong': dict(name='go2_hongkong_office.db', sha256='d1bb7de9a090b4053ba1ee4f36d776e439d970cba08ebb489f9311f26946f56c', archive_bytes=772688230, unpacked_limit=3 * 1024**3),
    'mid360': dict(name='go2_mid360_sf_office_outdoors_2026-05-29.db', sha256='a18199b11bd440f74569823eb6a5c553bd538b52001cabf7cc40790ab72a8db0', archive_bytes=1482890829, unpacked_limit=6 * 1024**3),
}


def digest(path):
    with Path(path).open('rb') as f:
        return hashlib.file_digest(f, 'sha256').hexdigest()


def artifact_url(source):
    return f'https://media.githubusercontent.com/media/dimensionalOS/dimos/main/data/.lfs/{source["name"]}.tar.gz'


def resolve_lfs(key, opener=urllib.request.urlopen):
    """Ask the official Git LFS batch API for metadata; never fetch its action.

    Signed URLs and action headers are deliberately never returned or logged.
    A resolvable object is not proof that its payload is readable or verified.
    """
    source = SOURCES[key]
    endpoint = GITHUB + '.git/info/lfs/objects/batch'
    payload = dict(operation='download', transfers=['basic'],
                   objects=[dict(oid=source['sha256'], size=source['archive_bytes'])])
    request = urllib.request.Request(endpoint, data=json.dumps(payload).encode(),
        headers={'Accept': 'application/vnd.git-lfs+json', 'Content-Type': 'application/vnd.git-lfs+json'}, method='POST')
    result = dict(source=key, endpoint=endpoint, oid=source['sha256'], size=source['archive_bytes'],
                  resolvable=False, archive_integrity_verified=False, payload_downloaded=False)
    try:
        with opener(request, timeout=30) as response:
            result['http_status'] = response.status
            raw = response.read(65537)
            if len(raw) > 65536:
                raise ValueError('LFS batch metadata exceeds 64 KiB')
            data = json.loads(raw)
        objects = data.get('objects', [])
        if len(objects) != 1:
            raise ValueError('LFS batch must return exactly one requested object')
        obj = objects[0]
        if obj.get('oid') != source['sha256'] or type(obj.get('size')) is not int or obj['size'] != source['archive_bytes']:
            raise ValueError('LFS returned different object identity or size')
        if 'error' in obj:
            # Server messages may contain signed URLs; retain code only.
            result['object_error_code'] = obj['error'].get('code')
        else:
            action = obj.get('actions', {}).get('download', {})
            url = urllib.parse.urlsplit(action.get('href', ''))
            if url.scheme != 'https' or not url.hostname or url.username or url.password or url.fragment:
                raise ValueError('LFS download action requires an ordinary HTTPS URL')
            result.update(resolvable=True, download_host=url.hostname)
    except urllib.error.HTTPError as error:
        result.update(http_status=error.code, error='Official LFS batch request failed')
        error.close()
    except (OSError, urllib.error.URLError):
        result['error'] = 'Official LFS batch transport failed'
    except (ValueError, TypeError, AttributeError, KeyError):
        result['error'] = 'Official LFS batch metadata failed bounded identity/HTTPS validation'
    return result


def probe(key, opener=urllib.request.urlopen):
    """Read at most 4KiB; 404 is a recorded availability failure, not success."""
    source = SOURCES[key]
    req = urllib.request.Request(artifact_url(source), headers={'Range': 'bytes=0-4095'})
    result = dict(source=key, **source, url=req.full_url, license_evidence=GITHUB + '/blob/main/LICENSE',
                  data_license='repository Apache-2.0; recording-specific scope unverified', archive_integrity_verified=False, rendering='not_run')
    try:
        with opener(req, timeout=30) as r:
            prefix = r.read(4096)
            status = r.status
            valid = status == 206 and r.headers.get('Content-Range', '').startswith('bytes 0-4095/')
            total = r.headers.get('Content-Range', '').rsplit('/', 1)[-1]
            result.update(http_status=status, prefix_bytes=len(prefix), available=valid and total == str(source['archive_bytes']) and prefix.startswith(b'\x1f\x8b'), content_range=r.headers.get('Content-Range'))
    except urllib.error.HTTPError as e:
        result.update(http_status=e.code, available=False, error=str(e))
        e.close()
    except (OSError, urllib.error.URLError) as e:
        result.update(available=False, error=str(e))
    if not result['available']:
        result['official_lfs'] = resolve_lfs(key, opener)
    return result


def extract_archive(archive, destination, source):
    """Accept one regular file, reject links/traversal/oversized archives."""
    destination = Path(destination)
    if destination.exists():
        raise ValueError('Destination exists')
    temporary = destination.with_suffix(destination.suffix + '.part')
    if temporary.exists():
        raise ValueError('Extraction staging exists')
    try:
        with tarfile.open(archive, 'r:gz') as tar:
            member = tar.next()
            if member is None or member.name != source['name'] or not member.isfile() or member.size > source['unpacked_limit']:
                raise ValueError('Archive must contain exactly the bounded expected regular SQLite file')
            with tar.extractfile(member) as reader, temporary.open('xb') as writer:
                shutil.copyfileobj(reader, writer, 1024 * 1024)
            if temporary.stat().st_size != member.size or tar.next() is not None:
                raise ValueError('Unexpected archive members or truncated file')
        with temporary.open('rb') as f:
            if f.read(16) != b'SQLite format 3\0':
                raise ValueError('Artifact is not SQLite')
        temporary.rename(destination)
    finally:
        temporary.unlink(missing_ok=True)


def fetch(key, directory, opener=urllib.request.urlopen):
    source = SOURCES[key]
    directory = Path(directory).resolve()
    directory.mkdir(parents=True, exist_ok=True)
    if shutil.disk_usage(directory).free < 30 * 1024**3 + source['archive_bytes'] + source['unpacked_limit']:
        raise ValueError('Acquisition requires 30 GiB remaining after bounded archive and extraction staging')
    archive = directory / (source['name'] + '.tar.gz')
    destination = directory / source['name']
    if destination.exists():
        raise ValueError('Source already exists; inventory it without re-extracting')
    if archive.exists():
        if archive.stat().st_size != source['archive_bytes'] or digest(archive) != source['sha256']:
            raise ValueError('Existing archive differs from pinned LFS identity')
    else:
        part = archive.with_suffix(archive.suffix + '.part')
        if part.exists():
            raise ValueError('Download staging exists; inspect before retry')
        try:
            with opener(artifact_url(source), timeout=60) as reader, part.open('xb') as writer:
                remaining = source['archive_bytes']
                while remaining:
                    block = reader.read(min(1024 * 1024, remaining))
                    if not block:
                        raise ValueError('Truncated archive')
                    writer.write(block)
                    remaining -= len(block)
                if reader.read(1):
                    raise ValueError('Archive exceeds pinned size')
            if digest(part) != source['sha256']:
                raise ValueError('LFS SHA-256 mismatch')
            part.rename(archive)
        finally:
            part.unlink(missing_ok=True)
    extract_archive(archive, destination, source)
    return dict(source=str(destination), source_sha256=digest(destination), archive_sha256=source['sha256'])


def quote(name):
    return '"' + name.replace('"', '""') + '"'


def inventory(source):
    source = Path(source).resolve()
    for suffix in ('-wal', '-journal'):
        p = Path(str(source) + suffix)
        if p.exists() and p.stat().st_size:
            raise ValueError('Supply a quiescent source snapshot; active sidecar: ' + suffix)
    original_hash = digest(source)
    rows = []
    with closing(sqlite3.connect(source.as_uri() + '?mode=ro&immutable=1', uri=True)) as db:
        for name, config in db.execute('SELECT name, config FROM _streams ORDER BY name'):
            columns = {r[1] for r in db.execute(f'PRAGMA table_info({quote(name)})')}
            if 'ts' not in columns:
                raise ValueError('Stream lacks recorded timestamps: ' + name)
            count, first, last = db.execute(f'SELECT count(*), min(ts), max(ts) FROM {quote(name)}').fetchone()
            if count and (not math.isfinite(first) or not math.isfinite(last)):
                raise ValueError('Nonfinite stream timestamps')
            rows.append(dict(name=name, count=count, first_ts=first, last_ts=last, duration_seconds=None if not count else last-first,
                             pose_columns={'pose_x','pose_y','pose_z','pose_qx','pose_qy','pose_qz','pose_qw'} <= columns,
                             config=json.loads(config)))
    if digest(source) != original_hash:
        raise ValueError('Source changed during inventory')
    return dict(source=str(source), source_sha256=original_hash, source_bytes=source.stat().st_size, streams=rows, rendering='not_run')


def crop_plan(report, seconds=40.0):
    if not math.isfinite(seconds) or seconds <= 0:
        raise ValueError('Clip duration must be finite and positive')
    streams = {s['name']: s for s in report['streams'] if s['count']}
    lidar = next((s for s in ('fastlio_lidar','pointlio_lidar','go2_lidar','lidar') if s in streams), None)
    odom = next((s for s in ('fastlio_odometry','pointlio_odometry','go2_odom','odom') if s in streams), None)
    if not lidar or not odom:
        raise ValueError('No recorded LiDAR/odometry pair; cannot propose spatial crop')
    required = [lidar, odom] + (['color_image'] if 'color_image' in streams else [])
    start = max(streams[s]['first_ts'] for s in required)
    end = min(streams[s]['last_ts'] for s in required)
    if end <= start:
        raise ValueError('Required streams have no common temporal interval')
    duration = min(seconds, end-start)
    # Start in the final 30 percent when possible, preserving time to finish clip.
    clip_start = min(start + (end-start)*0.7, end-duration)
    clip_end = clip_start + duration
    return dict(timeline='recording', start_ts=clip_start, end_ts=clip_end, duration_seconds=duration,
                warmup_start_ts=streams[lidar]['first_ts'], lidar_stream=lidar, odom_stream=odom,
                required_streams=required, selection='late common interval; visual review and continuity checks still required',
                accumulation='recorded world-frame scans at timestamps <= playback cursor; warm up before crop; rebuild prefix on reverse seek',
                camera_calibration='unverified; do not color-project LiDAR or invent pinholes',
                derived_layers=['bounded prior-only accumulated LiDAR map; original instantaneous scans remain distinct'])


class PriorScanAccumulator:
    """Bounded voxel map of original world-frame points; never imports future scans.

    Caller must transform sensor points using recorded poses before adding. No
    registration, camera colorization or interpolation is invented here. Latest
    original point per voxel is retained; oldest voxel is evicted at capacity.
    """
    def __init__(self, voxel_m=0.05, max_points=100000):
        if not math.isfinite(voxel_m) or voxel_m <= 0 or not isinstance(max_points, int) or max_points < 1:
            raise ValueError('Invalid accumulation bounds')
        self.voxel_m, self.max_points = voxel_m, max_points
        self.points = OrderedDict()
        self.last_ts = -math.inf
        self.scans = 0

    def add(self, timestamp, world_points, *, frame, cursor):
        if frame != 'recorded_world' or not math.isfinite(timestamp) or not math.isfinite(cursor) or timestamp > cursor or timestamp < self.last_ts:
            raise ValueError('Requires ordered, recorded world-frame scans no later than cursor')
        # Validate first, so malformed rows do not partially alter the map.
        checked = []
        for point in world_points:
            p = tuple(float(v) for v in point)
            if len(p) != 3 or not all(math.isfinite(v) for v in p):
                raise ValueError('Invalid original 3D point')
            checked.append(p)
            if len(checked) > self.max_points * 10:
                raise ValueError('Scan exceeds bounded input allowance')
        for p in checked:
            key = tuple(math.floor(v/self.voxel_m) for v in p)
            self.points[key] = (timestamp, p)
            self.points.move_to_end(key)
            if len(self.points) > self.max_points:
                self.points.popitem(last=False)
        self.last_ts = timestamp
        self.scans += 1

    def snapshot(self, cursor):
        if not math.isfinite(cursor) or cursor < self.last_ts:
            raise ValueError('Reverse seek requires rebuilding the original scan prefix')
        return [p for ts, p in self.points.values()]


def decode_cloud(message):
    """Decode self-described original FLOAT32 XYZ, honoring stride and endian."""
    import numpy as np
    fields = {f.name: f for f in message.fields}
    if message.height < 1 or message.width < 1 or message.point_step < 12 or message.row_step < message.width * message.point_step or len(message.data) != message.height * message.row_step:
        raise ValueError('Invalid PointCloud2 dimensions or payload length')
    channels = []
    for name in ('x', 'y', 'z'):
        f = fields.get(name)
        if f is None or f.datatype != 7 or f.count != 1 or not 0 <= f.offset <= message.point_step-4:
            raise ValueError('Expected self-described scalar FLOAT32 XYZ')
        channels.append(np.ndarray((message.height, message.width), dtype='>f4' if message.is_bigendian else '<f4', buffer=message.data, offset=f.offset, strides=(message.row_step, message.point_step)))
    return np.stack(channels, axis=-1).reshape(-1, 3).astype(np.float32, copy=False)


def source_rows(db, stream, start, end):
    return db.execute(f'SELECT m.id,m.ts,b.data,m.pose_x,m.pose_y,m.pose_z,m.pose_qx,m.pose_qy,m.pose_qz,m.pose_qw FROM {quote(stream)} m JOIN {quote(stream+"_blob")} b ON b.id=m.id WHERE m.ts>=? AND m.ts<=? ORDER BY m.ts,m.id', (start, end))


def height_turbo(points, height_range=(-0.5, 1.5)):
    """Fixed world-height display colors, independent of cursor/sample bounds.

    Piecewise interpolation of Turbo's published color ramp; display color only,
    never a claim that an RGB camera measured these LiDAR colors.
    """
    import numpy as np
    low, high = height_range
    if not math.isfinite(low+high) or high <= low:
        raise ValueError('Finite increasing height range required')
    stops = np.array([[48,18,59],[69,89,203],[62,155,254],[24,213,204],
                      [70,248,132],[164,252,60],[225,221,55],[254,155,45],
                      [240,91,18],[196,38,3],[122,4,3]], dtype=float)
    t = np.clip((np.asarray(points)[:,2]-low)/(high-low),0,1)*10
    i = np.minimum(t.astype(int),9)
    return np.rint(stops[i]*(1-(t-i)[:,None])+stops[i+1]*(t-i)[:,None]).astype(np.uint8)


def height_grayscale(points, height_range=(-0.5, 1.5)):
    """Fixed display-only dark-to-light source-height ramp for the prior map."""
    import numpy as np
    low, high = height_range
    if not math.isfinite(low+high) or high <= low:
        raise ValueError('Finite increasing height range required')
    level = np.rint(45 + 185*np.clip((np.asarray(points)[:,2]-low)/(high-low), 0, 1)).astype(np.uint8)
    return np.repeat(level[:,None], 3, axis=1)


class FloorCoverage:
    """Conservative source-XY occupancy; never fill a room's convex hull.

    Hong Kong's measured floor returns cluster around source z=-0.10 m.
    Only returns within 0.075 m of that bound plane admit cells. Close at most
    two empty 0.10 m cells between supported cells on a row/column. Original
    unsupported space remains unsupported; there is no dilation or hull fill.
    """
    def __init__(self, points, cell_m=.10, floor_z=-.10, tolerance_m=.075, max_gap_m=.30):
        import numpy as np
        if not all(math.isfinite(v) for v in (cell_m,floor_z,tolerance_m,max_gap_m)) or cell_m<=0 or tolerance_m<0 or not 0<=max_gap_m<=.30:
            raise ValueError('Invalid bounded floor coverage parameters')
        self.cell_m, self.floor_z, self.tolerance_m = cell_m, floor_z, tolerance_m
        points=np.asarray(points,dtype=float).reshape(-1,3)
        points=points[np.isfinite(points).all(axis=1)&(np.abs(points[:,2]-floor_z)<=tolerance_m)]
        original={tuple(map(int,v)) for v in np.floor(points[:,:2]/cell_m).astype(int)}
        self.cells=set(original)
        # Endpoint separation is bounded by 0.30 m, including their cell spans.
        limit=int(math.floor((max_gap_m+1e-9)/cell_m))
        for axis in (0,1):
            groups={}
            for cell in original:groups.setdefault(cell[1-axis],[]).append(cell[axis])
            for fixed,values in groups.items():
                values.sort()
                for a,b in zip(values,values[1:]):
                    if 1<b-a<=limit:
                        for value in range(a+1,b):self.cells.add((value,fixed) if axis==0 else (fixed,value))
        self.report=dict(cell_m=cell_m,source_frame='world XY; Z up',floor_z=floor_z,floor_tolerance_m=tolerance_m,
            max_gap_m=max_gap_m,original_cells=len(original),closed_cells=len(self.cells)-len(original),
            rule='bounded row/column gaps only; no dilation, convex hull or fabricated scans',
            cells_sha256=hashlib.sha256(json.dumps(sorted(self.cells),separators=(',',':')).encode()).hexdigest())

    def supports_segment(self, a, b):
        # Visit every grid crossing and interval midpoint. Fixed-distance
        # sampling could miss a tiny unsupported cell at a diagonal corner.
        crossings={0.,1.}
        for axis in (0,1):
            delta=b[axis]-a[axis]
            if not math.isfinite(delta):return False
            if delta==0:continue
            first=math.floor(min(a[axis],b[axis])/self.cell_m)+1
            last=math.floor(max(a[axis],b[axis])/self.cell_m)
            if last-first>100000:return False
            for edge in range(first,last+1):
                t=(edge*self.cell_m-a[axis])/delta
                if 0<t<1:crossings.add(t)
        crossings=sorted(crossings)
        probes=crossings+[(x+y)/2 for x,y in zip(crossings,crossings[1:])]
        for t in probes:
            cell=tuple(math.floor((a[j]+(b[j]-a[j])*t)/self.cell_m) for j in (0,1))
            if cell not in self.cells:return False
        return True

    def strips(self, motion):
        strips=[];run=[]
        for row in motion:
            point=list(row[1:4])
            if self.supports_segment(point,point):
                if run and not self.supports_segment(run[-1],point):
                    if len(run)>1:strips.append(run)
                    run=[]
                run.append(point)
            else:
                if len(run)>1:strips.append(run)
                run=[]
        if len(run)>1:strips.append(run)
        return strips


def recorded_camera_pose(row):
    """Read the source camera_optical pose stored beside this exact image row."""
    values = list(row[3:10])
    if len(values) != 7 or any(v is None or not math.isfinite(v) for v in values):
        raise ValueError('Original RGB row lacks a finite recorded optical pose')
    if not .99 <= sum(v*v for v in values[3:]) <= 1.01:
        raise ValueError('Original optical quaternion is not normalized')
    return values[:3], values[3:]


def export_excerpt(source, output, *, offset_seconds=449.0, seconds=60.0, voxel_m=0.05, max_map_points=400000):
    """Export real source rows plus a clearly derived prior-only map, without WAL.

    Generated LCM classes suffice; full DimOS/Open3D/Torch are not imported.
    The default HK crop was selected after inspecting original camera frames.
    """
    import numpy as np
    import rerun as rr
    import rerun.blueprint as rrb
    from dimos_lcm.sensor_msgs.PointCloud2 import PointCloud2
    from dimos_lcm.sensor_msgs.Image import Image
    from dimos_lcm.geometry_msgs.PoseStamped import PoseStamped
    if importlib.metadata.version('dimos-lcm') != '0.1.6':
        raise ValueError('Use pinned dimos-lcm==0.1.6 decoder')
    if rr.__version__ != '0.39.0':
        raise ValueError('Use pinned rerun-sdk==0.39.0 for the qualified native RRD format')
    output, source = Path(output).resolve(), Path(source).resolve()
    if output.exists() or source == output:
        raise ValueError('Supply a new RRD output, separate from source')
    report = inventory(source)
    if report['source_sha256'] != 'b5474f0d65a1f4c43275172a9aebc1a19e0f0bce30ee656513ad51fa5ccadb03':
        raise ValueError('Exporter is qualified only for the pinned Hong Kong SQLite source')
    by_name = {r['name']: r for r in report['streams']}
    expected = {'lidar': ('lcm', 'dimos.msgs.sensor_msgs.PointCloud2.PointCloud2'), 'color_image': ('jpeg','dimos.msgs.sensor_msgs.Image.Image'), 'odom': ('lcm','dimos.msgs.geometry_msgs.PoseStamped.PoseStamped')}
    for name, (codec, payload) in expected.items():
        if by_name[name]['config']['codec_id'] != codec or by_name[name]['config']['payload_module'] != payload:
            raise ValueError('Source registry differs from inspected decode contract')
    crop = crop_plan(report, seconds)
    start = by_name['color_image']['first_ts'] + offset_seconds
    end = start + seconds
    if offset_seconds < 0 or seconds <= 0 or not math.isfinite(start+end) or start < max(by_name[n]['first_ts'] for n in expected) or end > min(by_name[n]['last_ts'] for n in expected):
        raise ValueError('Crop must lie inside original common stream interval')
    crop.update(start_ts=start, end_ts=end, duration_seconds=seconds, selection='Explicit late source interval after original-camera visual inspection', offset_from_first_camera_seconds=offset_seconds)
    output.parent.mkdir(parents=True, exist_ok=True)
    map_acc = PriorScanAccumulator(voxel_m, max_map_points)
    evidence, counts, maxima = [], {n: 0 for n in expected}, {n: 0 for n in expected}
    previous_ts, motion = {}, []
    with closing(sqlite3.connect(source.as_uri()+'?mode=ro&immutable=1', uri=True)) as db:
        selected = []
        last_scan = -math.inf
        for row in source_rows(db, 'lidar', by_name['lidar']['first_ts'], start):
            if row[1]-last_scan < 1.0:
                continue
            msg = PointCloud2.lcm_decode(row[2])
            if msg.header.frame_id != 'world':
                raise ValueError('Original cloud is not recorded world-frame data')
            points = decode_cloud(msg)
            if not np.isfinite(points).all():
                raise ValueError('Nonfinite source point requires an explicit policy')
            map_acc.add(row[1], points, frame='recorded_world', cursor=start)
            selected.append(dict(id=row[0], ts=row[1], blob_sha256=hashlib.sha256(row[2]).hexdigest()))
            last_scan = row[1]
        map_points = np.asarray(map_acc.snapshot(start), dtype=np.float32)
        motion = []  # Never accumulate the pre-excerpt trajectory.
        coverage = FloorCoverage(map_points)
        rr.init('rerun-xr-hongkong-authentic-source', recording_id='c93e8c74a54340e9a525285262cec3b1', spawn=False)
        rr.save(str(output))
        def clock(t): rr.set_time('recording', timestamp=np.datetime64(int(round(t*1e9)), 'ns'))
        rr.log('world', rr.ViewCoordinates.RIGHT_HAND_Z_UP, static=True)
        rr.log('world/go2/body_axes', rr.Arrows3D(origins=[[0,0,0]]*3, vectors=[[0.5,0,0],[0,0.3,0],[0,0,0.3]], colors=[[255,100,80],[100,255,150],[100,180,255]], radii=0.025), static=True)
        rr.log('world/go2/authored_wire_box', rr.Boxes3D(half_sizes=[[.35,.16,.14]], centers=[[0,0,0]], colors=[255,210,95], fill_mode='MajorWireframe'), static=True)
        rr.log('world/go2_camera/image', rr.Pinhole(focal_length=[931,931], principal_point=[640,360], resolution=[1280,720], image_plane_distance=1.8), static=True)
        rr.log('motion/speed', rr.SeriesLines(names='Derived speed (m/s)', colors=[255,180,70]), static=True)
        rr.send_blueprint(rrb.Horizontal(rrb.Spatial3DView(name='Hong Kong office • recorded LiDAR + prior map', origin='world'), rrb.Vertical(rrb.Spatial2DView(name='Go2 front camera • original JPEG', origin='world/go2_camera/image'),rrb.TimeSeriesView(name='Motion from recorded odometry', origin='motion')), column_shares=[3,1]))
        clock(start)
        colors = height_grayscale(map_points)
        rr.log('world/prior_map', rr.Points3D(map_points, colors=colors, radii=0.025))
        iterators = []
        for name in expected:
            def rows(name=name):
                for row in source_rows(db, name, start, end):
                    yield row[1], name, row
            iterators.append(rows())
        try:
            for ts, name, row in heapq.merge(*iterators, key=lambda v: (v[0],v[1])):
                clock(ts)
                item = dict(stream=name, row_id=row[0], timestamp_seconds=ts, timestamp_ns=int(round(ts*1e9)), blob_sha256=hashlib.sha256(row[2]).hexdigest())
                if name in previous_ts: maxima[name] = max(maxima[name],ts-previous_ts[name])
                previous_ts[name] = ts
                if name == 'lidar':
                    msg = PointCloud2.lcm_decode(row[2])
                    if msg.header.frame_id != 'world': raise ValueError('Cloud frame changed')
                    points = decode_cloud(msg)
                    rr.log('world/instantaneous_lidar', rr.Points3D(points, colors=height_turbo(points), radii=0.03))
                    item.update(frame_id=msg.header.frame_id, points=len(points), positions_sha256=hashlib.sha256(points.tobytes()).hexdigest())
                elif name == 'color_image':
                    msg = Image.lcm_decode(row[2])
                    if msg.encoding != 'jpeg' or not bytes(msg.data).startswith(b'\xff\xd8'):
                        raise ValueError('Expected original JPEG image envelope')
                    jpeg = bytes(msg.data)
                    if msg.header.frame_id != 'camera_optical':
                        raise ValueError('RGB optical frame differs from inspected source')
                    xyz, xyzw = recorded_camera_pose(row)
                    rr.log('world/go2_camera', rr.Transform3D(translation=xyz, rotation=rr.Quaternion(xyzw=xyzw)))
                    # Display projection: exact optical pose, authored field of view.
                    # No source CameraInfo/intrinsics exist in this SQLite recording.
                    if (msg.width,msg.height) != (1280,720): raise ValueError('Recorded image resolution changed')
                    rr.log('world/go2_camera/image', rr.EncodedImage(contents=jpeg, media_type='image/jpeg'))
                    item.update(camera_pose_translation=xyz, camera_pose_quaternion_xyzw=xyzw)
                    item.update(frame_id=msg.header.frame_id, width=msg.width, height=msg.height, jpeg_sha256=hashlib.sha256(jpeg).hexdigest())
                else:
                    msg = PoseStamped.lcm_decode(row[2])
                    if msg.header.frame_id != 'world': raise ValueError('Odometry frame changed')
                    pos, rot = msg.pose.position, msg.pose.orientation
                    xyz, xyzw = [pos.x,pos.y,pos.z], [rot.x,rot.y,rot.z,rot.w]
                    if not np.allclose(row[3:10], xyz+xyzw, rtol=0, atol=1e-9):
                        raise ValueError('Recorded pose columns differ from original LCM odometry')
                    rr.log('world/go2', rr.Transform3D(translation=xyz, rotation=rr.Quaternion(xyzw=xyzw)))
                    if motion:
                        dt = ts-motion[-1][0]
                        if dt>0: rr.log('motion/speed', rr.Scalars(math.dist(xyz,motion[-1][1:])/dt))
                    motion.append([ts]+xyz)
                    rr.log('world/recorded_trajectory', rr.LineStrips3D(coverage.strips(motion), colors=[255,180,70], radii=0.025))
                    item.update(frame_id=msg.header.frame_id, translation=xyz, quaternion_xyzw=xyzw)
                counts[name] += 1
                evidence.append(item)
            rr.get_global_data_recording().flush()
        finally:
            rr.disconnect()
    if digest(source) != report['source_sha256']:
        raise ValueError('Source changed during conversion')
    report.update(crop=crop, output=str(output), output_bytes=output.stat().st_size, output_sha256=digest(output), exported_counts=counts,
        largest_gap_seconds=maxima, rerun_sdk=rr.__version__, decoder_package='dimos-lcm==0.1.6', decoder_reference_commit='f3bf5943c76a97733e8e6dfbb512256f786f969b',
        prior_map=dict(derived=True, points=len(map_points), voxel_m=voxel_m, max_points=max_map_points, selected_prior_scans=selected, warmup_sampling='first original scan at least one second after previous selected scan', latest_contributing_ts=map_acc.last_ts, emitted_at=start, positions_sha256=hashlib.sha256(map_points.tobytes()).hexdigest(), color='fixed dark-to-light grayscale source-height ramp; z range [-0.5,1.5]m; no RGB projection'),
        trajectory_coverage=coverage.report, trajectory_scope='excerpt-only odometry, raster-supported separate strips',
        authored_robot_proxy=dict(entity='/world/go2/authored_wire_box',half_size_m=[.35,.16,.14],pose='recorded Go2 transform',meaning='authored wire box; not measured robot geometry'),
        row_evidence=evidence, conversion_status='exported; native reference gate and rendered review pending',
        original_source_read='mode=ro&immutable=1; no private database copy', source_specific_calibration='Recorded RGB-row optical poses; source intrinsics absent; authored 931px display focal length, 1.8m image-plane display distance; not calibrated projection',
        camera_display=dict(source_pose='Original RGB-row world pose in camera_optical frame',projection_source='authored display, not measured source calibration',focal_length_px=[931,931],principal_point_px=[640,360],resolution_px=[1280,720],image_plane_distance=1.8,calibrated_registration=False),
        data_rights='repository Apache-2.0; recording-specific scope/imagery redistribution unresolved',
        authored_display=['fixed grayscale prior map, Turbo live scans, recorded optical-pose image plane with authored display intrinsics, orange excerpt-only floor-supported trajectory, authored robot wire-box proxy, robot pose axes, blueprint, derived speed'],
        omitted_source_fields=['color_image_embedded duplicate image stream','original intensity FLOAT32 field not displayed'])
    output.with_suffix('.provenance.json').write_text(json.dumps(report,indent=2)+'\n')
    return {k:v for k,v in report.items() if k not in ('row_evidence','streams','prior_map')}


def verify_excerpt(source, output):
    """Independently read emitted Arrow chunks and compare every source row."""
    import bisect
    import numpy as np
    from rerun.chunk import RrdReader
    from dimos_lcm.sensor_msgs.PointCloud2 import PointCloud2
    from dimos_lcm.sensor_msgs.Image import Image
    from dimos_lcm.geometry_msgs.PoseStamped import PoseStamped
    source, output = Path(source).resolve(), Path(output).resolve()
    receipt = json.loads(output.with_suffix('.provenance.json').read_text())
    if digest(source) != receipt['source_sha256'] or digest(output) != receipt['output_sha256']:
        raise ValueError('Original source or emitted RRD identity changed')
    crop = receipt['crop']
    expected, seen, totals = {}, set(), {}
    paths = {'/world/instantaneous_lidar':'lidar','/world/go2_camera/image':'color_image','/world/go2':'odom'}
    map_verified = False
    proxy_verified = False
    camera_poses_seen = set()
    display_projection_verified = False
    with closing(sqlite3.connect(source.as_uri()+'?mode=ro&immutable=1', uri=True)) as db:
        for stream in paths.values():
            for row in db.execute(f'SELECT id,ts FROM {quote(stream)} WHERE ts>=? AND ts<=? ORDER BY ts', (crop['start_ts'],crop['end_ts'])):
                expected[(stream,int(round(row[1]*1e9)))] = row
        odometry = db.execute('SELECT ts,pose_x,pose_y,pose_z FROM odom WHERE ts>=? AND ts<=? ORDER BY ts', (crop['start_ts'],crop['end_ts'])).fetchall()
        coverage = None
        odom_ts = [r[0] for r in odometry]
        trajectory_rows = 0
        for chunk in RrdReader(output).stream():
            path = chunk.entity_path
            if path not in paths and path not in ('/world/prior_map','/world/recorded_trajectory','/world/go2_camera','/world/go2/authored_wire_box'): continue
            batch = chunk.to_record_batch()
            if path == '/world/go2/authored_wire_box':
                if proxy_verified or batch.num_rows!=1 or 'recording' in batch.schema.names:raise ValueError('Authored robot proxy must be one static definition')
                half=np.asarray(batch.column('Boxes3D:half_sizes')[0].as_py(),dtype=np.float32)
                center=np.asarray(batch.column('Boxes3D:centers')[0].as_py(),dtype=np.float32)
                if not np.array_equal(half,np.asarray([[.35,.16,.14]],dtype=np.float32)) or not np.array_equal(center,[[0,0,0]]) or batch.column('Boxes3D:fill_mode')[0].as_py()!=[1]:raise ValueError('Authored robot wire-box differs from declared proxy')
                proxy_verified=True
                continue
            if path == '/world/go2_camera/image' and 'EncodedImage:blob' not in batch.schema.names:
                if 'Pinhole:image_from_camera' not in batch.schema.names: continue
                if display_projection_verified or batch.num_rows != 1:
                    raise ValueError('Authored camera display projection must be a single static definition')
                projection = batch.column('Pinhole:image_from_camera')[0].as_py()[0]
                resolution = batch.column('Pinhole:resolution')[0].as_py()[0]
                distance = batch.column('Pinhole:image_plane_distance')[0].as_py()[0]
                contract = receipt.get('camera_display',{})
                if projection != [931.,0.,0.,0.,931.,0.,640.,360.,1.] or resolution != [1280.,720.] or abs(distance-1.8)>1e-6 or contract.get('calibrated_registration') is not False or contract.get('image_plane_distance') != 1.8:
                    raise ValueError('Authored display projection differs from its declared display-only contract')
                display_projection_verified = True
                continue
            times = batch.column('recording').cast('int64').to_pylist()
            for i, ns in enumerate(times):
                if path == '/world/go2_camera':
                    rowid, _ = expected[('color_image',ns)]
                    values = db.execute('SELECT pose_x,pose_y,pose_z,pose_qx,pose_qy,pose_qz,pose_qw FROM color_image WHERE id=?',(rowid,)).fetchone()
                    translation = np.asarray(batch.column('Transform3D:translation')[i].as_py()[0],dtype=np.float32)
                    quaternion = np.asarray(batch.column('Transform3D:quaternion')[i].as_py()[0],dtype=np.float32)
                    if ns in camera_poses_seen or not np.array_equal(translation,np.asarray(values[:3],dtype=np.float32)) or not np.array_equal(quaternion,np.asarray(values[3:],dtype=np.float32)):
                        raise ValueError('Emitted optical pose differs from its exact original RGB row')
                    camera_poses_seen.add(ns)
                    continue
                if path == '/world/prior_map':
                    points = np.asarray(batch.column('Points3D:positions')[i].as_py(),dtype=np.float32)
                    if map_verified or ns != int(round(crop['start_ts']*1e9)) or hashlib.sha256(points.tobytes()).hexdigest() != receipt['prior_map']['positions_sha256']:
                        raise ValueError('Prior map differs from provenance or has unexpected sample time')
                    if any(r['ts'] > crop['start_ts'] for r in receipt['prior_map']['selected_prior_scans']):
                        raise ValueError('Future source scan contributed to map')
                    for r in receipt['prior_map']['selected_prior_scans']:
                        row = db.execute('SELECT m.ts,b.data FROM lidar m JOIN lidar_blob b ON b.id=m.id WHERE m.id=?',(r['id'],)).fetchone()
                        if row is None or row[0] != r['ts'] or hashlib.sha256(row[1]).hexdigest() != r['blob_sha256']:
                            raise ValueError('Prior map contributor differs from original source')
                    coverage = FloorCoverage(points)
                    if coverage.report != receipt['trajectory_coverage']:raise ValueError('Floor coverage differs from bound source map')
                    colors=np.asarray(batch.column('Points3D:colors')[i].as_py(),dtype=np.uint32)
                    expected_colors=height_grayscale(points).astype(np.uint32)
                    packed=(expected_colors[:,0]<<24)|(expected_colors[:,1]<<16)|(expected_colors[:,2]<<8)|255
                    if not np.array_equal(colors,packed):raise ValueError('Prior map is not the fixed grayscale ramp')
                    map_verified = True
                    continue
                if path == '/world/recorded_trajectory':
                    row = expected.get(('odom',ns))
                    if row is None: raise ValueError('Trajectory sample has no recorded odometry timestamp')
                    stop = bisect.bisect_right(odom_ts,row[1])
                    if coverage is None:raise ValueError('Trajectory precedes its prior-map coverage')
                    actual = batch.column('LineStrips3D:strips')[i].as_py()
                    wanted=coverage.strips(odometry[:stop])
                    if len(actual)!=len(wanted) or any(not np.array_equal(np.asarray(a,dtype=np.float32),np.asarray(b,dtype=np.float32)) for a,b in zip(actual,wanted)):raise ValueError('Trajectory differs from excerpt-only floor-supported odometry')
                    trajectory_rows += 1
                    continue
                stream = paths[path]
                key = (stream,ns)
                if key in seen or key not in expected: raise ValueError('Duplicate or invented emitted source timestamp')
                rowid, ts = expected[key]
                blob = db.execute(f'SELECT data FROM {quote(stream+"_blob")} WHERE id=?',(rowid,)).fetchone()[0]
                if stream == 'lidar':
                    msg = PointCloud2.lcm_decode(blob)
                    # Independent qualified-layout reference, separate from decode_cloud.
                    fields = [(f.name,f.offset,f.datatype,f.count) for f in msg.fields]
                    if msg.is_bigendian or msg.height != 1 or msg.point_step != 16 or fields != [('x',0,7,1),('y',4,7,1),('z',8,7,1),('intensity',12,7,1)]:
                        raise ValueError('Source cloud no longer has independently inspected XYZI layout')
                    original = np.frombuffer(msg.data,dtype='<f4').reshape(-1,4)[:,:3]
                    emitted = np.asarray(batch.column('Points3D:positions')[i].as_py(),dtype=np.float32)
                    if not np.array_equal(original,emitted): raise ValueError('Emitted XYZ differs from original source bytes')
                elif stream == 'color_image':
                    original = bytes(Image.lcm_decode(blob).data)
                    emitted = bytes(batch.column('EncodedImage:blob')[i].as_py()[0])
                    if emitted != original: raise ValueError('JPEG changed during export')
                else:
                    msg = PoseStamped.lcm_decode(blob)
                    xyz = np.array([msg.pose.position.x,msg.pose.position.y,msg.pose.position.z],dtype=np.float32)
                    xyzw = np.array([msg.pose.orientation.x,msg.pose.orientation.y,msg.pose.orientation.z,msg.pose.orientation.w],dtype=np.float32)
                    if not np.array_equal(xyz,np.asarray(batch.column('Transform3D:translation')[i].as_py()[0],dtype=np.float32)) or not np.array_equal(xyzw,np.asarray(batch.column('Transform3D:quaternion')[i].as_py()[0],dtype=np.float32)):
                        raise ValueError('Emitted transform differs from source float32 representation')
                seen.add(key)
                totals[stream] = totals.get(stream,0)+1
    if seen != set(expected) or not map_verified or trajectory_rows != totals.get('odom') or len(camera_poses_seen) != totals.get('color_image') or not display_projection_verified or not proxy_verified:
        raise ValueError('Missing source samples, trajectory samples or map context')
    return dict(result='passed',source_sha256=receipt['source_sha256'],rrd_sha256=receipt['output_sha256'],verified_counts=totals,
        verified_trajectory_rows=trajectory_rows,authored_wire_box_verified=True,trajectory_excerpt_only=True,trajectory_floor_coverage_verified=True,prior_map_grayscale_verified=True,all_source_timestamps_exact=True,all_original_xyz_exact=True,all_original_jpeg_bytes_exact=True,
        all_pose_components_float32_exact=True,all_rgb_optical_poses_float32_exact=True,authored_display_projection_verified=True,camera_registration_calibrated=False,verified_rgb_pose_rows=len(camera_poses_seen),prior_map_hash_and_original_contributors_verified=True,trajectory_has_no_future_rows=True,
        rendering='not_run',native_preparation='separate gate',data_rights='recording-specific scope unresolved')


def recipe(source, seconds=60):
    report = inventory(source)
    report['crop'] = crop_plan(report, seconds)
    missing = [name for name in ('dimos_lcm', 'numpy', 'rerun') if importlib.util.find_spec(name) is None]
    report.update(missing_dependencies=missing, ready_for_conversion=not missing,
                  conversion_status='not_run', mature_map_status='integrated prior-only world-frame accumulator in export subcommand',
                  converter=['<minimal decoder Python>', 'scripts/selection_dimos.py', 'export', str(Path(source).resolve()), '--rrd', '<external-datasets>/selection-seven/dimos/hongkong-late60-final.rrd', '--seconds', str(seconds), '--offset-seconds', '449', '--voxel-m', '0.05', '--max-map-points', '400000'],
                  limitations=['export command admits only pinned Hong Kong source identity', 'no fabricated map/costmap/cmd_vel', 'source-specific decoding and frame registration require inspection', 'recording-specific redistribution grant unresolved'])
    return report


def main():
    p = argparse.ArgumentParser(description=__doc__)
    sub = p.add_subparsers(dest='command', required=True)
    q = sub.add_parser('probe'); q.add_argument('source', choices=SOURCES)
    q = sub.add_parser('resolve-lfs'); q.add_argument('source', choices=SOURCES)
    q = sub.add_parser('fetch'); q.add_argument('source', choices=SOURCES); q.add_argument('--directory', type=Path, required=True)
    q = sub.add_parser('inventory'); q.add_argument('source', type=Path)
    q = sub.add_parser('export'); q.add_argument('source', type=Path); q.add_argument('--rrd', type=Path, required=True); q.add_argument('--offset-seconds', type=float, default=449.0); q.add_argument('--seconds', type=float, default=60.0); q.add_argument('--voxel-m', type=float, default=0.05); q.add_argument('--max-map-points', type=int, default=400000)
    q = sub.add_parser('verify-export'); q.add_argument('source', type=Path); q.add_argument('--rrd', type=Path, required=True)
    q = sub.add_parser('recipe'); q.add_argument('source', type=Path); q.add_argument('--seconds', type=float, default=60)
    p.add_argument('--output', type=Path)
    a = p.parse_args()
    if a.output and a.command in ('inventory', 'recipe', 'export', 'verify-export') and a.output.resolve() == a.source.resolve():
        p.error('Report output must not overwrite the source recording')
    if a.output and a.command in ('export', 'verify-export') and a.output.resolve() == a.rrd.resolve():
        p.error('Report output must not overwrite the RRD recording')
    if a.command == 'probe': result = probe(a.source)
    elif a.command == 'resolve-lfs': result = resolve_lfs(a.source)
    elif a.command == 'fetch': result = fetch(a.source, a.directory)
    elif a.command == 'inventory': result = inventory(a.source)
    elif a.command == 'export': result = export_excerpt(a.source, a.rrd, offset_seconds=a.offset_seconds, seconds=a.seconds, voxel_m=a.voxel_m, max_map_points=a.max_map_points)
    elif a.command == 'verify-export': result = verify_excerpt(a.source,a.rrd)
    else: result = recipe(a.source, a.seconds)
    rendered = json.dumps(result, indent=2) + '\n'
    if a.output:
        a.output.parent.mkdir(parents=True, exist_ok=True)
        a.output.write_text(rendered)
    print(rendered, end='')


if __name__ == '__main__':
    main()
