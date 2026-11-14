"""Manipulation acquisition integrity and original sample/geometry policies."""
import contextlib
import importlib.util
import io
import json
from pathlib import Path
import re
import sys
import tarfile
import tempfile
import threading
import unittest
from unittest.mock import patch
import zipfile
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'scripts'))
import selection_aist as aist
import selection_hocap as hocap


@contextlib.contextmanager
def range_server(data, mode='range'):
    class Handler(BaseHTTPRequestHandler):
        def log_message(self, *_): pass
        def do_HEAD(self):
            self.send_response(200)
            self.send_header('Content-Length', str(len(data)))
            self.send_header('ETag', 'original')
            self.end_headers()
        def do_GET(self):
            start, stop = map(int, re.fullmatch(r'bytes=(\d+)-(\d+)', self.headers['Range']).groups())
            payload = data[start:stop + 1]
            self.send_response(200 if mode == 'ignores-range' else 206)
            self.send_header('Content-Range', f'bytes {start}-{stop}/{len(data)}')
            self.send_header('Content-Length', str(len(payload)))
            self.send_header('ETag', 'changed' if mode == 'changed' else 'original')
            self.end_headers()
            self.wfile.write(payload)
    server = ThreadingHTTPServer(('127.0.0.1', 0), Handler)
    thread = threading.Thread(target=server.serve_forever, daemon=True)
    thread.start()
    try: yield f'http://127.0.0.1:{server.server_port}/source.zip'
    finally:
        server.shutdown()
        server.server_close()
        thread.join()


class RangeExtractionTests(unittest.TestCase):
    def archive(self):
        out = io.BytesIO()
        with zipfile.ZipFile(out, 'w', compression=zipfile.ZIP_DEFLATED) as z:
            z.writestr('unrelated.bin', b'Not selected' * 100)
            with z.open(aist.AIST_MEMBER, 'w', force_zip64=True) as f:
                f.write(b'Original selected episode')
        return out.getvalue()

    def test_remote_selective_zip64_member_and_receipt(self):
        data = self.archive()
        with range_server(data) as url, tempfile.TemporaryDirectory() as directory:
            remote = aist.HttpRangeFile(url, expected_size=len(data), block_size=64, budget=10000)
            members = aist.member_inventory(remote)
            self.assertEqual(len(members), 2)
            output = Path(directory) / 'episode.hdf5'
            with patch.object(aist, 'require_space', return_value=100 * 1024**3):
                receipt = aist.extract_episode(remote, output)
                self.assertEqual(output.read_bytes(), b'Original selected episode')
                self.assertEqual(receipt['sha256'], aist.digest(output))
                self.assertFalse((Path(directory) / 'unrelated.bin').exists())
                with self.assertRaisesRegex(ValueError, 'replace'):
                    aist.extract_episode(remote, output)

    def test_changed_server_and_range_fallback_rejected(self):
        for mode in ('changed', 'ignores-range'):
            with self.subTest(mode=mode), range_server(b'x' * 100, mode) as url:
                with self.assertRaises(ValueError):
                    aist.HttpRangeFile(url, block_size=10).read(1)

    def test_budget_and_source_length_are_enforced(self):
        with range_server(b'0123456789' * 10) as url:
            with self.assertRaisesRegex(ValueError, 'length'):
                aist.HttpRangeFile(url, expected_size=101)
            with self.assertRaisesRegex(ValueError, 'budget'):
                aist.HttpRangeFile(url, budget=9, block_size=10).read(1)

    def test_crc_failure_cleans_partial(self):
        out = io.BytesIO()
        with zipfile.ZipFile(out, 'w', compression=zipfile.ZIP_STORED) as z:
            z.writestr(aist.AIST_MEMBER, b'Integrity payload')
        data = out.getvalue().replace(b'Integrity payload', b'Corrupted payload')
        with tempfile.TemporaryDirectory() as directory, patch.object(aist, 'require_space', return_value=100 * 1024**3):
            output = Path(directory) / 'episode.hdf5'
            with self.assertRaises(zipfile.BadZipFile):
                aist.extract_episode(io.BytesIO(data), output)
            self.assertEqual(list(Path(directory).iterdir()), [])

    def test_only_known_jpeg_padding_is_removed(self):
        jpeg = b'\xff\xd8original\xff\xd9'
        self.assertEqual(aist.jpeg_payload(jpeg + b'\x00' * 20), jpeg)
        with self.assertRaises(ValueError): aist.jpeg_payload(jpeg + b'second-payload')
        with self.assertRaises(ValueError): aist.jpeg_payload(b'not JPEG')


class HOCapArchiveTests(unittest.TestCase):
    def test_flattened_sources_keep_frame_identity_and_calibration(self):
        self.assertEqual(hocap.normalized_member('037522251142-000123.depth.png', 'images'),
                         Path(hocap.SEQUENCE) / '037522251142/depth_000123.png')
        self.assertEqual(hocap.normalized_member('extrinsics.extrinsics_20231014.yaml', 'calibration'),
                         Path('calibration/extrinsics/extrinsics_20231014.yaml'))
        self.assertEqual(hocap.normalized_member('subject_5-20231027_113202.meta.yaml', 'labels'),
                         Path(hocap.SEQUENCE) / 'meta.yaml')
        self.assertIsNone(hocap.normalized_member('subject_1-20231025_165502.meta.yaml', 'labels'))
        for name in ('../escape', '/absolute', 'camera/../../escape', 'camera\\escape'):
            with self.assertRaises(ValueError): hocap.normalized_member(name, 'images')

    def test_unpack_retains_only_selected_sequence_and_refuses_links(self):
        with tempfile.TemporaryDirectory() as directory:
            archive = Path(directory) / 'labels.tar'
            with tarfile.open(archive, 'w') as t:
                for name, value in [('subject_5-20231027_113202.meta.yaml', b'original'),
                                    ('subject_1-20231025_165502.meta.yaml', b'unselected')]:
                    member = tarfile.TarInfo(name)
                    member.size = len(value)
                    t.addfile(member, io.BytesIO(value))
            with patch.object(hocap, 'require_space', return_value=100 * 1024**3):
                report = hocap.unpack(archive, 'labels', Path(directory) / 'raw', verify_pin=False)
            self.assertEqual(len(report['files']), 1)
            self.assertEqual((Path(directory) / 'raw' / hocap.SEQUENCE / 'meta.yaml').read_bytes(), b'original')
            with tarfile.open(archive, 'w') as t:
                member = tarfile.TarInfo(hocap.SEQUENCE + '/meta.yaml')
                member.type, member.linkname = tarfile.SYMTYPE, '/outside'
                t.addfile(member)
            with self.assertRaisesRegex(ValueError, 'links'):
                hocap.unpack(archive, 'labels', Path(directory) / 'other', verify_pin=False)

    def test_source_artifacts_are_immutable_and_models_excluded(self):
        self.assertIn(hocap.REVISION, hocap.artifact_url('images'))
        with self.assertRaisesRegex(ValueError, 'Models'):
            hocap.unpack('missing.tar', 'models', '.')
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / hocap.ARTIFACTS['images'][0]
            path.write_bytes(b'wrong source')
            with self.assertRaisesRegex(ValueError, 'pinned'):
                hocap.acquire('images', directory)


@unittest.skipUnless(importlib.util.find_spec('h5py'), 'h5py required for real HDF5 inventory')
class AISTHdf5Tests(unittest.TestCase):
    def test_uint8_depth_never_promises_metric_3d_and_clock_is_original_index(self):
        import h5py
        import numpy as np
        with tempfile.TemporaryDirectory() as directory:
            source = Path(directory) / 'episode_23.hdf5'
            with h5py.File(source, 'w') as f:
                f.attrs['frame_rate'] = 50
                f.attrs['sim'] = False
                f.create_dataset('observations/qpos', data=np.zeros((1000, 14), np.float32))
                for cam in aist.CAMERAS:
                    f.create_dataset('observations/images/' + cam, shape=(1000, 10), dtype='uint8')
                for cam in ('dcam_high', 'dcam_low'):
                    f.create_dataset('observations/depth/' + cam, shape=(1000, 2, 2), dtype='uint8')
            report = aist.inventory_episode(source)
            self.assertEqual(report['nominal_duration_seconds'], 20)
            self.assertFalse(report['timeline']['sensor_timestamps_available'])
            self.assertFalse(report['timeline']['derived_playback']['sensor_timestamps'])
            self.assertEqual(aist.nominal_time_ns(999, 50), 19_980_000_000)
            self.assertEqual(report['datasets']['observations/depth/dcam_high']['dtype'], 'uint8')
            self.assertIn('never backprojected', report['depth_policy'])
            self.assertEqual(report['sha256'], aist.digest(source))

    @unittest.skipUnless(importlib.util.find_spec('rerun'), 'Rerun SDK required')
    def test_actual_sdk_conversion_preserves_selected_indices_and_failed_outputs_are_removed(self):
        import h5py
        import numpy as np
        from PIL import Image
        import rerun as rr
        rr.set_strict_mode(True)
        with tempfile.TemporaryDirectory() as directory:
            source, output = Path(directory) / 'original.hdf5', Path(directory) / 'selected.rrd'
            image = io.BytesIO()
            Image.new('RGB', (8, 8), (5, 10, 20)).save(image, format='JPEG')
            pixels = np.frombuffer(image.getvalue() + b'\x00' * 16, dtype='uint8')
            with h5py.File(source, 'w') as f:
                f.attrs['frame_rate'] = 50
                f.create_dataset('observations/qpos', data=np.arange(42, dtype=np.float32).reshape(3, 14))
                for cam in aist.CAMERAS:
                    f.create_dataset('observations/images/' + cam, data=np.stack([pixels] * 3))
                for cam in ('dcam_high', 'dcam_low'):
                    f.create_dataset('observations/depth/' + cam, data=np.arange(192, dtype='uint8').reshape(3, 8, 8))
            source_sha = aist.digest(source)
            report = aist.convert_episode(source, output, start=1, stop=3)
            self.assertGreater(output.stat().st_size, 1000)
            self.assertEqual(report['source_selection'], dict(start=1, stop_exclusive=3, step=1))
            self.assertEqual(source_sha, aist.digest(source))
            self.assertEqual(report['output_sha256'], aist.digest(output))
            verification = aist.verify_rrd(source, output, start=1, stop=3)
            self.assertEqual(verification['compared_samples'], 40)
            self.assertFalse(verification['depth_metric'])
            self.assertTrue(verification['nominal_time']['verified'])
            self.assertEqual(verification['nominal_time']['declared_rate'], 50)
            with self.assertRaisesRegex(ValueError, 'missing'):
                aist.verify_rrd(source, output, start=0, stop=3)
            # Malformed camera payload fails after opening the sink: no runnable-looking RRD is retained.
            with h5py.File(source, 'a') as f:
                f['observations/images/cam_high'][1] = np.zeros_like(pixels)
            failed = Path(directory) / 'failed.rrd'
            with self.assertRaisesRegex(ValueError, 'JPEG'):
                aist.convert_episode(source, failed, start=1, stop=3)
            self.assertFalse(failed.exists())
            self.assertFalse(failed.with_name('failed.rrd.part').exists())


@unittest.skipUnless(importlib.util.find_spec('yaml') and importlib.util.find_spec('numpy'), 'numpy and PyYAML required')
class HOCapCalibrationTests(unittest.TestCase):
    @unittest.skipUnless(sys.platform == 'darwin' and importlib.util.find_spec('rerun'), 'APFS and SDK required')
    def test_append_variant_preserves_sensor_prefix_store_and_original_rows(self):
        import rerun as rr
        from rerun.chunk import RrdReader
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            source, variant = root / 'original.rrd', root / 'rgb-variant.rrd'
            recording = rr.RecordingStream('hocap-variant-preservation-fixture')
            recording.save(str(source)); recording.set_time('frame_index', sequence=45)
            recording.log('/world/workbench/points', rr.Points3D([[.1, .2, .3]], colors=[[10, 20, 30]]))
            recording.flush(); recording.disconnect()
            original_bytes = source.read_bytes()
            def rows(path):
                return {row.hex() for chunk in RrdReader(path).stream()
                        for row in chunk.to_record_batch().column('rerun.controls.RowId').to_pylist()}
            original_rows = rows(source)
            with patch.object(hocap, 'require_space', return_value=100 * 1024**3):
                proof = hocap.append_variant(source, variant)
            self.assertEqual(source.read_bytes(), original_bytes)
            self.assertEqual(variant.read_bytes()[:len(original_bytes)], original_bytes)
            self.assertTrue(proof['original_rowids_preserved'])
            self.assertFalse(proof['depth_panels_in_blueprint'])
            self.assertEqual(rows(source), original_rows)
            overlay = Path(proof['overlay'])
            self.assertFalse(set(RrdReader(overlay).recordings()) - set(RrdReader(source).recordings()))
            self.assertGreater(len(RrdReader(overlay).blueprints()), 0)
            self.assertFalse(proof['python_sdk_concatenated_reader_supported'])

    def test_table_cloud_uses_metric_depth_and_rejects_zeros_and_outside_table(self):
        import numpy as np
        camera = dict(intrinsics={'color': dict(fx=10, fy=10, ppx=0, ppy=0)}, camera_to_world=np.eye(4).tolist())
        depth = np.array([[500, 0], [700, 2000]], dtype=np.uint16)
        colors = np.array([[[10, 20, 30], [1, 2, 3]], [[40, 50, 60], [4, 5, 6]]], dtype=np.uint8)
        points, rgb = hocap.table_cloud(depth, colors, camera, stride=1)
        np.testing.assert_allclose(points, [[0, 0, .5], [0, .07, .7]], atol=1e-7)
        self.assertEqual(rgb.tolist(), [[10, 20, 30], [40, 50, 60]])

    def test_tag1_inverse_not_camera_view_matrix(self):
        import numpy as np
        import yaml
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            (root / 'calibration/extrinsics').mkdir(parents=True)
            (root / 'calibration/intrinsics').mkdir()
            tag = np.eye(4); tag[:3, 3] = [2, 3, 4]
            camera = np.eye(4); camera[:3, 3] = [4, 8, 10]
            ext = {'extrinsics': {'tag_1': tag[:3].reshape(-1).tolist(), '037522251142': camera[:3].reshape(-1).tolist()}}
            (root / 'calibration/extrinsics/test.yaml').write_text(yaml.safe_dump(ext))
            (root / 'calibration/intrinsics/037522251142.yaml').write_text(yaml.safe_dump({'color': {'fx': 100, 'fy': 101}}))
            result = hocap.calibration(root, {'extrinsics': 'test.yaml', 'realsense': {'serials': ['037522251142']}})
            transform = np.asarray(result['037522251142']['camera_to_world'])
            np.testing.assert_allclose(transform[:3, 3], [2, 5, 6])
            self.assertEqual(transform[3].tolist(), [0, 0, 0, 1])

    @unittest.skipUnless(importlib.util.find_spec('rerun') and importlib.util.find_spec('PIL'), 'Rerun/Pillow required')
    def test_actual_sdk_rgbd_conversion_and_missing_frame_rejection(self):
        import numpy as np
        import yaml
        from PIL import Image
        import rerun as rr
        rr.set_strict_mode(True)
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            serial = '037522251142'
            sequence = root / hocap.SEQUENCE
            (sequence / serial).mkdir(parents=True)
            (root / 'calibration/extrinsics').mkdir(parents=True)
            (root / 'calibration/intrinsics').mkdir()
            matrix = np.eye(4)[:3].reshape(-1).tolist()
            (root / 'calibration/extrinsics/test.yaml').write_text(yaml.safe_dump({'extrinsics': {'tag_1': matrix, serial: matrix}}))
            intr = dict(fx=100, fy=101, ppx=3.5, ppy=3.5, width=8, height=8)
            (root / 'calibration/intrinsics' / (serial + '.yaml')).write_text(yaml.safe_dump({'color': intr}))
            meta = dict(subject_id='subject_5', num_frames=2, extrinsics='test.yaml', realsense=dict(serials=[serial], width=8, height=8))
            (sequence / 'meta.yaml').write_text(yaml.safe_dump(meta))
            for index in range(2):
                Image.new('RGB', (8, 8), (20, 40, 60)).save(sequence / serial / f'color_{index:06d}.jpg')
                Image.fromarray(np.full((8, 8), 1234 + index, dtype=np.uint16)).save(sequence / serial / f'depth_{index:06d}.png')
            report = hocap.convert(root, root / 'result.rrd')
            self.assertEqual(report['depth']['meter'], 1000)
            self.assertEqual(report['timeline']['fps'], None)
            self.assertFalse(report['timeline']['sensor_timestamps_available'])
            self.assertEqual(report['streams'][serial + '/depth']['samples'], 2)
            proof = hocap.verify_rrd(root, root / 'result.rrd')
            self.assertEqual(proof['original_payload_samples'], 4)
            self.assertEqual(proof['derived_cloud_frames'], 2)
            Image.fromarray(np.full((8, 8), 123, dtype=np.uint8)).save(sequence / serial / 'depth_000001.png')
            failed = root / 'failed.rrd'
            with self.assertRaisesRegex(ValueError, 'Invalid original depth'):
                hocap.convert(root, failed)
            self.assertFalse(failed.exists())
            self.assertFalse(failed.with_name('failed.rrd.part').exists())
            (sequence / serial / 'depth_000001.png').unlink()
            with self.assertRaisesRegex(ValueError, 'Missing'):
                hocap.inventory(root)


if __name__ == '__main__':
    unittest.main()
