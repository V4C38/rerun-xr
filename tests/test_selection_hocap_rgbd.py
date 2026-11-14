"""Calibrated RGB-D source fidelity and irregular final-frame regressions."""
import importlib.util
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'scripts'))
import selection_hocap as hocap


class FrameSelectionTests(unittest.TestCase):
    def test_full_sequence_keeps_final_frame_without_duplicate(self):
        indices = hocap.frame_selection(791)
        self.assertEqual(len(indices), 265)
        self.assertEqual(indices[-3:], [786, 789, 790])
        self.assertEqual(len(set(indices)), len(indices))
        self.assertEqual(hocap.frame_selection(790)[-1], 789)
        self.assertEqual(hocap.frame_selection(791, include_last=False)[-1], 789)

    def test_invalid_source_selection_is_rejected(self):
        for args in ((0,), (791, 0, 792), (791, 3, 3), (791, 0, 791, 0)):
            with self.assertRaises(ValueError):
                hocap.frame_selection(*args)


@unittest.skipUnless(all(importlib.util.find_spec(x) for x in ('numpy', 'PIL')), 'NumPy/Pillow required')
class TableDepthTests(unittest.TestCase):
    def test_crop_preserves_original_grid_units_and_source_values(self):
        import numpy as np
        camera = {'intrinsics': {'color': dict(fx=1, fy=1, ppx=1, ppy=1)}, 'camera_to_world': np.eye(4)}
        source = np.array([[0, 500, 500], [500, 500, 900], [500, 500, 500]], dtype=np.uint16)
        original = source.copy()
        actual = hocap.table_depth(source, camera)
        np.testing.assert_array_equal(source, original)
        np.testing.assert_array_equal(actual, [[0, 0, 0], [500, 500, 0], [0, 0, 0]])
        self.assertEqual(actual.dtype, np.uint16)
        camera['camera_to_world'][0, 3] = 2
        self.assertFalse(hocap.table_depth(source, camera).any())

    @unittest.skipUnless(importlib.util.find_spec('rerun'), 'Actual Rerun SDK required')
    def test_actual_rgbd_rrd_has_all_streams_final_frame_and_source_fidelity(self):
        import numpy as np
        from PIL import Image
        camera = {'intrinsics': {'color': dict(fx=10, fy=10, ppx=2, ppy=2, width=4, height=4)}, 'camera_to_world': np.eye(4).tolist()}
        serials = [*hocap.PANEL_CAMERAS, '043422252387']
        meta = {'num_frames': 5, 'realsense': {'serials':serials, 'width':4, 'height':4}}
        cameras = {s:camera for s in serials}
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            for serial in serials:
                folder = root / hocap.SEQUENCE / serial
                folder.mkdir(parents=True)
                for index in (0,3,4):
                    Image.new('RGB', (4,4), (index*20,100,170)).save(folder / f'color_{index:06d}.jpg')
                    Image.fromarray(np.full((4,4), 500+index, dtype=np.uint16)).save(folder / f'depth_{index:06d}.png')
            output = root / 'rgbd.rrd'
            with patch.object(hocap, 'inventory', return_value={'metadata':meta,'cameras':cameras}), patch.object(hocap, 'require_space'):
                receipt = hocap.convert_rgbd(root, output)
            self.assertEqual(receipt['source_selection']['frame_indices'], [0,3,4])
            self.assertFalse(receipt['derived_workbench']['baked_point_clouds'])
            with patch.object(hocap, 'load_yaml', return_value=meta), patch.object(hocap, 'calibration', return_value=cameras):
                verified = hocap.verify_rgbd(root, output)
                self.assertEqual(verified['samples_per_stream'], 3)
                self.assertEqual(len(verified['streams']), 8)
                self.assertEqual(receipt['derived_workbench']['depth_source_resolutions']['043422252387'], [2,2])
                Image.new('RGB', (4,4), (255,0,0)).save(root/hocap.SEQUENCE/hocap.PANEL_CAMERAS[0]/'color_000004.jpg')
                with self.assertRaisesRegex(ValueError, 'payload differs'):
                    hocap.verify_rgbd(root, output)


if __name__ == '__main__':
    unittest.main()
