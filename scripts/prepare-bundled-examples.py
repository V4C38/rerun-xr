#!/usr/bin/env python3
"""Fetch, verify and bundle the four pinned offline examples without duplicate source RRDs.

Run through scripts/dev. Native preparation/reference gates are intentionally retained;
this script never changes source sampling or marks a development package complete.
"""
from __future__ import annotations
import argparse, gzip, hashlib, json, os, shutil, struct, subprocess, sys, urllib.request, uuid, zipfile
from pathlib import Path

VERSION = '0.40.0'
APK_LIMIT = 500 * 1024 * 1024
GO2_RANGE = (1792330200551222000, 1792330230551222000)
EXAMPLES = (
    dict(id='arkit-scenes', source='arkit_scenes', title='ARKitScenes', timeline='time', description='Explore an indoor RGB-D scan, mesh and annotated furniture.', sha256='3460e6d41abaf6f65800d93b99cd9c78f86256f66a4a124acaa9c3275f9222a0'),
    dict(id='dicom-mri', package='dicom-mri-full', source='dicom_mri', title='Dicom MRI', timeline='log_time', description='Explore the original MRI with tensor slices and a full-resolution 3D volume.', sha256='2708bcd418de378be401f97d2b6c41b7956bb672e1f9a61775ccf1e9f4e4233a'),
    dict(id='urdf', source='animated_urdf', title='URDF', timeline='example_time', description='Watch the recorded SO-ARM100 robot joint animation.', sha256='8dd5357c769256f3090ff783556ff3177192c2a529d179277b03efc46726859d'),
    dict(id='go2-moving', source='go2-ar-nyboesgade-1', title='Unitree Go2: DimOS Navigation', timeline='log_time', description='Follow a Unitree Go2 quadruped using DimOS for apartment navigation. This 30-second recording includes camera, lidar, map, odometry and motion commands.', sha256='af59ac216a820b432b93da307af4f2dd20c76c39df3d6455ebe8d271b2f00864'),
)

def digest(path: Path) -> str:
    with path.open('rb') as source:
        return hashlib.file_digest(source, 'sha256').hexdigest()

def source_path(args, entry):
    return args.datasets / ('m2' if entry['id'] == 'go2-moving' else 'public-examples/' + VERSION) / (entry['source'] + '.rrd')

def prepare_semantic_companion(args, entry, package):
    """Always bind semantic preparation to the final immutable playback manifest.

    Companions stay external; APK catalogues carry their identities for the
    paired query host. No source RRD or Python/SQLite runtime is added to Unity.
    """
    if getattr(args, 'semantic_mode', 'auto') == 'off':
        return None
    sys.path.insert(0, str(args.repository))
    from assistant.semantic import prepare_semantics, SemanticStore
    from assistant.semantic.jobs import enqueue_semantic_job, semantic_cache_path
    from assistant.semantic.trajectories import prepare_known_trajectory
    identity = digest(package / 'manifest.json')
    trajectory_paths = prepare_known_trajectory(package, source_path(args, entry), args.preparer, args.cache)
    output = semantic_cache_path(package, trajectory_paths)
    if not output.exists():
        prepare_semantics(package, output, source_path=source_path(args, entry), allow_preview=True, trajectory_paths=trajectory_paths)
    job_id = enqueue_semantic_job(package, source_path(args, entry))
    with SemanticStore(output, package) as store:
        return dict(semantic_manifest_sha256=digest(output / 'manifest.json'),
                    semantic_status=store.manifest['semantic_status'],
                    semantic_profile=store.manifest['profile'],
                    semantic_transport='paired_host',
                    semantic_job_id=job_id,
                    semantic_source_verified=store.manifest['source_verified'])

def fetch(args):
    manifest = json.load(urllib.request.urlopen(f'https://app.rerun.io/version/{VERSION}/examples_manifest.json', timeout=30))
    catalog = {entry['name']: entry for entry in manifest}
    for entry in EXAMPLES:
        path = source_path(args, entry)
        if not path.exists():
            if entry['id'] == 'go2-moving':
                raise ValueError('The original user Go2 recording must already exist: ' + str(path))
            path.parent.mkdir(parents=True, exist_ok=True)
            temporary = path.with_suffix('.rrd.part')
            try:
                request = urllib.request.Request(catalog[entry['source']]['rrd_url'], headers={'Accept-Encoding': 'gzip'})
                with urllib.request.urlopen(request, timeout=60) as response, temporary.open('wb') as target:
                    reader = gzip.GzipFile(fileobj=response) if response.headers.get('Content-Encoding') == 'gzip' else response
                    shutil.copyfileobj(reader, target, 1024 * 1024)
                if digest(temporary) != entry['sha256']:
                    raise ValueError('Pinned original source hash changed: ' + entry['id'])
                temporary.replace(path)
            finally:
                temporary.unlink(missing_ok=True)
        if digest(path) != entry['sha256']:
            raise ValueError('Original source hash differs from the pinned viewer example: ' + str(path))
        print(entry['id'], path.stat().st_size, 'source bytes')

def prepare(args):
    fetch(args)
    for entry in EXAMPLES:
        if args.only and args.only != entry['id']:
            continue
        output = args.output / entry.get('package', entry['id'])
        if output.exists():
            subprocess.run([str(args.preparer), 'verify', '--package', str(output), '--deep'], check=True)
            report = json.loads((output / 'metadata/report.json').read_text())
            if not report.get('reference_verified'):
                raise ValueError('Existing output lacks its original-source reference gate: ' + str(output))
            if entry['id'] == 'dicom-mri':
                attach_mri_tensor(args)
            prepare_semantic_companion(args, entry, output)
            continue
        profile = args.repository / 'profiles' / ({'dicom-mri': 'pico-mri-example.json', 'arkit-scenes': 'pico-arkit-example.json'}.get(entry['id'], 'pico-replay-v1.json'))
        command = [str(args.preparer), 'export', '--file', str(source_path(args, entry)), '--profile', str(profile), '--output', str(output), '--cache', str(args.cache), '--scratch', str(args.output / (entry['id'] + '-scratch')), '--timeline', entry['timeline'], '--memory-mib', '2048', '--allow-diagnostics', '--verify-reference']
        if entry['id'] == 'dicom-mri':
            command += ['--chunk-mib', '128']
        if entry['id'] == 'go2-moving':
            command += ['--start', str(GO2_RANGE[0]), '--end', str(GO2_RANGE[1])]
        print('Preparing', entry['id'], flush=True)
        subprocess.run(command, check=True)
        if entry['id'] == 'dicom-mri':
            attach_mri_tensor(args)
        prepare_semantic_companion(args, entry, output)

def checked_files(package: Path):
    manifest = json.loads((package / 'manifest.json').read_text())
    files = [('manifest.json', package / 'manifest.json')]
    for record in manifest['files']:
        relative = record['path']
        if Path(relative).is_absolute() or '..' in Path(relative).parts:
            raise ValueError('Unsafe package path')
        path = package / relative
        if path.stat().st_size != record['length'] or digest(path) != record['sha256']:
            raise ValueError('Prepared package file integrity mismatch: ' + str(path))
        files.append((relative, path))
    return manifest, sorted(files)

def metadata(path: Path, directory=False, scope=None):
    meta = path.with_name(path.name + '.meta')
    if not meta.exists() or scope is not None:
        identity = path.name if scope is None else scope + ":" + path.name
        guid = uuid.uuid5(uuid.NAMESPACE_URL, 'rerun-xr-bundled-example:' + identity).hex
        meta.write_text('fileFormatVersion: 2\nguid: ' + guid + ('\nfolderAsset: yes\nDefaultImporter:\n  externalObjects: {}\n' if directory else '\n'))

def attach_mri_tensor(args):
    """Bind the pinned original MRI Tensor mapping to its existing full-F16 volume bytes.

    No source values, scene state, sample staticness or qualification is rewritten.
    The mapping and original row identity are independently recorded by the source
    RRD dump; the native source/reference gate remains responsible for the volume.
    """
    package = args.output / 'dicom-mri-full'
    manifest, files = checked_files(package)
    entry = next(entry for entry in EXAMPLES if entry['id'] == 'dicom-mri')
    if manifest['source_sha256'] != entry['sha256'] or 'large_volume_f16' not in manifest['required_features']:
        raise ValueError('Tensor binding requires the pinned full-resolution original MRI')
    state = json.loads((package / 'timelines/0000/state-0000.pack').read_text())
    volume = next(entity for entity in state['scene']['entities'] if entity['kind'] == 'volume' and entity['params']['entity_path'] == '/volume')
    view = next(view for view in state['blueprint']['views'] if view['class'] == 'Tensor' and view['name'] == 'MRI slices')
    instructions = view['settings']['$entities'].values()
    if not any(value.get('VisualizerInstruction', {}).get('component_map', {}).get('source_component') == 'Volume3D:values' and value.get('VisualizerInstruction', {}).get('component_map', {}).get('target') == 'Tensor:data' for value in instructions):
        raise ValueError('Original authored Tensor mapping differs from the pinned MRI')
    density = volume['density']
    if density['source'] != 55574528 or density['delivered'] != density['source'] or volume['params']['static_data']:
        raise ValueError('MRI must preserve every original voxel and temporal sample identity')
    blob = int(volume['blob_ids'][0])
    inventory = {file['id']: file for file in manifest['files']}
    directory = json.loads((package / 'blobs/directory.json').read_text())
    record = None
    for page in directory['pages']:
        raw = (package / inventory[page['file_id']]['path']).read_bytes()
        if raw[:4] != b'RXPK' or struct.unpack_from('<HHII', raw, 4) != (1, 1, 32, 64):
            raise ValueError('Unexpected canonical blob index')
        for offset in range(32, len(raw), 64):
            if struct.unpack_from('<Q', raw, offset)[0] == blob:
                record = struct.unpack_from('<QIIQ4sH', raw, offset)
                break
    if record is None:
        raise ValueError('Full original MRI volume blob is missing')
    _, file_id, length, offset, fourcc, minor = record
    with (package / inventory[file_id]['path']).open('rb') as source:
        source.seek(offset)
        header = source.read(60)
    if fourcc != b'VOLM' or minor != 1 or header[:4] != b'VOLM' or struct.unpack_from('<HH', header, 4) != (1, 0):
        raise ValueError('MRI Tensor requires canonical minor1 original F16 VOLM')
    if struct.unpack_from('<3H', header, 24) != (512, 512, 212) or header[30] != 2 or length != 24 + 36 + 55574528 * 2:
        raise ValueError('MRI volume was resampled or changed encoding')
    low, high = struct.unpack_from('<2f', header, 44)
    value = dict(schema=1, sources=[dict(view_id=view['view_id'], entity_idx=volume['entity_idx'], entity_path='/volume', timeline=state['timeline_id'], sample_time='1792577051325280989', static_data=False, row_id='18e08354a8c04beb0699b95d4b12a239', component='Volume3D:values', dimensions=[dict(size=212, name='up'), dict(size=512, name='back'), dict(size=512, name='right')], encoding='volume_f16', blob_id=str(blob), value_range=[low, high], default_controls=dict(selection=dict(width=dict(dimension=2, invert=False), height=dict(dimension=1, invert=True), indices={'0': 200}, sliders=[0]), colormap='Viridis', gamma=1, filter='Nearest', value_range=None))])
    relative = 'queries/tensors.json'
    target = package / relative
    target.parent.mkdir(exist_ok=True)
    target.write_text(json.dumps(value, sort_keys=True, separators=(',', ':')))
    record = next((file for file in manifest['files'] if file['path'] == relative), None)
    if record is None:
        record = dict(id=max(inventory) + 1, path=relative)
        manifest['files'].append(record)
    record.update(length=target.stat().st_size, sha256=digest(target))
    if 'tensor_rows_v1' not in manifest['required_features']:
        manifest['required_features'].append('tensor_rows_v1')
    temporary = package / 'manifest.json.part'
    temporary.write_text(json.dumps(manifest, sort_keys=True, separators=(',', ':')))
    temporary.replace(package / 'manifest.json')
    print(json.dumps(dict(result='passed', tensor_catalog=relative, original_voxels=density['source'], reused_volume_blob=str(blob), added_source_payload_bytes=0, manifest_sha256=digest(package / 'manifest.json')), indent=2))

def attach_arkit_presentation(args):
    """Index recorded camera translations without changing source scenes or blueprint."""
    package=args.output/'arkit-scenes'
    manifest, files=checked_files(package)
    entry=next(entry for entry in EXAMPLES if entry['id']=='arkit-scenes')
    if manifest['source_sha256']!=entry['sha256']:raise ValueError('ARKit source identity changed')
    samples={};decoder=json.JSONDecoder()
    for path in sorted((package/'timelines/0000').glob('state-*.pack')):
        raw=path.read_text();offset=0
        while offset<len(raw):
            while offset<len(raw) and raw[offset].isspace():offset+=1
            if offset==len(raw):break
            state,offset=decoder.raw_decode(raw,offset)
            entities=state.get('scene',{}).get('entities',state.get('replace_entities',[]))
            camera=next((entity for entity in entities if entity['kind']=='lines' and entity['params'].get('role')=='pinhole_frustum' and entity['params'].get('entity_path')=='/world/camera_lowres'),None)
            if camera is not None:
                affine=camera['params']['root_from_geometry']
                samples[int(state['t'])]=[float(value) for value in affine[9:12]]
    if not 2<=len(samples)<=4096:raise ValueError('Unexpected ARKit camera sample count')
    rows=[dict(t=str(time),xyz=position) for time,position in sorted(samples.items())]
    value=dict(schema=1,derived=True,source_sha256=entry['sha256'],entity_path='/world/camera_lowres',coordinate_frame='recorded root RFU',unit='m',timeline='time',samples=rows)
    relative='presentation/camera-position.json';target=package/relative;target.parent.mkdir(exist_ok=True)
    target.write_text(json.dumps(value,sort_keys=True,separators=(',',':')))
    record=next((file for file in manifest['files'] if file['path']==relative),None)
    if record is None:
        record=dict(id=max(file['id'] for file in manifest['files'])+1,path=relative);manifest['files'].append(record)
    record.update(length=target.stat().st_size,sha256=digest(target))
    (package/'manifest.json').write_text(json.dumps(manifest,sort_keys=True,separators=(',',':')))
    print('Indexed',len(rows),'recorded ARKit camera translations')

def assert_bounded_replay(package, manifest):
    """Keep skipped-state reconstruction bounded in the shipped headset examples."""
    files = {record['id']: record for record in manifest['files']}
    for number, _ in enumerate(manifest['timelines']):
        directory = json.loads((package / f'timelines/{number:04}/directory.json').read_text())
        events = []
        for name, kind in (('checkpoints', 3), ('transitions', 2)):
            for page in directory[name]:
                data = (package / files[page['file_id']]['path']).read_bytes()
                header = struct.unpack('<4sHHIIQQ', data[:32])
                if header[:5] != (b'RXPK', 1, kind, 32, 32) or header[6] or len(data) != 32 + header[5]*32:
                    raise ValueError('Invalid replay state index')
                events.extend((struct.unpack_from('<q', data, offset)[0], kind == 3) for offset in range(32, len(data), 32))
                if len(events) > 1_000_000:
                    raise ValueError('Replay index exceeds desktop admission')
        chain = 0
        for _, checkpoint in sorted(events):
            chain = 0 if checkpoint else chain + 1
            if chain > 1:
                raise ValueError(f'{package}: re-encode with rerun-xr-prepare recheckpoint before bundling; reconstruction chain exceeds one delta')


def pinned_companion(args, entry, package):
    """Admit an existing immutable presentation and companion without modifying either."""
    if getattr(args, 'semantic_mode', 'auto') == 'off':
        raise ValueError('Pinned immutable bundling requires its verified semantic companion')
    recipe = json.loads((args.repository/'assistant/semantic/bundled-local-inputs.json').read_text())
    if recipe.get('format') != 'rerun-xr-bundled-local-inputs/1':
        raise ValueError('Unsupported pinned local knowledge recipe')
    expected = next(row for row in recipe['recordings'] if row['example_id'] == entry['id'])
    if digest(package/'manifest.json') != expected['binding']['replay_manifest_sha256']:
        raise ValueError('Immutable playback manifest differs from pinned recipe: ' + entry['id'])
    sys.path.insert(0, str(args.repository))
    from assistant.semantic import SemanticStore
    builds = Path(os.environ['RERUN_XR_BUILDS'])
    with SemanticStore(builds/expected['semantic_bundle'], package) as store:
        if store._binding() != expected['binding'] or store.identity != expected['semantic_revision']:
            raise ValueError('Immutable semantic companion differs from pinned recipe: ' + entry['id'])
        if not store.manifest.get('source_verified'):
            raise ValueError('Immutable semantic companion lacks original-source verification: ' + entry['id'])
        return dict(semantic_manifest_sha256=store.identity,
                    semantic_status=store.manifest['semantic_status'],
                    semantic_profile=store.manifest['profile'],
                    semantic_transport='paired_host',
                    semantic_source_verified=store.manifest['source_verified'])

def bundle(args):
    pinned = {}
    if getattr(args, 'preserve_package_presentation', False):
        # Verify every binding before creating an archive. Shared packages remain read-only.
        for entry in EXAMPLES:
            pinned[entry['id']] = pinned_companion(args, entry, args.output/entry.get('package',entry['id']))
    else:
        subprocess.run([sys.executable,str(args.repository/"scripts/prepare-example-fit.py"),"--packages",str(args.output)],check=True)
        attach_arkit_presentation(args)
    resources = args.repository / 'clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/Examples'
    archives = args.repository / 'clients/unity/Assets/StreamingAssets/RerunXRExamples'
    for path in (resources, archives):
        path.mkdir(parents=True, exist_ok=True)
        metadata(path, True)
        if path.parent.name == 'StreamingAssets':
            metadata(path.parent, True)
    result = []
    total = 0
    for entry in EXAMPLES:
        package = args.output / entry.get('package', entry['id'])
        manifest, files = checked_files(package)
        assert_bounded_replay(package, manifest)
        # Fit and authored ARKit presentation can change the playback manifest;
        # prepare after those changes rather than publishing a stale binding.
        semantic = pinned[entry['id']] if pinned else prepare_semantic_companion(args, entry, package)
        if manifest['source_sha256'] != entry['sha256']:
            raise ValueError('Prepared example came from a different original: ' + entry['id'])
        if entry['id'] == 'dicom-mri' and 'large_volume_f16' not in manifest['required_features']:
            raise ValueError('MRI must use its explicitly admitted full-resolution F16 profile')
        if entry['id'] == 'arkit-scenes':
            with (package / 'timelines/0000/state-0000.pack').open() as source:
                first, _ = json.JSONDecoder().raw_decode(source.read(2 * 1024 * 1024))
            mesh = next(entity for entity in first['scene']['entities'] if entity['kind'] == 'mesh' and entity['params']['entity_path'] == '/world/mesh')
            if mesh['density']['source'] != 1119791 or mesh['density']['delivered'] != mesh['density']['source']:
                raise ValueError('ARKitScenes must retain its exact original 1,119,791 triangles')
        target = archives / (entry['id'] + '.rxba.zst')
        temporary = target.with_suffix('.zst.part')
        unpacked = sum(path.stat().st_size for _, path in files)
        if unpacked > 1024 * 1024 * 1024 or len(files) > 4096:
            raise ValueError('Example exceeds bounded runtime extraction allowance')
        try:
            with temporary.open('wb') as output:
                process = subprocess.Popen(['zstd', '-10', '-T1', '--check', '--zstd=wlog=23', '-c'], stdin=subprocess.PIPE, stdout=output)
                try:
                    process.stdin.write(b'RXBA0001' + struct.pack('<I', len(files)))
                    for name, path in files:
                        encoded = name.encode('utf-8')
                        if not encoded or len(encoded) > 1024:
                            raise ValueError('Bundle path exceeds bounded archive format')
                        process.stdin.write(struct.pack('<HQ', len(encoded), path.stat().st_size))
                        process.stdin.write(bytes.fromhex(digest(path)) + encoded)
                        with path.open('rb') as source:
                            shutil.copyfileobj(source, process.stdin, 1024 * 1024)
                    process.stdin.close()
                    if process.wait():
                        raise RuntimeError('Lossless zstd archive compression failed')
                except BaseException:
                    process.kill()
                    process.wait()
                    raise
            temporary.replace(target)
        finally:
            temporary.unlink(missing_ok=True)
        metadata(target)
        directory = json.loads((package / 'timelines/0000/directory.json').read_text())
        recording = json.loads((package / 'metadata/recording.json').read_text())
        timeline = next(t for t in recording['timelines'] if t['name'] == directory['timeline_id'])
        bounds = list(map(int, directory['range']))
        duration = (bounds[1] - bounds[0]) / (1e9 if timeline['time_type'] == 'temporal' else timeline['playback_rate'])
        thumbnail = resources / (entry['id'] + '.png')
        if not thumbnail.exists():
            raise ValueError('Required actual example thumbnail is missing: ' + str(thumbnail))
        total += target.stat().st_size
        fit=json.loads((package/'presentation/spatial-fit.json').read_text()) if (package/'presentation/spatial-fit.json').exists() else None
        result.append(dict(spatial_fit=fit,id=entry['id'], title=entry['title'], description=entry['description'], thumbnail_resource='RerunXR/Examples/' + entry['id'], archive_file=target.name, archive_bytes=target.stat().st_size, archive_sha256=digest(target), unpacked_bytes=unpacked, manifest_sha256=digest(package / 'manifest.json'), duration_seconds=duration, preview=not manifest['complete'], source_sha256=entry['sha256'], **(semantic or {})))
        print(entry['id'], target.stat().st_size, 'archive bytes;', unpacked, 'unpacked bytes', flush=True)
    base = args.base_apk.stat().st_size
    # Leave measurable headroom for the small UI/assets change; the final APK guard is authoritative.
    estimate = base + total + sum(p.stat().st_size for p in resources.glob('*.png'))
    receipt = dict(schema=1, apk_limit_bytes=APK_LIMIT, base_apk_bytes=base, examples_archive_bytes=total, estimated_apk_bytes=estimate, recordings=result)
    args.output.mkdir(parents=True, exist_ok=True)
    (args.output / 'bundle-size-report.json').write_text(json.dumps(receipt, indent=2) + '\n')
    if estimate > APK_LIMIT:
        raise ValueError(f'Bundled examples exceed the selected APK cap: estimate {estimate} > {APK_LIMIT}; no quality or contents changed')
    index = resources / 'index.json'
    index.write_text(json.dumps(dict(schema=1, recordings=result), indent=2) + '\n')
    metadata(index)
    mirror = archives / 'index.json'
    mirror.write_bytes(index.read_bytes())
    metadata(mirror, scope="StreamingAssets/RerunXRExamples")
    # Only known generated predecessors are obsolete after all replacement archives/index exist.
    for entry in EXAMPLES:
        obsolete = archives / (entry['id'] + '.zip')
        obsolete.unlink(missing_ok=True)
        obsolete.with_name(obsolete.name + '.meta').unlink(missing_ok=True)

def verify_apk(args):
    if not args.apk:
        raise ValueError('--apk is required')
    size = args.apk.stat().st_size
    if size > APK_LIMIT:
        raise ValueError(f'APK exceeds the selected 500 MiB cap: {size} bytes')
    index_path = args.repository / 'clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/Examples/index.json'
    expected_index = index_path.read_bytes()
    index = json.loads(expected_index)
    expected = {entry['id']: entry for entry in index['recordings']}
    if set(expected) != {entry['id'] for entry in EXAMPLES}:
        raise ValueError('Bundled index does not contain exactly the four required recordings')
    with zipfile.ZipFile(args.apk) as archive:
        bundle_assets = [name for name in archive.namelist() if name.startswith('assets/RerunXRExamples/')]
        if len(bundle_assets) != len(set(bundle_assets)):
            raise ValueError('APK contains duplicate bundled asset paths')
        if archive.read('assets/RerunXRExamples/index.json') != expected_index:
            raise ValueError('APK bundled index differs from Resources source index')
        actual_archives = {name for name in archive.namelist() if name.startswith('assets/RerunXRExamples/') and name.endswith(('.zip', '.rxba.zst'))}
        required_archives = {'assets/RerunXRExamples/' + item['archive_file'] for item in expected.values()}
        if actual_archives != required_archives:
            raise ValueError('APK archive inventory differs from the four pinned examples')
        for entry in EXAMPLES:
            item = expected[entry['id']]
            name = 'assets/RerunXRExamples/' + item['archive_file']
            if item['source_sha256'] != entry['sha256'] or archive.getinfo(name).file_size != item['archive_bytes']:
                raise ValueError('APK bundled source/size differs from index: ' + entry['id'])
            with archive.open(name) as source:
                if hashlib.file_digest(source, 'sha256').hexdigest() != item['archive_sha256']:
                    raise ValueError('APK bundled archive SHA differs from index: ' + entry['id'])
            package = args.output / entry.get('package', entry['id'])
            if digest(package / 'manifest.json') != item['manifest_sha256']:
                raise ValueError('APK bundled manifest differs from accepted package: ' + entry['id'])
    print(json.dumps(dict(result='passed', apk_bytes=size, apk_limit_bytes=APK_LIMIT, apk_sha256=digest(args.apk), bundled_examples=[entry['id'] for entry in EXAMPLES]), indent=2))

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('action', choices=['fetch', 'prepare', 'attach-mri-tensor', 'bundle', 'verify-apk'])
    parser.add_argument('--repository', type=Path, default=Path(__file__).resolve().parents[1])
    root = Path(os.environ.get('RERUN_XR_BUILDS', '/Volumes/M2_EXT_1/Development/Builds'))
    parser.add_argument('--output', type=Path, default=root / 'standalone/ui-usability-20261024')
    parser.add_argument('--datasets', type=Path, default=Path(os.environ.get('RERUN_XR_DATASETS', '/Volumes/M2_EXT_1/Development/Datasets')))
    parser.add_argument('--semantic-mode', choices=('auto', 'off'), default='auto', help='Prepare source-bound semantic companions during prepare/bundle; off is an explicit diagnostic bypass')
    parser.add_argument('--preserve-package-presentation', action='store_true', help='Bundle only exact recipe-pinned playback/semantic inputs without modifying shared presentations or generating companions')
    parser.add_argument('--cache', type=Path, default=root / 'standalone/host-verification-cache')
    parser.add_argument('--preparer', type=Path, default=Path(os.environ.get('CARGO_TARGET_DIR', str(root / 'cargo'))) / 'debug/rerun-xr-prepare')
    parser.add_argument('--only', choices=[entry['id'] for entry in EXAMPLES])
    legacy_base=root / 'standalone/replay-navigation-final-20261024/startup-fix/audio/rerun-xr-replay.apk'
    base_apk=legacy_base if legacy_base.is_file() else root / 'ui-audit/android/audio/rerun-xr-replay.apk'
    parser.add_argument('--base-apk', type=Path, default=base_apk)
    parser.add_argument('--apk', type=Path)
    args = parser.parse_args()
    globals()[args.action.replace('-', '_')](args)

if __name__ == '__main__':
    main()
