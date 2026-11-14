import importlib.util,pathlib,unittest,math,json,tempfile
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

class AuthoredCameraContractTests(unittest.TestCase):
 def contract(self):
  provenance=dict(camera_display=dict(projection_source='authored display, not measured source calibration',calibrated_registration=False,focal_length_px=[931,931],principal_point_px=[640,360],resolution_px=[1280,720],image_plane_distance=1.8))
  return m.camera_display_contract(provenance,dict(all_rgb_optical_poses_float32_exact=True))
 def test_projection_settings_are_never_measured_intrinsics(self):
  value=self.contract()
  self.assertEqual(value['projection_provenance'],'authored_presentation')
  self.assertFalse(value['source_camera_intrinsics_available']);self.assertFalse(value['focal_length_is_recorded_calibration']);self.assertTrue(value['rgb_optical_poses_recorded'])
  with self.assertRaisesRegex(ValueError,'display contract differs'):
   m.camera_display_contract(dict(camera_display=value),dict(all_rgb_optical_poses_float32_exact=False))
 def test_host_and_portable_oracle_identify_931_as_authored_not_recorded(self):
  from assistant.semantic.test_semantic import fixture
  from assistant.semantic.package import canonical,digest
  from assistant.semantic.bundle import prepare_semantics,SemanticStore
  from assistant.semantic.preparation_specialists import SpecialistRegistry
  from assistant.semantic.mobile import recording_document
  with tempfile.TemporaryDirectory() as td:
   root=pathlib.Path(td);package=root/'package';fixture(package)
   inventory=package/'metadata/recording.json';value=json.loads(inventory.read_text())
   value['entities'] += [dict(entity_idx=2,path='/world/go2_camera'),dict(entity_idx=3,path='/world/go2_camera/image')]
   inventory.write_bytes(canonical(value));source=root/'original.rrd';source.write_bytes(b'original source fixture')
   manifest_path=package/'manifest.json';manifest=json.loads(manifest_path.read_text());manifest['source_sha256']=digest(source)
   row=next(row for row in manifest['files'] if row['path']=='metadata/recording.json');row.update(length=inventory.stat().st_size,sha256=digest(inventory));manifest_path.write_bytes(canonical(manifest))
   contract=self.contract()
   class Camera:
    name='authored_camera'
    def prepare(self,context,artifact):m.import_camera_display(context,digest(source),contract,context.entity_refs['/world/go2_camera'])
   output=root/'semantic';prepare_semantics(package,output,source_path=source,profile='generic',specialist_registry=SpecialistRegistry((Camera(),),revision='authored-camera-test/1'),specialist_inputs={'authored_camera':source})
   with SemanticStore(output,package) as store:
    capabilities={row['capability']:row for row in store.coverage()['capabilities']}
    self.assertEqual(capabilities['camera_intrinsics']['status'],'unavailable');self.assertEqual(capabilities['camera_lidar_registration']['status'],'unavailable')
    self.assertEqual(capabilities['recorded_rgb_optical_poses']['status'],'available')
    oracle=store.search('Is 931 recorded camera calibration?')
    self.assertTrue(any('No. The 931 px' in row['english'] for row in oracle['knowledge']))
    camera_ref=store.db.execute("SELECT ref FROM objects WHERE path='/world/go2_camera/image'").fetchone()[0]
    self.assertFalse(store.inspect(camera_ref)['object']['properties']['camera_projection_provenance']['focal_length_is_recorded_calibration'])
   mobile=recording_document(output,package)
   self.assertFalse(mobile['inspect'][camera_ref]['object']['properties']['camera_projection_provenance']['source_camera_intrinsics_available'])
   self.assertTrue(any(row['concept']=='hongkong_camera_display_calibration' and 'No. The 931 px' in row['english'] for row in mobile['knowledge']))
if __name__=='__main__':unittest.main()
