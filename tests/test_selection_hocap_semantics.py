"""Published annotation values, missing slots and actual Rerun row identities."""
import importlib.util
from pathlib import Path
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'scripts'))
import selection_hocap_semantics as hocap


class HocapExplicitSelectionTests(unittest.TestCase):
    def test_final_unaligned_frame_is_preserved_without_changing_previous_clock(self):
        regular = list(range(0, 791, 3))
        selection = dict(start=0, stop_exclusive=791, step=3)
        self.assertEqual(hocap.selected_indices(selection), regular)
        selection['frame_indices'] = regular + [790]
        self.assertEqual(hocap.selected_indices(selection), regular + [790])
        self.assertEqual(len(hocap.selected_indices(selection)), 265)

    def test_explicit_frames_cannot_add_duplicate_missing_or_outside_rows(self):
        for indices in ([0,3,3,6], [0,6,9], [0,3,6,10], [0,3,6,True]):
            with self.subTest(indices=indices), self.assertRaises(ValueError):
                hocap.selected_indices(dict(start=0, stop_exclusive=10, step=3, frame_indices=indices))


@unittest.skipUnless(importlib.util.find_spec('numpy') and importlib.util.find_spec('rerun'), 'actual SDK and NumPy required')
class HocapSemanticSourceTests(unittest.TestCase):
    def test_invalid_joint_slots_are_omitted_and_source_rows_are_checked(self):
        import numpy as np
        import rerun as rr
        frame = dict(available=True, hand_sides=['right','left'],
            hands_world=np.arange(126,dtype=np.float64).reshape(2,21,3)/100,
            hand_valid_3d=np.ones((2,21),dtype=bool), object_ids=['G18_1'],
            object_valid=np.array([True]), object_world_poses=np.eye(4)[None,...])
        frame['hand_valid_3d'][0,7]=False
        frame['hand_valid_3d'][1,:]=False
        expected = hocap.expected_vectors(frame)
        hand = hocap.WORLD+'/hands/right/joints'
        obj = hocap.WORLD+'/objects/G18_1'
        self.assertNotIn(hocap.WORLD+'/hands/left/joints',expected)
        self.assertEqual(expected[hand]['source_valid_joint_indices'],[i for i in range(21) if i!=7])
        self.assertEqual(len(expected[hand]['values']),60)
        with tempfile.TemporaryDirectory() as directory:
            path=Path(directory)/'overlay.rrd'
            recording=rr.RecordingStream('hocap-semantic-original-row-fixture')
            recording.save(str(path));recording.set_time('frame_index',sequence=45)
            recording.log(hand,rr.Points3D(expected[hand]['values'].reshape(-1,3)))
            recording.log(obj,rr.Transform3D(translation=expected[obj]['values']))
            recording.flush();recording.disconnect()
            rows=hocap.annotation_rows(path,{45:expected})
            self.assertEqual(len(rows),2)
            self.assertEqual(rows[hand][0]['values'],expected[hand]['values'].tolist())
            self.assertRegex(rows[hand][0]['row_id'],r'^[0-9a-f]{32}$')
            self.assertNotEqual(rows[hand][0]['row_id'],rows[obj][0]['row_id'])
            expected[hand]['values'][0]+=1
            with self.assertRaisesRegex(ValueError,'differs from original'):
                hocap.annotation_rows(path,{45:expected})

    def test_missing_source_and_incomplete_rrd_are_rejected(self):
        import numpy as np
        import rerun as rr
        with self.assertRaisesRegex(ValueError,'missing'):
            hocap.expected_vectors(dict(available=False))
        with tempfile.TemporaryDirectory() as directory:
            path=Path(directory)/'overlay.rrd'
            entity=hocap.WORLD+'/hands/right/joints'
            recording=rr.RecordingStream('hocap-semantic-missing-fixture')
            recording.save(str(path));recording.set_time('frame_index',sequence=45)
            recording.log(entity,rr.Points3D([[1,2,3]]));recording.flush();recording.disconnect()
            expected={frame:{entity:dict(component='Points3D:positions',values=np.array([1,2,3],dtype=np.float32))} for frame in (45,48)}
            with self.assertRaisesRegex(ValueError,'missing from RRD'):
                hocap.annotation_rows(path,expected)


if __name__=='__main__':unittest.main()
