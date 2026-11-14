"""Real ZIP/HTTP and optional SDK-path checks for source selection tools."""
import contextlib
import hashlib
import importlib.util
import io
import json
from pathlib import Path
import struct
import tempfile
import threading
import unittest
import zipfile
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from unittest.mock import patch
from types import SimpleNamespace

ROOT = Path(__file__).resolve().parents[1]


def load(name):
    spec = importlib.util.spec_from_file_location(name, ROOT/'scripts'/f'{name}.py')
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


panda, mast3r = load('selection_panda'), load('selection_mast3r')


def fixture_zip(frames=2):
    buffer = io.BytesIO()
    with zipfile.ZipFile(buffer, 'w', zipfile.ZIP_DEFLATED) as archive:
        for name in sorted(panda.expected_paths('001', frames)):
            if name.endswith('LICENSE.txt'):
                content = (panda.LICENSE_MARKER + '\nhttps://creativecommons.org/licenses/by/4.0/').encode()
            else:
                content = b'fixture source: ' + name.encode()
            archive.writestr(name, content)
    return buffer.getvalue()


@contextlib.contextmanager
def server(data, ignore_range=False):
    requests = []
    class Handler(BaseHTTPRequestHandler):
        def do_GET(self):
            value = self.headers.get('Range')
            requests.append(value)
            if ignore_range:
                self.send_response(200)
                self.end_headers()
                return
            start, end = map(int, value.removeprefix('bytes=').split('-'))
            body = data[start:end+1]
            self.send_response(206)
            self.send_header('Content-Range', f'bytes {start}-{end}/{len(data)}')
            self.send_header('Content-Length', str(len(body)))
            self.end_headers()
            self.wfile.write(body)
        def log_message(self, *args):
            pass
    http = ThreadingHTTPServer(('127.0.0.1', 0), Handler)
    thread = threading.Thread(target=http.serve_forever, daemon=True)
    thread.start()
    try:
        yield f'http://127.0.0.1:{http.server_port}/pandaset.zip', requests
    finally:
        http.shutdown()
        http.server_close()
        thread.join()


class PandaSelectionTests(unittest.TestCase):
    def test_archive_roundtrip_rejects_payload_tampering_and_extra_members(self):
        with tempfile.TemporaryDirectory() as directory:
            package = Path(directory)
            payload = b'original prepared geometry'
            (package/'data.pack').write_bytes(payload)
            manifest = dict(complete=False,files=[dict(path='data.pack',length=len(payload),sha256=hashlib.sha256(payload).hexdigest())])
            (package/'manifest.json').write_text(json.dumps(manifest))
            encoded = io.BytesIO()
            encoded.write(b'RXBA0001'+struct.pack('<I',2))
            for name in ['data.pack','manifest.json']:
                value = (package/name).read_bytes()
                encoded.write(struct.pack('<HQ',len(name),len(value))+hashlib.sha256(value).digest()+name.encode()+value)
            blob = encoded.getvalue()
            report = panda.verify_archive_stream(io.BytesIO(blob),package)
            self.assertEqual(report['files'],2)
            self.assertTrue(report['source_package_unchanged'])
            corrupted = blob.replace(payload,b'corrupted prepared geometry')
            with self.assertRaisesRegex(ValueError,'checksum'):
                panda.verify_archive_stream(io.BytesIO(corrupted),package)
            with self.assertRaisesRegex(ValueError,'Trailing'):
                panda.verify_archive_stream(io.BytesIO(blob+b'extra'),package)
            with self.assertRaisesRegex(ValueError,'Truncated'):
                panda.verify_archive_stream(io.BytesIO(blob[:-1]),package)

    def test_actual_sdk_conversion_preserves_sensor_paths_and_receipt(self):
        try:
            import numpy as np
            import pandas as pd
            from PIL import Image
            import rerun
        except ImportError:
            self.skipTest('SDK smoke requires numpy, pandas, Pillow and rerun-sdk')
        with tempfile.TemporaryDirectory() as directory:
            output = Path(directory)
            root = output/'source/001'
            pose = {'position':dict(x=1,y=2,z=3), 'heading':dict(w=1,x=0,y=0,z=0)}
            files = []
            for name in sorted(panda.expected_paths(frames=2)):
                relative = panda.relative_path(name, '001')
                path = root/relative
                path.parent.mkdir(parents=True, exist_ok=True)
                if name.endswith('.jpg'):
                    Image.new('RGB', (32,24), (40,100,200)).save(path)
                elif '/lidar/' in name and name.endswith('.pkl.gz'):
                    pd.DataFrame(dict(x=[10.,11.,12.], y=[20.,21.,22.], z=[0.,1.,2.], i=[10.,20.,30.], t=[1.25,1.26,1.27], d=[0,1,0])).to_pickle(path)
                elif '/cuboids/' in name:
                    pd.DataFrame({'position.x':[10.], 'position.y':[20.], 'position.z':[1.], 'dimensions.x':[2.], 'dimensions.y':[4.], 'dimensions.z':[2.], 'yaw':[np.pi/2], 'uuid':['recorded-track-42'], 'label':['Car']}).to_pickle(path)
                elif name.endswith('.pkl.gz'):
                    pd.DataFrame({'class':[13,7,30]}).to_pickle(path)
                elif name.endswith('poses.json'):
                    path.write_text(json.dumps([pose,pose]))
                elif name.endswith('timestamps.json'):
                    path.write_text(json.dumps([1.25,1.35]))
                elif name.endswith('intrinsics.json'):
                    path.write_text(json.dumps(dict(fx=20,fy=20,cx=16,cy=12)))
                elif name.endswith('LICENSE.txt'):
                    path.write_text(panda.LICENSE_MARKER)
                else:
                    path.write_text('{}')
                files.append(dict(path=name, bytes=path.stat().st_size, sha256=panda.sha256(path)))
            panda.write_json(output/'acquisition.json', dict(complete=True, source_revision=panda.REVISION, scene='001', frames=2, semseg=True, source_url=panda.URL, license='CC BY 4.0 + Dataset Terms', attribution='fixture', files=files))
            destination = output/'fixture.rrd'
            with patch.object(panda, 'require_space', return_value=100*1024**3):
                report = panda.convert(output, destination, max_points=2, cameras=('front_camera','back_camera'))
            self.assertEqual(destination.read_bytes()[:4], b'RRF2')
            self.assertEqual(report['status'], 'converted_not_render_qualified')
            self.assertEqual(report['rows'][0]['lidar_timestamp_ns'], '1250000000')
            self.assertEqual(report['rows'][0]['source_points'], 3)
            self.assertEqual(report['rows'][0]['delivered_points'], 2)
            self.assertEqual(report['rows'][1]['boxes'], 1)
            self.assertEqual(report['rrd_sha256'], panda.sha256(destination))
            self.assertFalse(destination.with_name(destination.name+'.part').exists())

    def test_selective_http_acquisition_resume_and_tamper(self):
        data = fixture_zip()
        with server(data) as (url, requests), tempfile.TemporaryDirectory() as directory:
            remote = panda.Ranges(url, len(data), 5*panda.MIB)
            report = panda.inspect_source(remote, frames=2)
            self.assertTrue(report['selection_complete'])
            self.assertFalse(report['archive_sha256_verified'])
            self.assertEqual(len(report['members']), len(panda.expected_paths(frames=2)))
            with patch.object(panda, 'require_space', return_value=100*1024**3):
                receipt = panda.acquire(remote, report, Path(directory))
                first_requests = len(requests)
                panda.acquire(remote, report, Path(directory))
                self.assertEqual(len(requests), first_requests, 'verified sources should not redownload')
            root, checked = panda.verified_source(directory)
            self.assertEqual(checked['files'], receipt['files'])
            (root/'camera/front_camera/00.jpg').write_bytes(b'tamper')
            with self.assertRaisesRegex(ValueError, 'Source hash mismatch'):
                panda.verified_source(directory)

    def test_ignored_ranges_and_network_budget(self):
        data = fixture_zip()
        with server(data, ignore_range=True) as (url, _):
            with self.assertRaisesRegex(ValueError, 'ignored'):
                panda.Ranges(url, len(data)).read(0, 8)
        remote = panda.Ranges(size=100, budget=4)
        with self.assertRaisesRegex(ValueError, 'budget'):
            remote.read(0, 5)

    def test_crc_tampering_is_rejected(self):
        data = fixture_zip()
        with server(data) as (url, _):
            remote = panda.Ranges(url, len(data))
            entry = panda.inventory(remote, {'pandaset/001/LICENSE.txt'})[0]
            entry['crc32'] ^= 1
            with self.assertRaisesRegex(ValueError, 'CRC'):
                panda.member_bytes(remote, entry)

    def test_zip64_end_and_extra_fields(self):
        data = fixture_zip()
        eocd = struct.unpack_from('<4s4H2LH', data, len(data)-22)
        offset = len(data)-22
        end64 = struct.pack('<4sQ2H2L4Q', b'PK\x06\x06', 44, 45, 45, 0, 0, eocd[4], eocd[4], eocd[5], eocd[6])
        locator = struct.pack('<4sLQL', b'PK\x06\x07', 0, offset, 1)
        sentinel = struct.pack('<4s4H2LH', b'PK\x05\x06', 0, 0, 65535, 65535, 0xffffffff, 0xffffffff, 0)
        zipped = data[:offset] + end64 + locator + sentinel
        with server(zipped) as (url, _):
            entries = panda.inventory(panda.Ranges(url, len(zipped)), {'pandaset/001/LICENSE.txt'})
            self.assertEqual(entries[0]['path'], 'pandaset/001/LICENSE.txt')
        extra = struct.pack('<HH3Q', 1, 24, 12, 8, 2**33)
        self.assertEqual(panda.zip64_values(extra, 0xffffffff, 0xffffffff, 0xffffffff), [12, 8, 2**33])

    def test_expected_members_missing_and_unsafe_paths(self):
        data = fixture_zip()
        with server(data) as (url, _):
            with self.assertRaisesRegex(ValueError, 'Missing'):
                panda.inventory(panda.Ranges(url, len(data)), {'pandaset/001/missing'})
        for path in ('pandaset/001/../escape', 'pandaset/002/a', 'pandaset/001/a\\b'):
            with self.assertRaises(ValueError):
                panda.relative_path(path, '001')

    def test_source_pose_and_timestamp_conventions(self):
        translation, quaternion = panda.pose_fields({'position':dict(x=1,y=2,z=3), 'heading':dict(w=0,x=0,y=0,z=1)})
        self.assertEqual(translation, [1,2,3])
        self.assertEqual(quaternion, [0,0,1,0])
        self.assertEqual(panda.source_timestamp_ns(1.25), 1250000000)
        with self.assertRaises(ValueError):
            panda.source_timestamp_ns(float('nan'))

    def test_projection_world_from_camera_and_rdf_axes(self):
        try:
            import numpy as np
        except ImportError:
            self.skipTest('Projection arithmetic requires numpy')
        pose = {'position':dict(x=10,y=20,z=30), 'heading':dict(w=1,x=0,y=0,z=0)}
        uv, depth, check = panda.project_world(np.array([[10.,20.,32.],[11.,20.,32.],[10.,20.,29.]]), pose, dict(fx=20,fy=20,cx=16,cy=12))
        np.testing.assert_allclose(uv[:2], [[16,12],[26,12]])
        self.assertTrue(np.isnan(uv[2]).all())
        np.testing.assert_allclose(depth,[2,2,-1])
        self.assertLess(check['arithmetic_error_m'],1e-10)


class Mast3rSelectionTests(unittest.TestCase):
    def test_native_entity_filter_keeps_ancestors_and_exact_numeric_ids(self):
        base=['/world','/world/current_camera','/world/current_camera/pinhole',
              '/world/current_camera/pinhole/image','/world/last_keyframe','/world/path','/world/edges']
        entities=base+[f'/world/keyframes/keyframe-{number}{suffix}' for number in [0,9,95] for suffix in ['', '/pointcloud','/pinhole/image']]
        kept,dropped=mast3r.native_entity_selection(entities,[9,95])
        self.assertIn('/world/keyframes/keyframe-95',kept)
        self.assertIn('/world/keyframes/keyframe-9/pointcloud',kept)
        self.assertNotIn('/world/keyframes/keyframe-0',kept)
        self.assertIn('/world/keyframes/keyframe-95/pinhole/image',dropped)
        self.assertIn('/world/edges',dropped)
        self.assertEqual(set(kept)|set(dropped),set(entities))
        with self.assertRaisesRegex(ValueError,'absent'):
            mast3r.native_entity_selection(entities,[80])
        with self.assertRaisesRegex(ValueError,'IDs'):
            mast3r.native_entity_selection(entities,[96])

    def test_reference_view_uses_recorded_path_and_global_budget(self):
        # Lexicographic order places keyframe-9 after keyframe-95; neither is the
        # dedicated source reference image. Resolve exact source paths instead.
        paths = ['/world/keyframes/keyframe-9/image','/world/keyframes/keyframe-95/image',
                 '/world/last_keyframe','/world/current_camera/pinhole/image']
        inspection = dict(successful=True,commands={'print':{'stdout':'\n'.join(f' - {p} - EncodedImage:blob' for p in paths)}})
        template = dict(rates={},budgets={},selected_views=None)
        profile,recipe = mast3r.native_profile(template,inspection,[0,2522],1900,2019)
        ordered = sorted(paths)
        self.assertEqual(profile['selected_views'],[0,ordered.index(paths[3])+1,ordered.index(paths[2])+1])
        self.assertEqual(recipe['selected_view_paths'][profile['selected_views'][-1]],'/world/last_keyframe')
        self.assertEqual(profile['budgets']['max_points'],500000)
        self.assertFalse(recipe['frame_rate_assumed'])
        self.assertFalse(recipe['metric_scale_assumed'])
        self.assertTrue(recipe['rights_blocked'])
        self.assertEqual(template['budgets'],{})
        with self.assertRaisesRegex(ValueError,'750k'):
            mast3r.native_profile(template,inspection,[0,2522],1900,2019,750001)
        with self.assertRaisesRegex(ValueError,'in-range'):
            mast3r.native_profile(template,inspection,[0,2522],1900,2523)

    def test_authored_layout_preserves_original_bytes_and_exact_cloud_ids(self):
        try:
            import rerun
        except ImportError:
            self.skipTest('Requires optional rerun-sdk')
        with tempfile.TemporaryDirectory() as directory, patch.object(mast3r.shutil,'disk_usage') as usage:
            usage.return_value.free = 100*1024**3
            source,destination = Path(directory)/'full.rrd',Path(directory)/'layout.rrd'
            original = b'immutable source prefix witness'
            source.write_bytes(original)
            report = mast3r.author_bounded_layout(source,destination,[9,95,9])
            self.assertEqual(source.read_bytes(),original)
            self.assertEqual(destination.read_bytes()[:len(original)],original)
            self.assertEqual(report['source_sha256'],hashlib.sha256(original).hexdigest())
            self.assertEqual(report['selected_keyframe_ids'],[9,95])
            self.assertIn('/world/keyframes/keyframe-95/pointcloud',report['contents'])
            self.assertNotIn('/world/keyframes/keyframe-9/**',report['contents'])
            self.assertTrue(report['rights_blocked'])
            with self.assertRaisesRegex(ValueError,'Unused'):
                mast3r.author_bounded_layout(source,destination,[9])

    def test_migration_never_replaces_original_or_existing_derivative(self):
        with tempfile.TemporaryDirectory() as directory:
            source = Path(directory)/'original.rrd'
            source.write_bytes(b'original')
            report = dict(source_verified=True,source_bytes=8,source_sha256=hashlib.sha256(b'original').hexdigest())
            with self.assertRaisesRegex(ValueError,'unused'):
                mast3r.migrate_source(report,source,source,Path('/legacy'),Path('/current'))
            destination = Path(directory)/'existing.rrd'
            destination.write_bytes(b'known-good')
            with self.assertRaisesRegex(ValueError,'unused'):
                mast3r.migrate_source(report,source,destination,Path('/legacy'),Path('/current'))
            self.assertEqual(source.read_bytes(),b'original')
            self.assertEqual(destination.read_bytes(),b'known-good')

    def test_zero_exit_with_decoder_error_is_not_success(self):
        data = b'RRF2\x00\x16\x01\x00\x01\x01\x00\x00'
        digest = hashlib.sha256(data).hexdigest()
        def fetch(url):
            return [dict(path=mast3r.FILENAME,type='file',size=len(data),lfs={'oid':digest})] if '/tree/' in url else {'sha':'a'*40}
        with tempfile.TemporaryDirectory() as directory, patch.object(mast3r,'EXPECTED_BYTES',len(data)), patch.object(mast3r.subprocess,'run') as run:
            source = Path(directory)/'source.rrd'
            source.write_bytes(data)
            run.return_value = SimpleNamespace(returncode=0,stdout='num_chunks = 0\n',stderr='ERROR old recording unsupported')
            report = mast3r.inventory(source,Path('/mock/rerun'),fetch=fetch)
            self.assertTrue(report['source_verified'])
            self.assertFalse(report['inspection_successful'])
            self.assertEqual(report['status'],'source_verified_rights_and_decode_blocked')
            self.assertIn('ERROR',report['rrd_inspection']['stats']['stderr'])

    def test_explicit_review_download_checks_hash_and_keeps_rights_block(self):
        data = b'RRF2' + b'bounded recording fixture'
        report = dict(source_bytes=len(data),source_sha256=hashlib.sha256(data).hexdigest(),source_url='https://example.invalid/pinned.rrd',redistribution_blocked=True)
        with tempfile.TemporaryDirectory() as directory, patch.object(mast3r.shutil, 'disk_usage') as usage:
            usage.return_value.free = 100*1024**3
            target = Path(directory)/'recording.rrd'
            mast3r.acquire(report,target,opener=lambda *args,**kwargs: io.BytesIO(data))
            self.assertEqual(target.read_bytes(),data)
            self.assertTrue(report['redistribution_blocked'])
            self.assertFalse(target.with_name(target.name+'.part').exists())
            wrong = dict(report,source_sha256='0'*64)
            with self.assertRaisesRegex(ValueError, 'SHA-256'):
                mast3r.acquire(wrong,Path(directory)/'wrong.rrd',opener=lambda *args,**kwargs: io.BytesIO(data))
            self.assertFalse((Path(directory)/'wrong.rrd').exists())

    def test_metadata_is_pinned_and_rights_blocker_survives(self):
        revision, digest = 'a'*40, 'b'*64
        def fetch(url):
            if '/tree/' in url:
                self.assertIn(revision, url)
                return [dict(path=mast3r.FILENAME, type='file', size=mast3r.EXPECTED_BYTES, lfs={'oid':digest})]
            return {'sha':revision, 'cardData':{'license':'apache-2.0'}}
        report = mast3r.inventory(fetch=fetch)
        self.assertTrue(report['redistribution_blocked'])
        self.assertFalse(report['source_verified'])
        self.assertEqual(report['source_sha256'], digest)
        self.assertIn(revision, report['source_url'])


if __name__ == '__main__':
    unittest.main()
