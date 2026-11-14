"""Calibration, filtered-label slots and stale-geometry regression checks."""
import importlib.util
import io
from pathlib import Path
import sys
import unittest

sys.path.insert(0,str(Path(__file__).resolve().parents[1]/'scripts'))
import selection_hocap_annotations as annotations


@unittest.skipUnless(importlib.util.find_spec('numpy'),'annotation export requires numpy')
class HocapAnnotationTests(unittest.TestCase):
    def fixture(self):
        import numpy as np
        meta={'mano_sides':['right','left'],'object_ids':['OBJ'], 'realsense':{'height':10,'width':10}}
        camera={'intrinsics':{'color':dict(fx=100,fy=100,ppx=5,ppy=5)},'camera_to_world':np.eye(4)}
        camera['camera_to_world'][:3,3]=[0.1,0.2,0.3]
        poses=np.eye(4)[None];poses[0,2,3]=1
        label={'cam_K':np.array([[100,0,5],[0,100,5],[0,0,1]]),'obj_poses':poses,
            'hand_joints_3d':np.tile([0.,0.,1.],(2,21,1)), 'hand_joints_2d':np.tile([5,5],(2,21,1)),
            'seg_mask':np.zeros((10,10),dtype=np.uint8),'obj_class_inds':np.array([44,65]),'obj_class_names':np.array(['OBJ','LEFT_HAND'])}
        reference=np.array([[0,0,0,1,0.1,0.2,1.3]])
        return label,camera,meta,reference

    def test_camera_world_metres_and_filtered_class_names_keep_hand_order(self):
        import numpy as np
        args=self.fixture();out=annotations.transform_label(*args)
        self.assertEqual(out['hand_sides'],['right','left'])
        np.testing.assert_allclose(out['hands_world'][0,0],[.1,.2,1.3])
        self.assertEqual(out['classes'][1]['sequence_mask_id'],3)
        self.assertEqual(out['classes'][1]['global_class_id'],65)
        self.assertAlmostEqual(out['validation']['projection_max_error_px'],0)

    def test_sentinel_2d_is_invalid_without_erasing_valid_world_hand(self):
        args=self.fixture();args[0]['hand_joints_2d'][0]=-1
        out=annotations.transform_label(*args)
        self.assertFalse(out['hand_valid_2d'][0].any())
        self.assertTrue(out['hand_valid_3d'][0].all())

    def test_disagreed_units_camera_intrinsics_and_mask_slots_rejected(self):
        for kind in ['units','intrinsics','mask']:
            args=self.fixture()
            if kind=='units':args[0]['obj_poses'][0,2,3]=1000
            elif kind=='intrinsics':args[0]['cam_K'][0,0]=50
            else:args[0]['seg_mask'][0,0]=99
            with self.assertRaises(ValueError):annotations.transform_label(*args)

    def test_reprojection_disagreement_rejected(self):
        args=self.fixture();args[0]['hand_joints_2d'][0,0]=[8,8]
        with self.assertRaisesRegex(ValueError,'projection'):annotations.transform_label(*args)

    def test_npz_no_pickle_and_exact_keys(self):
        import numpy as np
        stream=io.BytesIO();np.savez_compressed(stream,**self.fixture()[0])
        out=annotations.load_npz(stream.getvalue())
        self.assertEqual(set(out),annotations.REQUIRED)
        stream=io.BytesIO();np.savez_compressed(stream,unexpected=np.array([1]))
        with self.assertRaises(ValueError):annotations.load_npz(stream.getvalue())

    @unittest.skipUnless(importlib.util.find_spec('rerun'),'emitter requires SDK')
    def test_segmentation_uses_sequence_slot_annotations(self):
        frame=annotations.transform_label(*self.fixture());frame.update(available=True,serial='cam',frame_index=45)
        class Recording:
            def __init__(self):self.rows=[]
            def set_time(self,*args,**kwargs):pass
            def log(self,path,data,**kwargs):self.rows.append((path,type(data).__name__))
        recording=Recording();annotations.log_annotation_frame(recording,frame,log_world=False,log_camera=False,log_mask=True)
        self.assertIn(('/world/cameras/cam/annotations/segmentation','AnnotationContext'),recording.rows)
        self.assertIn(('/world/cameras/cam/annotations/segmentation','SegmentationImage'),recording.rows)

    @unittest.skipUnless(importlib.util.find_spec('rerun'),'emitter requires SDK')
    def test_invalid_hand_emits_clear_and_no_stale_2d_points(self):
        args=self.fixture();args[0]['hand_joints_2d'][0]=-1
        frame=annotations.transform_label(*args);frame.update(available=True,serial='cam',frame_index=48)
        class Recording:
            def __init__(self):self.rows=[];self.clock=[]
            def set_time(self,*args,**kwargs):self.clock.append((args,kwargs))
            def log(self,path,data,**kwargs):self.rows.append((path,type(data).__name__))
        recording=Recording();annotations.log_annotation_frame(recording,frame)
        self.assertIn(('/world/cameras/cam/annotations/hands/right','Clear'),recording.rows)
        self.assertNotIn(('/world/cameras/cam/annotations/hands/right/joints','Points2D'),recording.rows)
        self.assertIn(('/world/workbench/annotations/hands/right/joints','Points3D'),recording.rows)
        self.assertNotIn(('/world/workbench/annotations/hands/right','Clear'),recording.rows)
        self.assertNotIn(('/world/workbench/annotations/objects/OBJ','Clear'),recording.rows)
        self.assertEqual(recording.clock[0][1]['sequence'],48)
        recording=Recording();annotations.log_annotation_frame(recording,dict(available=False,serial='cam',frame_index=51))
        self.assertEqual(len(recording.rows),2)
        self.assertTrue(all(kind=='Clear' for _,kind in recording.rows))


if __name__=='__main__':unittest.main()
