"""Qualification of real metric data and source clocks, not authored geometry."""
import importlib.util
import io
import json
from pathlib import Path
import sys
import unittest
from unittest.mock import patch
import tempfile

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'scripts'))
import selection_hanoi as hanoi


def source_intrinsics():
    values = dict(zip(('fx', 'fy', 'cx', 'cy'), (v * 2 for v in hanoi.SIDE_INTRINSICS)))
    return dict(width=1280, height=720, **values)


@unittest.skipUnless(importlib.util.find_spec('numpy') and importlib.util.find_spec('PIL'), 'scientific source reader required')
class HanoiSourceTests(unittest.TestCase):
    def test_metric_depth_preserves_original_sampled_values_including_invalids(self):
        import numpy as np
        from PIL import Image
        depth = (np.arange(720 * 1280, dtype=np.uint32) % 65536).astype(np.uint16).reshape(720, 1280, 1)
        depth[0, 0, 0] = 0
        original = io.BytesIO()
        np.save(original, depth)
        decoded = np.asarray(Image.open(io.BytesIO(hanoi.encode_depth(original.getvalue()))))
        self.assertEqual(decoded.shape, (360, 640))
        np.testing.assert_array_equal(decoded, depth[::2, ::2, 0])
        invalid = io.BytesIO()
        np.save(invalid, depth.astype(np.uint8))
        with self.assertRaisesRegex(ValueError, 'uint16'):
            hanoi.encode_depth(invalid.getvalue())

    def test_exact_subsampling_retains_calibrated_rays(self):
        # The SDK uses integer source pixel coordinates, without a half-pixel
        # offset. Sampling original pixel2u with K/2 must produce the same ray.
        fx, cx, depth = 1033.7762451171875, 632.91259765625, .713
        for u in (0, 91, 316, 639):
            self.assertAlmostEqual((2 * u - cx) * depth / fx, (u - cx / 2) * depth / (fx / 2), places=14)

    def test_render_validity_mask_preserves_boundary_metric_values(self):
        import numpy as np
        from PIL import Image
        depth = np.zeros((360, 640), np.uint16)
        depth[0, :7] = [0, 49, 50, 713, 2000, 2001, 65535]
        source = io.BytesIO(); Image.fromarray(depth).save(source, format='PNG')
        actual = np.asarray(Image.open(io.BytesIO(hanoi.render_depth_png(source.getvalue(), crop_workbench=False))))
        self.assertEqual(actual[0, :7].tolist(), [0, 0, 50, 713, 2000, 0, 0])

    def test_endpoint_and_camera_clock_policy_preserve_actual_samples(self):
        self.assertEqual(len(hanoi.INDICES), 1030)
        self.assertEqual(hanoi.INDICES[-2:], (3084, 3086))
        self.assertEqual(hanoi.recording_tick(1720000000.0333333, 1720000000.), 33333302)
        self.assertNotEqual(hanoi.recording_tick(1.04, 1), hanoi.recording_tick(1.03, 1))

    def test_source_validation_rejects_nonmetric_or_nonmonotonic_capture(self):
        import numpy as np
        metadata = dict(num_frames=3087, depth_unit='mm', depth_dtype='uint16',
                        intrinsics_side=source_intrinsics())
        times = np.tile(np.arange(3087)[:, None] / 30, (1, 3))
        states = np.zeros((3087, 13))
        hanoi.validate_metadata(metadata, times, states)
        times[8, 1] = times[7, 1] - 1
        with self.assertRaisesRegex(ValueError, 'clocks'):
            hanoi.validate_metadata(metadata, times, states)
        metadata['depth_unit'] = 'unknown'
        with self.assertRaisesRegex(ValueError, 'metric'):
            hanoi.validate_metadata(metadata, times, states)

    @unittest.skipUnless(importlib.util.find_spec('rerun'), 'actual SDK required')
    def test_actual_sdk_metric_replay_fidelity_detects_modified_state(self):
        import numpy as np
        from PIL import Image
        def npy(value):
            stream = io.BytesIO(); np.save(stream, value); return stream.getvalue()
        rgb = io.BytesIO(); Image.new('RGB', (1280, 720), (140, 80, 20)).save(rgb, format='PNG')
        clocks = np.tile(np.arange(6)[:, None] / 30 + 100, (1, 3))
        clocks[:, 1] -= .006
        clocks[:, 2] -= .025
        sources = {'metadata.json': json.dumps(dict(num_frames=6, duration_s=.2, depth_unit='mm', depth_dtype='uint16',
                   intrinsics_side=source_intrinsics())).encode(),
                   'timestamps.npy': npy(clocks),
                   'robot_states.npy': npy(np.arange(78, dtype=float).reshape(6, 13)), 'README.md': b'CC BY4.0 fixture'}
        depth = npy(np.full((720, 1280, 1), 713, np.uint16))
        def source(path, episode=True, limit=None):
            return sources.get(path, depth if path.endswith('.npy') else rgb.getvalue())
        with tempfile.TemporaryDirectory() as directory, patch.object(hanoi, 'FRAME_COUNT', 6), patch.object(hanoi, 'INDICES', (0, 3, 5)), patch.object(hanoi, 'reserve'), patch.object(hanoi, 'fetch', side_effect=source):
            root = Path(directory) / 'prepared'
            recording = Path(directory) / 'source.rrd'
            acquisition = hanoi.acquire(root, workers=1)
            objects = {original['url'].split('/' + hanoi.REVISION + '/', 1)[1]:
                       dict(bytes=original['bytes'], sha256=original['sha256'])
                       for frame in acquisition['frames'] for original in frame['original'].values()}
            hanoi.write_json(root / 'source-pins.json', dict(revision=hanoi.REVISION, objects=objects))
            manifest = hanoi.convert(root, recording)
            self.assertEqual(manifest['initial_cursor_ns'], 0)
            result = hanoi.verify(root, recording, Path(directory) / 'proof.json')
            self.assertTrue(result['passed'])
            self.assertEqual(result['verified_images'], dict(side=3, depth=3, wrist=3))
            state_file = root / 'robot_states.npy'
            changed = np.load(state_file); changed[3, 6] += .1; np.save(state_file, changed)
            with self.assertRaisesRegex(ValueError, 'hash changed'):
                hanoi.verify(root, recording, Path(directory) / 'proof-corrupt.json')


if __name__ == '__main__':
    unittest.main()
