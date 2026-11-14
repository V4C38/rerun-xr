#!/usr/bin/env python3
"""Inventory the existing MASt3R RRD and emit a blocked, reproducible review recipe.

Only explicit --download acquires the pinned RRD for local review. This tool
never runs inference, grants redistribution rights, or admits a bundled example.
"""
from __future__ import annotations

import argparse
import hashlib
import json
from pathlib import Path
import re
import shutil
import subprocess
import urllib.request

REPOSITORY = 'pablovela5620/rrd-examples'
FILENAME = 'mast3r-slam.rrd'
EXPECTED_BYTES = 200903380
DEFAULT_OUTPUT = Path('/Volumes/M2_EXT_1/Development/Builds/selection-seven/vision/mast3r')
UPSTREAM = 'https://github.com/rerun-io/examples-monorepo/tree/main/packages/mast3r-slam'


def fetch_json(url, opener=urllib.request.urlopen):
    with opener(url, timeout=30) as response:
        data = response.read(1024 * 1024 + 1)
    if len(data) > 1024 * 1024:
        raise ValueError('Metadata exceeds 1 MiB limit')
    return json.loads(data)


def inspect_cli(source, rerun):
    results = {}
    successful = True
    for operation in ('stats', 'print'):
        result = subprocess.run([str(rerun), 'rrd', operation, str(source)], capture_output=True, text=True, timeout=180)
        if len(result.stdout) > 8 * 1024 * 1024:
            raise ValueError('Unexpectedly large metadata output')
        valid = result.returncode == 0 and 'ERROR' not in result.stderr
        if operation == 'stats':
            match = re.search(r'num_chunks\s*=\s*([0-9]+)', result.stdout)
            valid = valid and bool(match and int(match[1]) > 0)
        else:
            valid = valid and 'Chunk(' in result.stdout
        successful = successful and valid
        results[operation] = dict(exit_code=result.returncode, stdout=result.stdout, stderr=result.stderr, valid=valid)
    return dict(successful=successful, commands=results)


def inventory(source=None, rerun=None, fetch=fetch_json):
    metadata = fetch(f'https://huggingface.co/api/datasets/{REPOSITORY}')
    revision = metadata['sha']
    if len(revision) != 40 or any(c not in '0123456789abcdef' for c in revision):
        raise ValueError('Invalid source revision')
    tree = fetch(f'https://huggingface.co/api/datasets/{REPOSITORY}/tree/{revision}?limit=1000')
    entry = next(item for item in tree if item['path'] == FILENAME and item['type'] == 'file')
    if entry['size'] != EXPECTED_BYTES:
        raise ValueError('Expected recording size changed; review upstream provenance')
    digest = entry.get('lfs', {}).get('oid')
    if not digest or len(digest) != 64 or any(c not in '0123456789abcdef' for c in digest):
        raise ValueError('Source lacks a SHA-256 LFS identity')
    report = dict(schema=1, candidate='mast3r-slam', repository=REPOSITORY, source_revision=revision,
                  source_url=f'https://huggingface.co/datasets/{REPOSITORY}/resolve/{revision}/{FILENAME}',
                  source_bytes=EXPECTED_BYTES, source_sha256=digest,
                  upstream=UPSTREAM, source_format='RRD', sensors='Monocular RGB; model-derived depth/geometry and camera trajectory',
                  license_status='unresolved', redistribution_blocked=True,
                  blocker='The RRD collection has no established recording-specific redistribution grant. Upstream code/model licenses do not establish rights to the source video or this exported recording.',
                  action='Local review only; exclude from default bundled catalogue until recording-specific rights are documented.',
                  recipe=['Acquire the pinned RRD only after checking external free space; keep one original copy.',
                          'Verify its SHA-256 against source_sha256, then run this script with --source and --rerun.',
                          'Inspect source timelines, RGB, camera trajectory and model-derived geometry; select a visually useful crop.',
                          'Resolve source-video, output-recording and applicable model terms. Preserve their exact revisions and grants.',
                          'After rights resolution, use the normal preparer source-reference and render gates; never relabel derived depth as RGB-D sensor measurement.'],
                  full_source_downloaded=False, source_verified=False, status='metadata_only_rights_blocked', physical_headset=False)
    if source is not None:
        source = Path(source)
        if source.stat().st_size != EXPECTED_BYTES:
            raise ValueError('Local RRD size differs from pinned source')
        with source.open('rb') as stream:
            actual = hashlib.file_digest(stream, 'sha256').hexdigest()
        if actual != digest:
            raise ValueError('Local RRD SHA-256 differs from pinned source')
        with source.open('rb') as stream:
            header = stream.read(12)
        if not header.startswith(b'RRF2'):
            raise ValueError('Expected Rerun recording header')
        report.update(source_verified=True, local_source=str(source.resolve()), header_hex=header.hex(),
                      writer_version=list(header[4:7]), status='source_verified_rights_blocked')
        if rerun:
            inspection = inspect_cli(source, rerun)
            report['rrd_inspection'] = inspection['commands']
            report['inspection_successful'] = inspection['successful']
            if not inspection['successful']:
                report['status'] = 'source_verified_rights_and_decode_blocked'
    return report


def acquire(report, path, opener=urllib.request.urlopen):
    """An explicit local-review download retains the redistribution blocker."""
    path = Path(path)
    parent = path.resolve().parent
    while not parent.exists():
        parent = parent.parent
    if shutil.disk_usage(parent).free - report['source_bytes'] < 30*1024**3:
        raise ValueError('MASt3R source would breach the 30 GiB free-space floor')
    if path.exists():
        raise ValueError('Preserve existing recording; inspect it with --source')
    path.parent.mkdir(parents=True, exist_ok=True)
    temporary = path.with_name(path.name+'.part')
    if temporary.exists():
        raise ValueError('Preserve existing partial recording; choose an unused destination')
    digest, count = hashlib.sha256(), 0
    try:
        with opener(report['source_url'], timeout=60) as response, temporary.open('xb') as target:
            while True:
                chunk = response.read(min(1024*1024, report['source_bytes']-count+1))
                if not chunk:
                    break
                count += len(chunk)
                if count > report['source_bytes']:
                    raise ValueError('Oversized source response')
                digest.update(chunk)
                target.write(chunk)
        if count != report['source_bytes'] or digest.hexdigest() != report['source_sha256']:
            raise ValueError('Downloaded source size or SHA-256 mismatch')
        with temporary.open('rb') as source:
            if source.read(4) != b'RRF2':
                raise ValueError('Downloaded source is not an RRD')
        temporary.replace(path)
    finally:
        temporary.unlink(missing_ok=True)
    return path


def migrate_source(report, source, destination, legacy_rerun, current_rerun):
    """Upgrade a derivative's codec and StoreInfo with 0.23.4; never the original.

    Merge alone leaves store_version=0.22.1 and current readers still reject it.
    `migrate` then normalizes Sorbet metadata and preserves start_time as a
    RecordingProperties row. The full upstream comparison ignores log_time.
    """
    source, destination = Path(source), Path(destination)
    backup = destination.with_suffix('.backup.rrd')
    temporary = destination.with_suffix('.part')
    if source.resolve() == destination.resolve() or any(p.exists() for p in (destination, backup, temporary)):
        raise ValueError('Migration requires unused derivative and backup paths')
    if not report.get('source_verified'):
        raise ValueError('Verify original source before migration')
    parent = destination.resolve().parent
    while not parent.exists():
        parent = parent.parent
    if shutil.disk_usage(parent).free - 3*report['source_bytes'] < 30*1024**3:
        raise ValueError('Legacy migration would breach the 30 GiB free-space floor')
    destination.parent.mkdir(parents=True, exist_ok=True)
    commands = []
    def run(arguments):
        result = subprocess.run([str(legacy_rerun), 'rrd', *arguments], capture_output=True, text=True, timeout=180)
        commands.append(dict(arguments=arguments, exit_code=result.returncode, stdout=result.stdout, stderr=result.stderr))
        if result.returncode or 'ERROR' in result.stderr:
            raise ValueError('Legacy RRD command failed; original preserved')
    run(['merge', '-o', str(temporary), str(source)])
    temporary.replace(destination)
    run(['migrate', str(destination)])
    run(['compare', str(source), str(destination)])
    inspection = inspect_cli(destination, current_rerun)
    if not inspection['successful']:
        raise ValueError('Migrated recording still fails current-reader inspection')
    def digest(path):
        with Path(path).open('rb') as stream:
            return hashlib.file_digest(stream, 'sha256').hexdigest()
    if digest(source) != report['source_sha256']:
        raise ValueError('Original source changed during migration')
    return dict(schema=1, source_sha256=report['source_sha256'], output=str(destination.resolve()),
                output_sha256=digest(destination), output_bytes=destination.stat().st_size,
                legacy_tool_sha256=digest(legacy_rerun), current_tool_sha256=digest(current_rerun),
                commands=commands, inspection=inspection, current_reader_decoded=True,
                comparison='Full upstream semantic comparison passed for all component rows and non-log_time timelines; log_time is excluded by the upstream comparer.',
                original_preserved=True, rights_blocked=True, status='local_review_codec_qualified_rights_blocked')


def index_source(source, destination, rerun):
    """Write a current indexed derivative, retaining all semantic source values."""
    source, destination = Path(source), Path(destination)
    temporary = destination.with_name(destination.name+'.part')
    if source.resolve() == destination.resolve() or destination.exists() or temporary.exists():
        raise ValueError('Indexing requires an unused derivative path')
    parent = destination.resolve().parent
    while not parent.exists():
        parent = parent.parent
    if shutil.disk_usage(parent).free - 2*source.stat().st_size < 30*1024**3:
        raise ValueError('Indexed derivative would breach the 30 GiB floor')
    destination.parent.mkdir(parents=True,exist_ok=True)
    results = {}
    for operation,arguments in [('merge',['merge','-o',str(temporary),str(source)]),('stats',['stats',str(temporary)]),('compare',['compare',str(source),str(temporary)])]:
        result = subprocess.run([str(rerun),'rrd',*arguments],capture_output=True,text=True,timeout=180)
        results[operation] = dict(exit_code=result.returncode,stdout=result.stdout,stderr=result.stderr)
        if result.returncode or 'ERROR' in result.stderr:
            raise ValueError('Indexed-source command failed; original retained')
    match = re.search(r'num_chunk_indexes\s*=\s*([0-9]+)',results['stats']['stdout'])
    if not match or int(match[1]) < 1:
        raise ValueError('Current derivative still lacks a chunk index')
    temporary.replace(destination)
    def digest(path):
        with Path(path).open('rb') as stream:
            return hashlib.file_digest(stream,'sha256').hexdigest()
    return dict(schema=1,source=str(source.resolve()),source_sha256=digest(source),
                output=str(destination.resolve()),output_sha256=digest(destination),output_bytes=destination.stat().st_size,
                tool_sha256=digest(rerun),results=results,rights_blocked=True,
                comparison='Upstream semantic comparison passed; its log_time exclusion remains explicit.',
                status='indexed_source_qualified_for_local_review_only')


def preview_recording(source, legacy_sdk, output):
    """Read a bounded legacy preview subset in a fresh process, without inference.

    Use the already migrated/verified subset, not the full reconstruction archive.
    The full source has many large dense keyframes; this limits host RAM use.
    """
    import sys
    import io
    import numpy as np
    from PIL import Image, ImageDraw
    if 'rerun' in sys.modules or 'rerun_bindings' in sys.modules:
        raise ValueError('Run legacy preview in a fresh process; never mix SDK bindings')
    source, legacy_sdk, output = Path(source), Path(legacy_sdk), Path(output)
    if source.stat().st_size > 80*1024**2:
        raise ValueError('Preview requires a bounded camera/keyframe subset, at most 80 MiB')
    sys.path[:0] = [str(legacy_sdk), str(legacy_sdk/'rerun_sdk')]
    import rerun as rr
    import rerun.dataframe as dataframe
    if rr.__version__ != '0.23.4':
        raise ValueError('The inspected legacy preview adapter requires SDK0.23.4')
    recording = dataframe.load_recording(str(source))
    if recording.recording_id() != 'f452245a-39ce-4ac6-ba44-c81c2305eda4':
        raise ValueError('Preview subset has an unexpected original recording identity')
    output.mkdir(parents=True, exist_ok=True)
    entity = '/world/current_camera/pinhole/image'
    view = recording.view(index='frame', contents={entity:['Blob','MediaType']}).filter_is_not_null(entity+':Blob')
    frames = view.select('frame').read_all().column('frame').to_pylist()
    if not frames:
        raise ValueError('No source RGB frames in preview subset')
    selected = [frames[0], frames[len(frames)//2], frames[-1]]
    images = view.using_index_values(selected).fill_latest_at().select().read_all()
    sheet = Image.new('RGB', (1920,390), '#111824')
    draw, witnesses = ImageDraw.Draw(sheet), []
    for index,row in enumerate(images.to_pylist()):
        encoded = bytes(row[entity+':Blob'][0])
        with Image.open(io.BytesIO(encoded)) as image:
            resolution = list(image.size)
            sheet.paste(image.resize((640,360)), (index*640,30))
        draw.text((index*640+8,8), f'Original MASt3R camera frame {row["frame"]}', fill='white')
        witnesses.append(dict(frame=row['frame'], encoded_image_sha256=hashlib.sha256(encoded).hexdigest(),
                              source_resolution=resolution, log_time_ns=int(row['log_time'].value)))
    sheet.save(output/'source-contact-sheet.jpg', quality=92)
    poses = recording.view(index='frame', contents={'/world/current_camera':['Translation3D','TransformMat3x3']}).using_index_values(selected).fill_latest_at().select().read_all()
    pose_rows = [{key:(int(value.value) if key=='log_time' and value is not None else value) for key,value in row.items()} for row in poses.to_pylist()]
    point_entity = '/world/keyframes/keyframe-0/pointcloud'
    table = recording.view(index='frame', contents={point_entity:['Position3D']}).select().read_all()
    array = np.asarray(table.column(point_entity+':Position3D')[0].as_py(), dtype='<f4')
    with source.open('rb') as stream:
        source_hash = hashlib.file_digest(stream,'sha256').hexdigest()
    report = dict(schema=1, source_kind='Recorded model-derived monocular reconstruction, not measured RGB-D; no new inference',
                  source_recording=recording.recording_id(), preview_subset_sha256=source_hash,
                  image_frames=len(frames), frame_bounds=[frames[0],frames[-1]], source_duration_seconds=None,
                  duration_reason='Only frame/log_tick/log_time timelines verified; video FPS not assumed.',
                  samples=witnesses, camera_pose_samples=pose_rows, keyframe0_points=len(array),
                  keyframe0_positions_f32_sha256=hashlib.sha256(array.tobytes()).hexdigest(),
                  keyframe0_position_samples=[array[i].tolist() for i in [0,len(array)//2,len(array)-1]],
                  rights_blocked=True, status='local_source_preview_only', physical_headset=False)
    (output/'source-preview.json').write_text(json.dumps(report,indent=2)+'\n')
    return report


def native_profile(template, inspection, frame_bounds, start, end, max_points=500000):
    """Select actual inferred view paths; max_points is a shared scene budget."""
    if not inspection['successful'] or not frame_bounds[0] <= start < end <= frame_bounds[1]:
        raise ValueError('Decoded source and an in-range recorded frame interval required')
    if not 1 <= max_points <= 750000:
        raise ValueError('Point budget must fit the shared 750k runtime cap')
    images = sorted(set(re.findall(r' - (/.+?) - [^\n]*EncodedImage:blob', inspection['commands']['print']['stdout'])))
    targets = ['/world/current_camera/pinhole/image', '/world/last_keyframe']
    if any(path not in images for path in targets):
        raise ValueError('Expected current and recorded reference camera paths absent')
    profile = json.loads(json.dumps(template))
    profile['name'] = f'pico-mast3r-recorded-frames-{start}-{end}'
    profile['rates'].update(points=10, images=10, transforms=10)
    profile['budgets'].update(max_points=max_points, max_image_px=512*288, max_texture_px=1024*1024)
    profile['selected_views'] = [0] + [images.index(path)+1 for path in targets]
    return profile, dict(frame_bounds=frame_bounds, selected_frame_range=[start,end],
                         frame_rate_assumed=False, metric_scale_assumed=False,
                         render_reduction='Shared global point density quota and source image pixel cap; full source RRD preserved.',
                         global_point_budget=max_points,
                         selected_view_paths=dict(zip(profile['selected_views'], ['/']+targets)),
                         reference_keyframe_label='Recorded reference keyframe; no latest-index claim',
                         rights_blocked=True)


def native_entity_selection(paths, keyframes, include_edges=False):
    if not keyframes or any(not 0 <= value < 96 for value in keyframes):
        raise ValueError('Original keyframe IDs required')
    wanted = {'/world','/world/current_camera','/world/current_camera/pinhole',
              '/world/current_camera/pinhole/image','/world/last_keyframe','/world/path'}
    if include_edges:
        wanted.add('/world/edges')
    for number in set(keyframes):
        wanted.update([f'/world/keyframes/keyframe-{number}',f'/world/keyframes/keyframe-{number}/pointcloud'])
    if wanted-set(paths):
        raise ValueError('Required original source entities absent')
    return sorted(wanted), sorted(set(paths)-wanted)


def filter_native_source(source, destination, rerun, keyframes, include_edges=False):
    """Copy complete original rows of selected entities, without temporal filtering.

    Unused keyframe ancestors otherwise consume transform-graph working memory
    even when their point clouds are hidden by the authored blueprint. The full
    original recording stays separate and unchanged; this is a declared preview.
    """
    source,destination = Path(source),Path(destination)
    temporary = destination.with_suffix('.filter.rrd')
    if source.resolve()==destination.resolve() or destination.exists() or temporary.exists():
        raise ValueError('Filtering requires unused derivative paths')
    if shutil.disk_usage(destination.resolve().parent).free-2*source.stat().st_size<30*1024**3:
        raise ValueError('Filtered source would breach30GiB floor')
    inspection=inspect_cli(source,rerun)
    if not inspection['successful']:
        raise ValueError('Decoded indexed source required')
    paths=set(re.findall(r' - (/.+?) - data columns:',inspection['commands']['print']['stdout']))
    kept,dropped=native_entity_selection(paths,keyframes,include_edges)
    arguments=[str(rerun),'rrd','filter']
    for path in dropped: arguments+=['--drop-entity',path]
    arguments+=['-o',str(temporary),str(source)]
    result=subprocess.run(arguments,capture_output=True,text=True,timeout=180)
    if result.returncode or 'ERROR' in result.stderr:
        raise ValueError('Entity filter failed; source preserved')
    filtered=inspect_cli(temporary,rerun)
    actual=set(re.findall(r' - (/.+?) - data columns:',filtered['commands']['print']['stdout']))
    if not filtered['successful'] or actual!=set(kept):
        raise ValueError('Entity filtering retained unexpected source paths')
    indexed=index_source(temporary,destination,rerun)
    report=dict(schema=1,source=str(source.resolve()),source_sha256=indexed['source_sha256'],
                output=str(destination.resolve()),output_sha256=indexed['output_sha256'],output_bytes=indexed['output_bytes'],
                source_full_preserved=True,kept_entities=kept,dropped_entities=dropped,selected_keyframes=sorted(set(keyframes)),
                timeline_filtering=False,new_inference=False,geometry_policy='Original rows for explicitly selected entities; all their original timeline values retained. Full source recording retained separately.',
                filter_command=arguments,filter_stderr=result.stderr,indexed=indexed,rights_blocked=True)
    with source.open('rb') as stream:report['source_sha256']=hashlib.file_digest(stream,'sha256').hexdigest()
    destination.with_suffix('.filter-provenance.json').write_text(json.dumps(report,indent=2)+'\n')
    return report


def author_bounded_layout(source, destination, keyframes, include_edges=False):
    """Append only an authored blueprint; the full indexed source is a byte prefix.

    The source's 96 overlapping dense clouds exceed the 1 GiB canonical extraction
    allowance before delivery decimation. A declared visible-keyframe subset
    reduces extraction working memory while retaining every original source row.
    """
    import rerun as rr
    import rerun.blueprint as rrb
    source,destination = Path(source),Path(destination)
    layout = destination.with_suffix('.layout.rrd')
    if destination.exists() or layout.exists() or not keyframes or any(not 0 <= value < 96 for value in keyframes):
        raise ValueError('Unused layout/composite paths and original keyframe IDs required')
    parent=destination.resolve().parent
    while not parent.exists():parent=parent.parent
    if shutil.disk_usage(parent).free-source.stat().st_size<30*1024**3:
        raise ValueError('Authored layout source would breach30GiB floor')
    destination.parent.mkdir(parents=True,exist_ok=True)
    paths=[f'/world/keyframes/keyframe-{number}/pointcloud' for number in sorted(set(keyframes))]
    contents=paths+['/world/current_camera/**','/world/path']+(['/world/edges'] if include_edges else [])
    recording=rr.RecordingStream('mast3r_slam_inference',recording_id='f452245a-39ce-4ac6-ba44-c81c2305eda4',send_properties=False)
    try:
        recording.save(str(layout))
        recording.send_blueprint(rrb.Horizontal(
            rrb.Spatial3DView(name='Recorded reconstruction — selected keyframes',origin='/world',contents=contents),
            rrb.Vertical(rrb.Spatial2DView(name='Current camera',origin='/world/current_camera/pinhole/image'),
                         rrb.Spatial2DView(name='Recorded reference keyframe',origin='/world/last_keyframe')),column_shares=[3,1]))
        recording.flush()
    finally:
        recording.disconnect()
    original_hash=hashlib.sha256()
    with destination.open('xb') as target:
        for path in [source,layout]:
            with path.open('rb') as stream:
                while chunk:=stream.read(1024*1024):
                    if path==source:original_hash.update(chunk)
                    target.write(chunk)
    with destination.open('rb') as stream:
        composite_hash=hashlib.file_digest(stream,'sha256').hexdigest()
    report=dict(schema=1,source=str(source.resolve()),source_sha256=original_hash.hexdigest(),
                source_bytes=source.stat().st_size,output=str(destination.resolve()),output_sha256=composite_hash,
                layout=str(layout.resolve()),selected_keyframe_ids=sorted(set(keyframes)),contents=contents,include_edges=include_edges,
                geometry_policy='Complete supplied indexed source retained as an unchanged prefix; authored view membership selects visible keyframes. Full original recording preserved separately; source-filter provenance declares any prior entity selection. No new geometry or inference.',
                metric_scale_assumed=False,frame_rate_assumed=False,rights_blocked=True)
    destination.with_suffix('.layout-provenance.json').write_text(json.dumps(report,indent=2)+'\n')
    return report


def derive_floor_alignment(source, package, samples_path):
    """Reproduce a presentation-only floor fit from exact packaged source points.

    Source geometry and camera poses are never edited. The descriptor is applied
    after declared view axes, before fitting/pedestal placement. Units remain
    unqualified monocular reconstruction units.
    """
    import math
    import struct
    import numpy as np
    source, package, samples_path = map(Path, (source, package, samples_path))
    def sha(path):
        with path.open('rb') as stream: return hashlib.file_digest(stream, 'sha256').hexdigest()
    manifest = json.loads((package/'manifest.json').read_text())
    evidence = json.loads(samples_path.read_text())
    if manifest['source_sha256'] != sha(source) or evidence['manifest_sha256'] != sha(package/'manifest.json'):
        raise ValueError('Floor evidence does not bind the supplied source/package')
    sample = next(s for s in evidence['samples'] if s['frame'] == 1900)
    files = {f['id']: package/f['path'] for f in manifest['files']}
    blobs = {}
    for page in json.loads((package/'blobs/directory.json').read_text())['pages']:
        raw = files[page['file_id']].read_bytes()
        for offset in range(32,len(raw),64):
            bid,fid,length,pos = struct.unpack_from('<QIIQ',raw,offset)
            blobs[bid] = fid,length,pos
    clouds = []
    view_context = None
    for entity in sample['entities']:
        if entity['kind'] != 'points': continue
        if entity['params'].get('view_coordinates') != 'RDF':
            raise ValueError('Floor descriptor requires inspected source RDF view axes')
        params = entity['params']
        context = (params.get('view_origin','/'),tuple(params.get('view_from_root',[1,0,0,0,1,0,0,0,1,0,0,0])))
        if view_context is not None and context != view_context:
            raise ValueError('Floor evidence spans inconsistent recorded view transforms')
        view_context = context
        matrix = np.asarray(params['root_from_geometry']).reshape(4,3)
        view_from_root = np.asarray(context[1]).reshape(4,3)
        for bid in entity['blob_ids']:
            fid,length,pos = blobs[bid]
            with files[fid].open('rb') as stream:
                stream.seek(pos); raw = stream.read(length)
            if raw[:4] != b'PNTS': raise ValueError('Non-point floor evidence')
            lo = np.asarray(struct.unpack_from('<3f',raw,24))
            scale = np.asarray(struct.unpack_from('<3f',raw,48))
            count = struct.unpack_from('<I',raw,60)[0]
            quantized = np.ndarray((count,4),dtype='<u2',buffer=raw,offset=72)[:,:3]
            root_points = (lo+quantized*scale)@matrix[:3]+matrix[3]
            # Runtime composes Axes(view_coordinates) * view_from_root.
            # Fitting root points alone would double-apply the author's world
            # rotation when this view has a nonidentity origin transform.
            clouds.append(root_points@view_from_root[:3]+view_from_root[3])
    points = np.concatenate(clouds)
    rng = np.random.default_rng(11)
    points = points[rng.choice(len(points),min(30000,len(points)),replace=False)]
    best = None
    for _ in range(400):
        three = points[rng.choice(len(points),3,replace=False)]
        normal = np.cross(three[1]-three[0],three[2]-three[0])
        normal /= max(np.linalg.norm(normal),1e-12)
        distance = -normal@three[0]
        mask = np.abs(np.einsum('ij,j->i',points,normal)+distance) < .035
        if best is None or mask.sum() > best.sum(): best = mask
    floor = points[best]; center = floor.mean(0)
    _,_,vt = np.linalg.svd(floor-center,full_matrices=False)
    normal = vt[-1]; distance = -normal@center
    # Camera zero is above the floor in source RGB. Its signed distance must
    # be negative for the downward normal, disambiguating the plane sign.
    if distance > 0: normal=-normal; distance=-distance
    upward = -normal*np.array([1,-1,1]) # declared RDF to Unity axes
    quaternion = np.r_[np.cross(upward,[0,1,0]),1+upward[1]]
    quaternion /= np.linalg.norm(quaternion)
    return dict(schema=1,source_sha256=manifest['source_sha256'],
        coordinate_frame='unity_after_view_axes',rotation_xyzw=quaternion.tolist(),
        floor_height=float(distance),reconstruction_units=True,
        source_plane_normal=normal.tolist(),source_plane_d=float(distance),
        source_plane_coordinate_frame='recorded_view_before_axes',
        source_view_origin=view_context[0],source_view_from_root=list(view_context[1]),
        fitting=dict(reference_frame=1900,sampled_points=len(points),inliers=int(best.sum()),
                     seed=11,iterations=400,threshold=.035,residual_sigma=float(np.std(floor@normal+distance))),
        evidence=dict(package_manifest_sha256=sha(package/'manifest.json'),samples_sha256=sha(samples_path),
                      package=str(package),samples=str(samples_path)),
        interpretation='Authored fixed floor alignment from original model-derived geometry, RGB reviewed; not measured gravity, metric scale or a source-pose modification',
        runtime_contract='Fit uses view_from_root, then RDF axes. Rotate after ViewCoordinates before source-fit centering; transform all geometry/cameras/picking/labels consistently. Pedestal uses floor_height relative to rotated fitted center; no translation canceled by recentering.')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--source', type=Path)
    parser.add_argument('--download', action='store_true', help='Explicitly acquire pinned RRD to --source for local review; rights blocker remains')
    parser.add_argument('--rerun', type=Path, help='Existing Rerun CLI; reads local RRD only')
    parser.add_argument('--migrate-with', type=Path, help='Existing Rerun 0.23.4 CLI, used only on a new derivative')
    parser.add_argument('--migrated', type=Path, help='Unused external destination for codec/store-version migration')
    parser.add_argument('--preview-recording', type=Path, help='Verified legacy camera/keyframe subset, at most 80 MiB')
    parser.add_argument('--legacy-sdk', type=Path, help='Existing SDK0.23.4 root for the isolated legacy preview adapter')
    parser.add_argument('--native-source', type=Path, help='Verified migrated full source; preserve it unchanged')
    parser.add_argument('--index-to', type=Path, help='Write a compared current indexed derivative of --native-source')
    parser.add_argument('--native-profile', type=Path, help='Write bounded local-review profile and recipe; does not run export')
    parser.add_argument('--profile-template', type=Path, default=Path(__file__).resolve().parents[1]/'profiles/pico-replay-v1.json')
    parser.add_argument('--frame-start', type=int, default=1200)
    parser.add_argument('--frame-end', type=int, default=2522)
    parser.add_argument('--max-points', type=int, default=500000)
    parser.add_argument('--layout-to',type=Path,help='Append a bounded authored layout to unchanged --native-source bytes')
    parser.add_argument('--filter-to',type=Path,help='Create indexed preview retaining complete rows only for selected original entities')
    parser.add_argument('--keyframes',type=int,nargs='+',default=[0,20,40,60,75,80],help='Original cloud IDs admitted to the authored 3D view')
    parser.add_argument('--include-edges',action='store_true',help='Also show the recorded graph edges; increases conversion memory')
    parser.add_argument('--floor-evidence-package',type=Path)
    parser.add_argument('--floor-evidence-samples',type=Path)
    parser.add_argument('--floor-alignment-to',type=Path,help='Write a source-bound display-only floor descriptor from verified original point evidence')
    parser.add_argument('--output', type=Path, default=DEFAULT_OUTPUT)
    args = parser.parse_args()
    if any((args.floor_evidence_package,args.floor_evidence_samples,args.floor_alignment_to)):
        if not all((args.native_source,args.floor_evidence_package,args.floor_evidence_samples,args.floor_alignment_to)) or not args.floor_alignment_to.resolve().is_relative_to(Path('/Volumes/M2_EXT_1/Development')):
            parser.error('Floor fitting requires --native-source, both evidence inputs, and an external --floor-alignment-to')
        descriptor=derive_floor_alignment(args.native_source,args.floor_evidence_package,args.floor_evidence_samples)
        args.floor_alignment_to.parent.mkdir(parents=True,exist_ok=True)
        args.floor_alignment_to.write_text(json.dumps(descriptor,indent=2)+'\n')
        print(json.dumps(descriptor,indent=2));return
    if not args.output.resolve().is_relative_to(Path('/Volumes/M2_EXT_1/Development')):
        parser.error('--output must be beneath /Volumes/M2_EXT_1/Development')
    if args.rerun and not args.source:
        parser.error('--rerun requires --source')
    if args.migrate_with and (not args.source or not args.rerun or not args.migrated):
        parser.error('--migrate-with requires --source, --rerun and --migrated')
    if args.migrated and (not args.migrate_with or not args.migrated.resolve().is_relative_to(Path('/Volumes/M2_EXT_1/Development'))):
        parser.error('--migrated requires --migrate-with and an external destination')
    if bool(args.preview_recording) != bool(args.legacy_sdk) or (args.preview_recording and not args.source):
        parser.error('Legacy preview requires --source, --preview-recording and --legacy-sdk')
    if args.native_profile and (not args.native_source or not args.source or not args.rerun or not args.native_profile.resolve().is_relative_to(Path('/Volumes/M2_EXT_1/Development'))):
        parser.error('--native-profile requires verified --source, --native-source, --rerun and an external output')
    if args.index_to and (not args.native_source or not args.source or not args.rerun or not args.index_to.resolve().is_relative_to(Path('/Volumes/M2_EXT_1/Development'))):
        parser.error('--index-to requires --source, --native-source, --rerun and an unused external path')
    if args.layout_to and (not args.native_source or not args.layout_to.resolve().is_relative_to(Path('/Volumes/M2_EXT_1/Development'))):
        parser.error('--layout-to requires --native-source and an unused external destination')
    if args.filter_to and (not args.native_source or not args.rerun or not args.filter_to.resolve().is_relative_to(Path('/Volumes/M2_EXT_1/Development'))):
        parser.error('--filter-to requires --native-source, --rerun and an unused external destination')
    if args.download:
        if not args.source or not args.source.resolve().is_relative_to(Path('/Volumes/M2_EXT_1/Development')):
            parser.error('--download requires --source on the external development drive')
        acquire(inventory(), args.source)
    report = inventory(args.source, args.rerun)
    report['full_source_downloaded'] = report['source_verified']
    report['downloaded_this_run'] = bool(args.download)
    args.output.mkdir(parents=True,exist_ok=True)
    if args.migrate_with:
        report['migration'] = migrate_source(report, args.source, args.migrated, args.migrate_with, args.rerun)
        (args.output/'migration.json').write_text(json.dumps(report['migration'],indent=2)+'\n')
        report['status'] = 'source_verified_local_review_codec_qualified_rights_blocked'
    if args.preview_recording:
        report['local_preview'] = preview_recording(args.preview_recording, args.legacy_sdk, args.output)
    if args.index_to:
        migration = json.loads((args.output/'migration.json').read_text())
        with args.native_source.open('rb') as stream:
            native_hash = hashlib.file_digest(stream,'sha256').hexdigest()
        if migration['output_sha256'] != native_hash or migration.get('source_sha256',migration.get('original_sha256')) != report['source_sha256']:
            raise ValueError('Indexing source does not match the verified legacy migration')
        report['indexed_migration'] = index_source(args.native_source,args.index_to,args.rerun)
        (args.output/'indexed-migration.json').write_text(json.dumps(report['indexed_migration'],indent=2)+'\n')
        args.native_source = args.index_to
    if args.native_profile:
        # Qualify the full input before optional, newly created preview derivatives.
        migration = json.loads((args.output/'migration.json').read_text())
        with args.native_source.open('rb') as stream:
            source_hash = hashlib.file_digest(stream,'sha256').hexdigest()
        migrated_hash = migration['output_sha256']
        if migrated_hash != source_hash:
            indexed = json.loads((args.output/'indexed-migration.json').read_text())
            if indexed['source_sha256'] != migrated_hash or indexed['output_sha256'] != source_hash or indexed['results']['compare']['exit_code'] != 0:
                raise ValueError('Indexed derivative differs from compared migrated source')
        if migration.get('source_sha256',migration.get('original_sha256')) != report['source_sha256']:
            raise ValueError('Migration identity differs from original/full native source')
    if args.filter_to:
        report['filtered_source']=filter_native_source(args.native_source,args.filter_to,args.rerun,args.keyframes,args.include_edges)
        args.native_source=args.filter_to
    if args.layout_to:
        report['authored_layout']=author_bounded_layout(args.native_source,args.layout_to,args.keyframes,args.include_edges)
        args.native_source=args.layout_to
    if args.native_profile:
        preview = json.loads((args.output/'source-preview.json').read_text())
        inspection = inspect_cli(args.native_source,args.rerun)
        profile,recipe = native_profile(json.loads(args.profile_template.read_text()),inspection,preview['frame_bounds'],args.frame_start,args.frame_end,args.max_points)
        if args.layout_to:
            profile['selected_views']=None
            recipe.update(selected_view_paths='All three authored views; IDs and exact membership require final package inspection',
                          visible_keyframe_ids=sorted(set(args.keyframes)),include_edges=args.include_edges)
        with args.native_source.open('rb') as stream:
            source_hash=hashlib.file_digest(stream,'sha256').hexdigest()
        args.native_profile.parent.mkdir(parents=True,exist_ok=True)
        args.native_profile.write_text(json.dumps(profile,indent=2)+'\n')
        recipe.update(source=str(args.native_source.resolve()),source_sha256=source_hash,
                      original_sha256=report['source_sha256'],profile=str(args.native_profile.resolve()),
                      timeline='frame',status='local_review_export_not_yet_qualified')
        (args.output/'native-recipe.json').write_text(json.dumps(recipe,indent=2)+'\n')
        report['native_recipe'] = recipe
    args.output.mkdir(parents=True, exist_ok=True)
    (args.output/'inventory.json').write_text(json.dumps(report, indent=2)+'\n')
    print(json.dumps({k:v for k,v in report.items() if k != 'rrd_inspection'}, indent=2))


if __name__ == '__main__':
    main()
