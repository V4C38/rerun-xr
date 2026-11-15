"""Source acquisition and temporal honesty gates, using explicit synthetic data."""
import importlib.util
import io
import json
from pathlib import Path
from contextlib import closing
import sqlite3
import sys
from types import SimpleNamespace
import tarfile
import tempfile
import unittest
from unittest.mock import patch
from contextlib import redirect_stderr
import urllib.error

SPEC = importlib.util.spec_from_file_location('selection_dimos', Path(__file__).resolve().parents[1] / 'scripts/selection_dimos.py')
m = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(m)


class SelectionDimosTests(unittest.TestCase):
    def fixture(self, path):
        with closing(sqlite3.connect(path)) as db, db:
            db.execute('CREATE TABLE _streams(name TEXT,config TEXT)')
            for name, times in [('lidar', (100, 200, 300)), ('odom', (110, 200, 290)), ('color_image', (120, 200, 280))]:
                db.execute('INSERT INTO _streams VALUES (?,?)', (name, '{}'))
                db.execute(f'CREATE TABLE {name}(ts REAL, value BLOB)')
                db.executemany(f'INSERT INTO {name} VALUES (?,?)', ((t, b'original') for t in times))

    def test_optical_pose_comes_from_the_image_row_and_rejects_missing_data(self):
        row = [17,123,b'jpeg',1,2,3,0,0,0,1]
        self.assertEqual(m.recorded_camera_pose(row),([1,2,3],[0,0,0,1]))
        for values in [[None,2,3,0,0,0,1],[1,2,3,0,0,0,0],[1,2,3,float('nan'),0,0,1]]:
            with self.assertRaises(ValueError):m.recorded_camera_pose(row[:3]+values)

    def test_height_colors_are_stable_across_temporal_cloud_bounds(self):
        try:import numpy as np
        except ImportError:self.skipTest('numpy installed in source-export environment')
        shared = np.array([[0,0,.5]])
        first = m.height_turbo(np.vstack([shared,[[0,0,-10]]]))[0]
        second = m.height_turbo(np.vstack([shared,[[0,0,50]]]))[0]
        self.assertTrue(np.array_equal(first,second))
        ramp=m.height_turbo(np.array([[0,0,z] for z in [-.5,0,.5,1,1.5]]))
        self.assertEqual(len(set(map(tuple,ramp))),5)
        self.assertGreater(int(ramp.max())-int(ramp.min()),180)

    @unittest.skipUnless(importlib.util.find_spec('numpy'), 'numpy is an export-only dependency')
    def test_prior_grayscale_is_fixed_and_live_remains_colored(self):
        import numpy as np
        points=np.array([[0,0,z] for z in [-.5,0,.5,1,1.5]])
        gray=m.height_grayscale(points)
        self.assertTrue(np.all(gray[:,0]==gray[:,1]))
        self.assertTrue(np.all(gray[:,1]==gray[:,2]))
        self.assertTrue(np.all(np.diff(gray[:,0].astype(int))>0))
        self.assertFalse(np.array_equal(gray,m.height_turbo(points)))

    @unittest.skipUnless(importlib.util.find_spec('numpy'), 'numpy is an export-only dependency')
    def test_floor_coverage_closes_only_bounded_gaps_and_breaks_trajectory(self):
        # A short supported gap closes; the larger central space stays empty.
        points=[[x+.01,.01,-.1] for x in [0,.2,.6,.7]]
        points += [[.41,.01,1.0]]  # A wall/ceiling return cannot admit floor.
        coverage=m.FloorCoverage(points)
        self.assertIn((1,0),coverage.cells)
        self.assertNotIn((4,0),coverage.cells)
        motion=[[i,x,.01,.3] for i,x in enumerate([.01,.11,.21,.41,.61,.71])]
        strips=coverage.strips(motion)
        self.assertEqual([len(s) for s in strips],[3,2])
        # Even two admitted endpoints cannot bridge unsupported middle cells.
        self.assertFalse(coverage.supports_segment([.21,.01,.3],[.61,.01,.3]))
        with self.assertRaises(ValueError):m.FloorCoverage(points,max_gap_m=.31)
        corner=m.FloorCoverage([[.01,.01,-.1],[.11,.11,-.1]],max_gap_m=0)
        self.assertFalse(corner.supports_segment([.099,.01,.3],[.101,.199,.3]))


    def test_inventory_preserves_bytes_and_creates_no_sidecars(self):
        with tempfile.TemporaryDirectory() as d:
            path = Path(d) / 'source.db'
            self.fixture(path)
            original = path.read_bytes()
            report = m.inventory(path)
            self.assertEqual(path.read_bytes(), original)
            self.assertEqual(sorted(p.name for p in Path(d).iterdir()), ['source.db'])
            self.assertEqual(next(s for s in report['streams'] if s['name'] == 'lidar')['duration_seconds'], 200)
            self.assertEqual(report['rendering'], 'not_run')
            crop = m.crop_plan(report, 40)
            self.assertEqual((crop['start_ts'], crop['end_ts']), (232, 272))
            self.assertEqual(crop['warmup_start_ts'], 100)
            self.assertEqual(crop['camera_calibration'], 'unverified; do not color-project LiDAR or invent pinholes')

    def test_active_wal_rejected(self):
        with tempfile.TemporaryDirectory() as d:
            path = Path(d) / 'source.db'
            self.fixture(path)
            Path(str(path) + '-wal').write_bytes(b'active')
            with self.assertRaisesRegex(ValueError, 'quiescent'):
                m.inventory(path)

    def test_short_clip_and_no_overlap(self):
        report = dict(streams=[dict(name=n, count=2, first_ts=1, last_ts=3) for n in ['lidar', 'odom']])
        self.assertEqual(m.crop_plan(report, 40)['duration_seconds'], 2)
        report['streams'][1]['first_ts'] = 4
        with self.assertRaisesRegex(ValueError, 'common'):
            m.crop_plan(report)
        for duration in (0, -1, float('nan')):
            with self.assertRaises(ValueError): m.crop_plan(report, duration)

    def test_missing_geometry_rejected(self):
        with self.assertRaisesRegex(ValueError, 'LiDAR/odometry'):
            m.crop_plan(dict(streams=[]))

    def test_future_and_reverse_data_rejected_atomically(self):
        a = m.PriorScanAccumulator()
        a.add(10, [(1, 2, 3)], frame='recorded_world', cursor=10)
        for ts, cursor, frame in [(11, 10, 'recorded_world'), (9, 10, 'recorded_world'), (11, 11, 'sensor')]:
            with self.assertRaises(ValueError): a.add(ts, [(9, 9, 9)], frame=frame, cursor=cursor)
        with self.assertRaises(ValueError): a.snapshot(9)
        self.assertEqual(a.snapshot(10), [(1, 2, 3)])

    def test_mature_map_retains_only_original_bounded_points(self):
        a = m.PriorScanAccumulator(voxel_m=1, max_points=2)
        a.add(1, [(0.1, 0.1, 0.1), (1.1, 0, 0)], frame='recorded_world', cursor=1)
        a.add(2, [(0.2, 0.2, 0.2)], frame='recorded_world', cursor=2)
        self.assertEqual(a.snapshot(2), [(1.1, 0, 0), (0.2, 0.2, 0.2)])
        a.add(3, [(2.1, 0, 0)], frame='recorded_world', cursor=3)
        self.assertEqual(a.snapshot(3), [(0.2, 0.2, 0.2), (2.1, 0, 0)])
        with self.assertRaises(ValueError): a.add(4, [(3, 0, 0), (float('nan'), 0, 0)], frame='recorded_world', cursor=4)
        self.assertEqual(a.last_ts, 3)
        self.assertEqual(len(a.snapshot(3)), 2)

    def test_probe_never_reads_large_source(self):
        source = m.SOURCES['hongkong']
        class Response(io.BytesIO):
            status = 206
            headers = {'Content-Range': f'bytes 0-4095/{source["archive_bytes"]}'}
            def read(self, n=-1):
                assert n == 4096
                return b'\x1f\x8b' + b'x'*4094
        def opener(req, timeout):
            self.assertEqual(req.headers['Range'], 'bytes=0-4095')
            return Response()
        self.assertTrue(m.probe('hongkong', opener)['available'])
        def absent(req, timeout): raise urllib.error.HTTPError(req.full_url, 404, 'missing', {}, None)
        report = m.probe('mid360', absent)
        self.assertFalse(report['available'])
        self.assertEqual(report['http_status'], 404)

    def test_server_ignoring_range_is_not_verified(self):
        class Response(io.BytesIO):
            status = 200
            headers = {}
        self.assertFalse(m.probe('hongkong', lambda *a, **k: Response(b'\x1f\x8b'))['available'])

    def test_official_lfs_resolver_identity_and_secret_redaction(self):
        source = m.SOURCES['mid360']
        obj = dict(oid=source['sha256'], size=source['archive_bytes'],
                   actions={'download': {'href': 'https://objects.example/data?secret=TOKEN', 'header': {'Authorization': 'TOKEN'}}})
        class Response(io.BytesIO):
            status = 200
        requests = []
        def opener(req, timeout):
            requests.append(req)
            self.assertEqual(req.get_method(), 'POST')
            body = json.loads(req.data)
            self.assertEqual(body['operation'], 'download')
            self.assertEqual(body['objects'], [{'oid': source['sha256'], 'size': source['archive_bytes']}])
            return Response(json.dumps({'objects': [obj]}).encode())
        result = m.resolve_lfs('mid360', opener)
        self.assertTrue(result['resolvable'])
        self.assertEqual(result['download_host'], 'objects.example')
        self.assertNotIn('TOKEN', json.dumps(result))
        self.assertEqual(len(requests), 1)  # No payload request.
        obj['oid'] = 'wrong'
        self.assertFalse(m.resolve_lfs('mid360', opener)['resolvable'])
        obj['oid'] = source['sha256']
        obj['actions']['download']['href'] = 'http://objects.example/data'
        self.assertFalse(m.resolve_lfs('mid360', opener)['resolvable'])
        obj['actions']['download']['href'] = 'https://user:TOKEN@objects.example/data'
        self.assertFalse(m.resolve_lfs('mid360', opener)['resolvable'])

    def test_official_lfs_object_error_and_oversize_metadata(self):
        source = m.SOURCES['mid360']
        class Response(io.BytesIO):
            status = 200
        data = {'objects': [dict(oid=source['sha256'], size=source['archive_bytes'], error={'code': 404, 'message': 'secret=TOKEN'})]}
        result = m.resolve_lfs('mid360', lambda *a, **k: Response(json.dumps(data).encode()))
        self.assertFalse(result['resolvable'])
        self.assertEqual(result['object_error_code'], 404)
        self.assertNotIn('TOKEN', json.dumps(result))
        result = m.resolve_lfs('mid360', lambda *a, **k: Response(b'x' * 65537))
        self.assertFalse(result['resolvable'])

    @unittest.skipUnless(importlib.util.find_spec('numpy'), 'numpy is an export-only dependency')
    def test_original_cloud_decode_honors_big_endian_and_row_padding(self):
        import numpy as np
        import struct
        data = struct.pack('>fff', 1, 2, 3) + b'PAD!' + struct.pack('>fff', 4, 5, 6) + b'PAD!'
        fields = [SimpleNamespace(name=n,offset=i*4,datatype=7,count=1) for i,n in enumerate('xyz')]
        msg = SimpleNamespace(fields=fields,height=2,width=1,point_step=12,row_step=16,data=data,is_bigendian=True)
        np.testing.assert_array_equal(m.decode_cloud(msg), [[1,2,3],[4,5,6]])
        msg.fields[1].offset = 20
        with self.assertRaises(ValueError): m.decode_cloud(msg)

    @unittest.skipUnless(importlib.util.find_spec('numpy'), 'numpy is an export-only dependency')
    def test_original_cloud_rejects_truncated_payload(self):
        fields = [SimpleNamespace(name=n,offset=i*4,datatype=7,count=1) for i,n in enumerate('xyz')]
        msg = SimpleNamespace(fields=fields,height=1,width=2,point_step=12,row_step=24,data=b'x'*12,is_bigendian=False)
        with self.assertRaisesRegex(ValueError, 'dimensions'):
            m.decode_cloud(msg)

    def test_report_cannot_overwrite_original_source_or_rrd(self):
        for args in [
            ['tool','--output','same.db','export','same.db','--rrd','new.rrd'],
            ['tool','--output','same.rrd','verify-export','source.db','--rrd','same.rrd'],
        ]:
            with patch.object(sys,'argv',args), redirect_stderr(io.StringIO()):
                with self.assertRaises(SystemExit) as error: m.main()
                self.assertEqual(error.exception.code,2)

    def test_tar_traversal_and_extra_members_rejected(self):
        for names in [['../source.db'], ['source.db', 'extra'], ['source.db']]:
            with tempfile.TemporaryDirectory() as d:
                archive = Path(d) / 'source.tar.gz'
                with tarfile.open(archive, 'w:gz') as tar:
                    for name in names:
                        data = b'SQLite format 3\0' + b'x'*50
                        info = tarfile.TarInfo(name);info.size = len(data)
                        tar.addfile(info, io.BytesIO(data))
                output = Path(d) / 'source.db'
                spec = dict(name='source.db', unpacked_limit=100)
                if len(names) == 1 and names[0] == 'source.db':
                    m.extract_archive(archive, output, spec)
                    self.assertTrue(output.exists())
                else:
                    with self.assertRaises(ValueError):m.extract_archive(archive, output, spec)
                    self.assertFalse(output.exists())
                self.assertFalse(Path(str(output)+'.part').exists())


if __name__ == '__main__':
    unittest.main()
