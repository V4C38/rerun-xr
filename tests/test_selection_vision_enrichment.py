import importlib.util,pathlib,unittest
s=importlib.util.spec_from_file_location('enrich',pathlib.Path(__file__).parents[1]/'scripts/selection_vision_enrichment.py');m=importlib.util.module_from_spec(s);s.loader.exec_module(m)
try:import numpy as np;import scipy;import PIL;import h5py;DEPS=True
except ImportError:DEPS=False
class ClockTests(unittest.TestCase):
 def test_nominal_clock(self):self.assertEqual(m.nominal_ns(999,50),'19980000000')
 def test_invalid_clock(self):
  with self.assertRaises(ValueError):m.nominal_ns(-1,50)
 def test_exact_jpeg_container(self):
  self.assertEqual(m.jpeg_payload(b'\xff\xd8hello\xff\xd9\0\0'),b'\xff\xd8hello\xff\xd9')
  with self.assertRaises(ValueError):m.jpeg_payload(b'\xff\xd8hello\xff\xd9oops')
@unittest.skipUnless(DEPS,'Scientific image dependencies required')
class MaskTests(unittest.TestCase):
 def test_background_cloth_and_side_regions(self):
  a=np.empty((120,180,3),dtype='u1');a[:]=[230,150,20];a[40:90,50:130]=[130,140,140];a[45:65,:35]=[20,20,20];a[45:65,145:]=[20,20,20]
  masks=m.candidate_masks(a)
  self.assertTrue(masks['towel_visible_gray_candidate'][60,90]);self.assertFalse(masks['towel_visible_gray_candidate'][20,90]);self.assertTrue(masks['robot_dark_region_image_left_candidate'][50,10]);self.assertTrue(masks['robot_dark_region_image_right_candidate'][50,170])
 def test_empty_regions_have_no_geometry(self):self.assertIsNone(m.geometry(np.zeros((10,10),bool)))
 def test_no_metric_coordinates(self):
  mask=np.zeros((20,40),bool);mask[5:10,10:20]=True;v=m.geometry(mask);self.assertEqual(v['bbox_xyxy_normalized'],[.25,.25,.5,.5]);self.assertEqual(v['pixels'],50)
if __name__=='__main__':unittest.main()
