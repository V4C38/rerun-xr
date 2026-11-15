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
class AuthoredPresentationFactsTests(unittest.TestCase):
 def inputs(self):
  rows=[]
  for stream,times in [('lidar',[1_000_000_000,1_300_000_000]),('color_image',[1_000_000_000,1_100_000_000]),('odom',[1_000_000_000,1_100_000_000,1_200_000_000,1_300_000_000])]:
   rows.extend(dict(stream=stream,timestamp_ns=t,row_id=i) for i,t in enumerate(times))
  provenance=dict(row_evidence=rows,authored_robot_proxy=dict(entity='/world/go2/authored_wire_box',half_size_m=[.35,.16,.14]),trajectory_coverage=dict(cell_m=.1,floor_z=-.1,floor_tolerance_m=.075,max_gap_m=.3,cells_sha256='a'*64,original_cells=10,closed_cells=1))
  gate={key:True for key in ['all_source_timestamps_exact','all_original_xyz_exact','all_pose_components_float32_exact','authored_wire_box_verified','trajectory_excerpt_only','trajectory_floor_coverage_verified','prior_map_grayscale_verified']}
  return provenance,gate,dict(strip_vertex_counts=[2])
 def test_proxy_dimensions_and_floor_gaps_are_not_measurements_or_missing_scans(self):
  facts=m.presentation_facts(*self.inputs());proxy=facts['authored_robot_proxy'];trail=facts['trajectory_display'];streams=facts['recorded_stream_availability']
  self.assertFalse(proxy['measurement_eligible']);self.assertFalse(proxy['physical_robot_dimensions_measured']);self.assertEqual(proxy['display_dimensions_m'],[.7,.32,.28])
  geometry=facts['authored_display_geometry'];self.assertFalse(geometry['measurement_eligible']);self.assertEqual(geometry['point_radii_m']['/world/instantaneous_lidar'],.03);self.assertEqual(geometry['body_axes']['vectors_m'],[[.5,0,0],[0,.3,0],[0,0,.3]])
  self.assertFalse(trail['floor_coverage']['convex_hull_filling']);self.assertFalse(trail['pre_excerpt_trajectory_displayed']);self.assertIn('does not establish missing LiDAR',trail['meaning'])
  self.assertEqual(streams['lidar']['sample_count'],2);self.assertEqual(streams['lidar']['largest_gap_ticks'],'300000000');self.assertEqual(len(streams['lidar']['gaps_over_250ms']),1)
  self.assertEqual(streams['color_image']['gaps_over_250ms'],[]);self.assertFalse(streams['lidar']['samples_synthesized'])
 def test_unqualified_facts_and_reverse_clocks_are_rejected(self):
  p,g,t=self.inputs();g['authored_wire_box_verified']=False
  with self.assertRaisesRegex(ValueError,'evidence gate'):m.presentation_facts(p,g,t)
  p,g,t=self.inputs();p['row_evidence'].append(dict(p['row_evidence'][0]))
  with self.assertRaisesRegex(ValueError,'strictly increasing'):m.presentation_facts(p,g,t)
 def test_host_and_portable_preserve_authored_classification(self):
  from assistant.semantic.test_semantic import fixture
  from assistant.semantic.package import canonical,digest
  from assistant.semantic.bundle import prepare_semantics,SemanticStore
  from assistant.semantic.preparation_specialists import SpecialistRegistry
  from assistant.semantic.mobile import recording_document
  facts=m.presentation_facts(*self.inputs())
  with tempfile.TemporaryDirectory() as td:
   root=pathlib.Path(td);package=root/'package';fixture(package);inventory=package/'metadata/recording.json';value=json.loads(inventory.read_text());value['entities'] += [dict(entity_idx=2,path='/world/go2/authored_wire_box'),dict(entity_idx=3,path='/world/recorded_trajectory')];inventory.write_bytes(canonical(value))
   source=root/'original.rrd';source.write_bytes(b'original source fixture');manifest_path=package/'manifest.json';manifest=json.loads(manifest_path.read_text());manifest['source_sha256']=digest(source);row=next(row for row in manifest['files'] if row['path']=='metadata/recording.json');row.update(length=inventory.stat().st_size,sha256=digest(inventory));manifest_path.write_bytes(canonical(manifest))
   class Display:
    name='authored_display'
    def prepare(self,context,artifact):m.import_presentation_facts(context,digest(source),facts,context.entity_refs['/world/go2/authored_wire_box'])
   output=root/'semantic';prepare_semantics(package,output,source_path=source,profile='generic',specialist_registry=SpecialistRegistry((Display(),),revision='authored-display-test/1'),specialist_inputs={'authored_display':source})
   with SemanticStore(output,package) as store:
    ref=store.db.execute("SELECT ref FROM objects WHERE path='/world/go2/authored_wire_box'").fetchone()[0];properties=store.inspect(ref)['object']['properties'];self.assertFalse(properties['measurement_eligible']);self.assertEqual(properties['presentation_provenance']['provenance'],'authored_presentation')
    capabilities={r['capability']:r['status'] for r in store.coverage()['capabilities']};self.assertEqual(capabilities['recorded_stream_availability'],'available')
   mobile=recording_document(output,package);self.assertFalse(mobile['inspect'][ref]['object']['properties']['presentation_provenance']['physical_robot_dimensions_measured']);self.assertTrue(any(r['concept']=='hongkong_display_provenance' and 'not measured robot geometry' in r['english'] for r in mobile['knowledge']))

if __name__=='__main__':unittest.main()
