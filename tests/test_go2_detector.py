"""Actual installed fiducial helper + synthetic camera projection regressions.
Run with the configured DimOS Python environment; no headset or robot is used.
"""
import importlib.util
import pathlib
import os
import unittest

REQUIRED = os.environ.get("RERUN_XR_REQUIRE_GO2_DETECTOR_TESTS") == "1"
MISSING_DEPENDENCY = None
try:
    import cv2
    import numpy as np
except ModuleNotFoundError as error:
    if REQUIRED:
        raise
    MISSING_DEPENDENCY = str(error)

WORKER = pathlib.Path(__file__).resolve().parents[1] / 'server/crates/rerun-xr-server/src/go2_detector.py'
spec = importlib.util.spec_from_file_location('go2_detector', WORKER)
worker = importlib.util.module_from_spec(spec)
spec.loader.exec_module(worker)


@unittest.skipIf(MISSING_DEPENDENCY is not None, "Optional Go2 detector environment: " + str(MISSING_DEPENDENCY))
class DetectorTest(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        try:
            cls.detector = worker.Detector()
        except ModuleNotFoundError as error:
            if REQUIRED:
                raise
            raise unittest.SkipTest("Optional Go2 detector environment: " + str(error)) from error

    def frame(self, **kwargs):
        path = WORKER.parents[4] / "tests/fixtures/go2-demo/camera.py"
        module_spec = importlib.util.spec_from_file_location("go2_camera_fixture", path)
        fixture = importlib.util.module_from_spec(module_spec)
        module_spec.loader.exec_module(fixture)
        return fixture.synthetic_frame(**kwargs)

    def test_actual_detector_recovers_physical_robot_pose(self):
        for distance in (.6, 1., 1.5):
            with self.subTest(distance=distance):
                header, image, expected = self.frame(distance=distance)
                result = self.detector.detect(header, image)
                self.assertTrue(result['qualified'], result)
                actual = np.array(result['room_from_base']).reshape(4, 4)
                self.assertLess(np.linalg.norm(actual[:3, 3] - expected[:3, 3]), .035)
                self.assertTrue(np.allclose(actual[:3, 2], [0, 1, 0]))
                self.assertEqual(result['capture_id'], header['capture_id'])
                for key in ('capture_time_ns', 'camera_generation', 'calibration_generation', 'tracking_generation', 'reacquisition_generation', 'session_generation'):
                    self.assertEqual(result[key], header[key])

    def test_room_anchor_remains_invariant_under_camera_translation(self):
        results = []
        for i, distance in enumerate((.7, .8, .9, 1.0)):
            header, image, expected = self.frame(distance=distance, capture=i)
            result = self.detector.detect(header, image)
            self.assertTrue(result['qualified'], result)
            results.append(np.array(result['room_from_base']).reshape(4, 4)[:3, 3])
        self.assertLess(max(np.linalg.norm(p - results[0]) for p in results), .03)

    def test_room_anchor_survives_head_yaw_and_pitch(self):
        for rotation in ((15., 0., 0.), (-15., 20., 0.), (10., -20., 5.)):
            with self.subTest(rotation=rotation):
                header, image, expected = self.frame(view_rotation_deg=rotation)
                result = self.detector.detect(header, image)
                self.assertTrue(result['qualified'], result)
                actual = np.array(result['room_from_base']).reshape(4, 4)
                self.assertLess(np.linalg.norm(actual[:3, 3] - expected[:3, 3]), .035)
                self.assertLess(np.arccos(np.clip(np.dot(actual[:3, 0], expected[:3, 0]), -1, 1)), np.radians(5))

    def test_misses_never_return_robot_pose(self):
        header, image, _ = self.frame(marker_id=7)
        for pixels, reason in ((image, 'wrong_marker'), (bytes([255]) * (1280 * 960), 'no_marker')):
            result = self.detector.detect(header, pixels)
            self.assertFalse(result['qualified'])
            self.assertEqual(result['reason'], reason)
            self.assertNotIn('room_from_base', result)

    def test_tiny_marker_rejected(self):
        header, image, _ = self.frame(distance=3)
        result = self.detector.detect(header, image)
        self.assertFalse(result['qualified'])
        self.assertIn(result['reason'], ('marker_too_small', 'no_marker'))

    def test_wrong_optical_basis_rejected_by_gravity(self):
        header, image, _ = self.frame()
        transform = np.array(header['room_from_optical']).reshape(4, 4)
        transform[:3, :3] = transform[:3, :3] @ np.diag([1., -1., -1.])
        header['room_from_optical'] = transform.reshape(-1).tolist()
        result = self.detector.detect(header, image)
        self.assertFalse(result['qualified'])
        self.assertEqual(result['reason'], 'gravity_tilt')

    def test_invalid_calibration_cannot_fabricate_pose(self):
        header, image, _ = self.frame()
        for bad in ([0., 1070., 610., 450.], [float('nan'), 1070., 610., 450.], [1.]):
            header['intrinsics'] = bad
            with self.assertRaises(ValueError):
                self.detector.detect(header, image)
        with self.assertRaises(ValueError):
            worker.validate_header(dict(width=2**32, height=2))


if __name__ == '__main__':
    if REQUIRED:
        suite = unittest.defaultTestLoader.loadTestsFromTestCase(DetectorTest)
        result = unittest.TextTestRunner(verbosity=2).run(suite)
        if result.skipped or result.testsRun != 7:
            raise SystemExit('Required Go2 detector qualification must run all seven tests without skips')
        raise SystemExit(0 if result.wasSuccessful() else 1)
    unittest.main()
