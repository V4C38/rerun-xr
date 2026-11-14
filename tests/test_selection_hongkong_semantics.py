import importlib.util,pathlib,unittest,math
spec=importlib.util.spec_from_file_location('hksemantic',pathlib.Path(__file__).parents[1]/'scripts/selection_hongkong_semantics.py');m=importlib.util.module_from_spec(spec);spec.loader.exec_module(m)
class MotionEvidenceTests(unittest.TestCase):
 def rows(self):
  return [dict(timestamp_ns=1_000_000_000+i*100_000_000,row_id=i,frame_id='world',translation=[1,2,3],quaternion_xyzw=[0,0,0,1]) for i in range(10)]
 def test_no_initial_origin_and_low_speed_not_causality(self):
  r=m.motion_evidence(self.rows());self.assertEqual(r['first_pose_time'],'1000000000');self.assertEqual(len(r['samples']),9);self.assertEqual(len(r['low_speed_intervals']),1);self.assertIn('no commanded velocity',r['meaning'])
 def test_gap_breaks_events(self):
  rows=self.rows();rows[5:]=[{**r,'timestamp_ns':r['timestamp_ns']+2_000_000_000} for r in rows[5:]]
  self.assertEqual(m.motion_evidence(rows)['low_speed_intervals'],[])
 def test_turn_and_quaternion_sign(self):
  rows=self.rows()
  for i,r in enumerate(rows):r['quaternion_xyzw']=[0,0,math.sin(i*.1),math.cos(i*.1)]
  self.assertEqual(len(m.motion_evidence(rows)['turn_intervals']),1)
  for r in rows:r['quaternion_xyzw']=[-x for x in r['quaternion_xyzw']]
  self.assertEqual(len(m.motion_evidence(rows)['turn_intervals']),1)
 def test_bad_pose_fails(self):
  rows=self.rows();rows[0]['quaternion_xyzw']=[0]*4
  with self.assertRaises(ValueError):m.motion_evidence(rows)
if __name__=='__main__':unittest.main()
