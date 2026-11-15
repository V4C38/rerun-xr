"""Final archive/qualification identities cannot inherit stale or invented acceptance."""
import argparse
import copy
import hashlib
import importlib.util
import json
from pathlib import Path
import tempfile
import unittest
import zipfile
from unittest.mock import patch

spec=importlib.util.spec_from_file_location('six_integration',Path(__file__).parents[1]/'scripts/integrate-selection.py')
m=importlib.util.module_from_spec(spec);spec.loader.exec_module(m)

class MenuPresentationRecipeTests(unittest.TestCase):
 def fixture(self):
  order=['go2-moving','nuscenes','hocap','ur5-hanoi','openneuro-mri','mast3r-slam']
  return dict(schema=1,apk_limit_bytes=599000000,recordings=[dict(id=ident,display_order=order.index(ident),thumbnail_resource='RerunXR/MenuIllustrations/'+ident) for ident in m.IDS])
 def test_display_order_and_model_previews_preserve_canonical_source_ids(self):
  with tempfile.TemporaryDirectory() as directory:
   path=Path(directory)/'catalogue.json';value=self.fixture();m.write(path,value);parsed=m.recipe(path)
   self.assertEqual(tuple(row['id'] for row in parsed['recordings']),m.IDS)
   self.assertEqual([row['id'] for row in sorted(parsed['recordings'],key=lambda row:row['display_order'])],['go2-moving','nuscenes','hocap','ur5-hanoi','openneuro-mri','mast3r-slam'])
   self.assertTrue(all(row['thumbnail_resource']=='RerunXR/MenuIllustrations/'+row['id'] for row in parsed['recordings']))
 def test_duplicate_order_or_cross_recording_preview_is_rejected(self):
  with tempfile.TemporaryDirectory() as directory:
   path=Path(directory)/'catalogue.json'
   for change in ['duplicate','boolean','cross_recording']:
    value=self.fixture()
    if change=='duplicate':value['recordings'][1]['display_order']=value['recordings'][0]['display_order']
    elif change=='boolean':value['recordings'][0]['display_order']=False
    else:value['recordings'][0]['thumbnail_resource']='RerunXR/MenuIllustrations/nuscenes'
    m.write(path,value)
    with self.assertRaisesRegex(ValueError,'Invalid recording'):m.recipe(path)

class IntegrationQualificationTests(unittest.TestCase):
 def setUp(self):
  self.entry=dict(source_sha256='a'*64,manifest_sha256='b'*64,archive_sha256='c'*64,semantic_manifest_sha256='d'*64)
  self.portable=dict(sha256='e'*64)
  self.rights=dict(source_sha256='a'*64,distribution_cleared=True,evidence_sha256='f'*64)
  self.proof=dict(source_sha256='a'*64,replay_manifest_sha256='b'*64,archive_sha256='c'*64,semantic_revision='d'*64,portable_sha256='e'*64,checks={k:True for k in m.CHECKS})
 def test_all_evidence_and_original_status_are_separate(self):
  result=m.qualification(self.entry,self.proof,self.rights,self.portable)
  self.assertTrue(result['runtime_qualified']);self.assertTrue(result['distribution_cleared'])
  self.assertNotIn('complete',result)
  self.rights['distribution_cleared']=False
  self.assertFalse(m.qualification(self.entry,self.proof,self.rights,self.portable)['distribution_cleared'])
 def test_stale_source_archive_or_companion_cannot_reuse_proof(self):
  for field in ['source_sha256','replay_manifest_sha256','archive_sha256','semantic_revision','portable_sha256']:
   proof=copy.deepcopy(self.proof);proof[field]='0'*64
   self.assertFalse(m.qualification(self.entry,proof,self.rights,self.portable)['runtime_qualified'])
  self.assertFalse(m.qualification(self.entry,None,self.rights,self.portable)['runtime_qualified'])
 def test_missing_or_string_checks_are_not_success(self):
  for field in m.CHECKS:
   for value in [False,'true',1,None]:
    proof=copy.deepcopy(self.proof);proof['checks'][field]=value
    self.assertFalse(m.qualification(self.entry,proof,self.rights,self.portable)['runtime_qualified'])
 def test_rights_for_another_recording_are_rejected(self):
  self.rights['source_sha256']='0'*64
  self.assertFalse(m.qualification(self.entry,self.proof,self.rights,self.portable)['distribution_cleared'])

class SpatialFitFrameTests(unittest.TestCase):
 def depth_fixture(self,root,entities):
  (root/'blobs').mkdir();(root/'timelines/0000').mkdir(parents=True)
  m.write(root/'blobs/directory.json',dict(pages=[]));m.write(root/'manifest.json',dict(files=[]))
  for index,batch in enumerate(entities):(root/f'timelines/0000/state-{index:04d}.pack').write_text(json.dumps(dict(scene=dict(entities=batch))))
 def test_depth_root_bounds_cover_history_and_frames_without_reapplying_camera(self):
  with tempfile.TemporaryDirectory() as td:
   root=Path(td)
   camera=[0,1,0,-1,0,0,0,0,1,100,200,300]
   self.depth_fixture(root,[[dict(kind='depth',params=dict(bounds_min=[1,2,3],bounds_max=[4,5,6],root_from_rdf=camera))],
    [dict(kind='depth',params=dict(depth_samples=[dict(projection=dict(bounds_min=[-3,0,2],bounds_max=[2,9,8],root_from_rdf=camera)),dict(projection=dict(bounds_min=[1000,1000,1000],bounds_max=[1000,1000,1000]))]))]])
   result=m.spatial_fit(root,'a'*64)
   self.assertEqual(result['bounds_min'],[-3,0,2]);self.assertEqual(result['bounds_max'],[4,9,8])
   self.assertEqual(result['coordinate_frame'],'recording_root')
 def test_invalid_depth_bounds_are_rejected_and_empty_depth_has_no_fit(self):
  for lo,hi in [([0,0,0],[1,float('nan'),1]),([2,0,0],[1,1,1]),([True,0,0],[1,1,1]),([0,0],[1,1,1])]:
   with self.subTest(lo=lo,hi=hi),tempfile.TemporaryDirectory() as td:
    root=Path(td);self.depth_fixture(root,[[dict(kind='depth',params=dict(bounds_min=lo,bounds_max=hi))]])
    with self.assertRaisesRegex(ValueError,'depth extent'):m.spatial_fit(root,'a'*64)
  with tempfile.TemporaryDirectory() as td:
   root=Path(td);self.depth_fixture(root,[[dict(kind='depth',params=dict(bounds_min=[1,2,3],bounds_max=[1,2,3]))]])
   self.assertIsNone(m.spatial_fit(root,'a'*64))
 def test_bounds_are_recording_root_before_view_pose_or_recorded_rdf_axes(self):
  import struct
  with tempfile.TemporaryDirectory() as td:
   root=Path(td);(root/'blobs').mkdir();(root/'timelines/0000').mkdir(parents=True)
   points=bytearray(48);points[:4]=b'PNTS';struct.pack_into('<3f',points,24,1,2,3);struct.pack_into('<3f',points,36,4,5,6);(root/'blobs/data.pack').write_bytes(points)
   record=struct.pack('<QIIQ',42,1,len(points),0)+bytes(40);(root/'blobs/index.bin').write_bytes(bytes(32)+record)
   m.write(root/'blobs/directory.json',dict(pages=[dict(file_id=2)]));m.write(root/'manifest.json',dict(files=[dict(id=1,path='blobs/data.pack'),dict(id=2,path='blobs/index.bin')]))
   # Independent mapping: root(x,y,z)=(10-y,20+x,30+z). A view translation
   # and RDF camera-axis declaration must not enter these pre-view bounds.
   entity=dict(kind='points',blob_ids=[42],params=dict(root_from_geometry=[0,1,0,-1,0,0,0,0,1,10,20,30],view_from_root=[1,0,0,0,1,0,0,0,1,1000,2000,3000],view_coordinates='RDF'))
   m.write(root/'timelines/0000/state-0000.pack',dict(scene=dict(entities=[entity])))
   result=m.spatial_fit(root,'a'*64)
   self.assertEqual(result['coordinate_frame'],'recording_root');self.assertEqual(result['bounds_min'],[5,21,33]);self.assertEqual(result['bounds_max'],[8,24,36]);self.assertEqual(result['placements'],1)
   self.assertIn('before view_from_root',result['frame_description']);self.assertIn('no gravity',result['frame_description'])
   m.write(root/'timelines/0000/state-0001.pack',dict(replace_entities=[dict(kind='depth',params=dict(bounds_min=[-1,-2,-3],bounds_max=[1,1,1],root_from_rdf=[1,0,0,0,1,0,0,0,1,1000,2000,3000]))]))
   combined=m.spatial_fit(root,'a'*64)
   self.assertEqual(combined['bounds_min'],[-1,-2,-3]);self.assertEqual(combined['bounds_max'],[8,24,36])

class InitialOffsetTests(unittest.TestCase):
 def test_exact_zero_cursor_preserves_negative_camera_preroll(self):
  clock=dict(time_type='temporal')
  self.assertEqual(m.authored_initial_cursor(dict(initial_cursor='0'),-25516987,103272745850,clock),'0')
  for row in (dict(initial_cursor=0),dict(initial_cursor='00'),dict(initial_cursor='-1',initial_offset_seconds=.1),dict(initial_cursor='104000000000')):
   with self.subTest(row=row),self.assertRaises(ValueError):m.authored_initial_cursor(row,-25516987,103272745850,clock)
 def test_exact_large_source_clock_and_invalid_offsets(self):
  start=1778055579584232192;clock=dict(time_type='temporal')
  self.assertEqual(m.initial_cursor(start,start+1000000000,clock,.04),'1778055579624232192')
  for invalid in (-.1,2,True,float('nan'),.0000000001):
   with self.assertRaises(ValueError):m.initial_cursor(start,start+1000000000,clock,invalid)
  with self.assertRaises(ValueError):m.initial_cursor(0,100,dict(time_type='sequence'),.04)

class ReviewedFloorAlignmentTests(unittest.TestCase):
 def test_only_bound_reviewed_source_transform_is_embedded(self):
  source='70b08eaa8698467549d979074f4e668363cc0d00e2d94def13a118a322972f52'
  with tempfile.TemporaryDirectory() as td:
   root=Path(td);descriptor=root/'floor.json'
   value=dict(schema=1,source_sha256=source,coordinate_frame='unity_after_view_axes',rotation_xyzw=[0,0,0,1],floor_height=-1.4770775802575926,source_view_origin='/world',source_view_from_root=[1,0,0,0,1,0,0,0,1,0,0,0],evidence=dict(package='/private/source/evidence'))
   m.write(descriptor,value);row=dict(id='mast3r-slam',floor_alignment_descriptor='floor.json',floor_alignment_sha256=m.digest(descriptor))
   result=m.reviewed_floor_alignment(row,source,root)
   self.assertEqual(result['coordinate_frame'],'unity_after_view_axes');self.assertNotIn('evidence',result)
   with self.assertRaisesRegex(ValueError,'Unqualified source'):m.reviewed_floor_alignment(row,'a'*64,root)
   value['rotation_xyzw']=[0,0,0,2];m.write(descriptor,value)
   with self.assertRaisesRegex(ValueError,'evidence differs'):m.reviewed_floor_alignment(row,source,root)
   row['floor_alignment_sha256']=m.digest(descriptor)
   with self.assertRaisesRegex(ValueError,'Invalid reviewed'):m.reviewed_floor_alignment(row,source,root)

class SourceAnchorBindingTests(unittest.TestCase):
 def test_matching_pose_resource_is_hashed_and_stale_bindings_fail(self):
  with tempfile.TemporaryDirectory() as td:
   root=Path(td);entry=dict(id='pandaset',source_sha256='a'*64,manifest_sha256='b'*64)
   self.assertEqual(m.anchor_descriptor(root,entry,'store'),{})
   path=root/'pandaset-anchors.json';value=dict(format='rerun-xr-source-pose-anchors/1',binding=dict(source_sha256='a'*64,replay_manifest_sha256='b'*64,store_id='store'),samples=[dict(time='123',translation=[1,2,3])]);path.write_text(json.dumps(value))
   result=m.anchor_descriptor(root,entry,'store');self.assertEqual(result['source_anchor_sha256'],m.digest(path));self.assertEqual(result['source_anchor_resource'],'RerunXR/Examples/pandaset-anchors')
   for key in ('source_sha256','replay_manifest_sha256','store_id'):
    changed=copy.deepcopy(value);changed['binding'][key]='wrong';path.write_text(json.dumps(changed))
    with self.assertRaisesRegex(ValueError,'binding differs'):m.anchor_descriptor(root,entry,'store')

class HeroCreditBindingTests(unittest.TestCase):
 def setUp(self):
  self.temp=tempfile.TemporaryDirectory();self.addCleanup(self.temp.cleanup);self.root=Path(self.temp.name)
  self.handoff=self.root/'handoff';self.handoff.mkdir()
  self.assets=self.root/'clients/unity/Assets/StreamingAssets/RerunXRExamples'
  self.model=self.root/'clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/Brand/SensorVehicle.bytes';self.model.parent.mkdir(parents=True);self.model.write_bytes(b'independently qualified real vehicle mesh')
  self.notice=self.handoff/'car.json';m.write(self.notice,dict(title='Vehicle model',creator='Original artist',license='CC BY 4.0',license_url='https://creativecommons.org/licenses/by/4.0/',source_url='https://example.org/original-model',changes='Simplified and rescaled',original_publisher_notice='Exact original model attribution'))
  self.grant=dict(id='hero-car',recording_ids=['nuscenes'],source_sha256='a'*64,output_sha256=m.digest(self.model),resource='RerunXR/Brand/SensorVehicle',notice_file='car.json',evidence_sha256=m.digest(self.notice),distribution_cleared=True)
 def credits(self):return m.asset_credit_rows(dict(assets=[self.grant]),self.handoff,self.assets,lambda path:None,[dict(id='nuscenes')],self.root)
 def test_asset_notice_is_bound_to_actual_packaged_model_and_recording_links(self):
  credits,files=self.credits()
  self.assertEqual(credits[0]['original_notice_text'],'Exact original model attribution')
  self.assertEqual(credits[0]['recording_ids'],['nuscenes']);self.assertEqual(credits[0]['output_sha256'],m.digest(self.model))
  self.assertEqual(files[0]['path'],'notices/hero-car/car.json')
  self.assertEqual(m.digest(self.assets/files[0]['path']),m.digest(self.notice))
 def test_changed_model_or_notice_cannot_reuse_asset_grant(self):
  self.model.write_bytes(b'changed mesh')
  with self.assertRaisesRegex(ValueError,'output binding differs'):self.credits()
  self.grant['output_sha256']=m.digest(self.model);self.notice.write_text('modified notice')
  with self.assertRaisesRegex(ValueError,'copyright evidence changed'):self.credits()
 def test_unknown_recording_or_unsafe_resource_and_notice_paths_fail(self):
  self.grant['recording_ids']=['pandaset']
  with self.assertRaisesRegex(ValueError,'coverage differs'):self.credits()
  self.grant['recording_ids']=['nuscenes'];self.grant['resource']='../SensorVehicle'
  with self.assertRaisesRegex(ValueError,'asset resource'):self.credits()
  self.grant['resource']='RerunXR/Brand/SensorVehicle';self.grant['notice_file']='../car.json'
  with self.assertRaisesRegex(ValueError,'Unsafe rights'):self.credits()

class ExistingDerivativeReceiptTests(unittest.TestCase):
 def test_existing_derivative_without_exact_native_receipt_is_not_promoted(self):
  from assistant.semantic.test_semantic import fixture
  import shutil
  with tempfile.TemporaryDirectory() as td:
   root=Path(td);source=root/'handoff/fixture/replay';source.parent.mkdir(parents=True);fixture(source)
   manifest=json.loads((source/'manifest.json').read_text());original_sha=m.digest(source/'manifest.json')
   destination=root/'output/packages/go2-moving';destination.parent.mkdir(parents=True);shutil.copytree(source,destination)
   recipe=root/'recipe.json';recipe.write_text(json.dumps(dict(schema=1,apk_limit_bytes=599000000,recordings=[dict(id=i,handoff='fixture',source_sha256=manifest['source_sha256'],source_manifest_sha256=original_sha) for i in m.IDS])))
   args=argparse.Namespace(recipe=recipe,output=root/'output',handoff=root/'handoff',recheckpoint=root/'not-invoked')
   with self.assertRaisesRegex(ValueError,'native source-equivalence receipt'):m.prepare(args)
   self.assertEqual(m.digest(source/'manifest.json'),original_sha)
   self.assertFalse((root/'output/packages.json').exists())

class GeneratedAssetRetirementTests(unittest.TestCase):
 def setUp(self):
  self.temp=tempfile.TemporaryDirectory();self.addCleanup(self.temp.cleanup);self.root=Path(self.temp.name)
  self.resources=self.root/'clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/Examples';self.resources.mkdir(parents=True)
  self.assets=self.root/'clients/unity/Assets/StreamingAssets/RerunXRExamples';self.assets.mkdir(parents=True)
  self.knowledge=self.resources.parent/'AssistantKnowledge';self.knowledge.mkdir()
  self.entries=[];self.semantics={};registered=[]
  for ident in m.IDS:
   archive=(ident+' final archive').encode();archive_file=ident+'.rxba.zst';(self.assets/archive_file).write_bytes(archive)
   (self.resources/(ident+'.png')).write_bytes(bytes.fromhex('89504e470d0a1a0a')+b'validated by separate render proof')
   portable=json.dumps(dict(recording_id=ident,binding=dict(source_sha256='a'*64))).encode();(self.knowledge/(ident+'.json')).write_bytes(portable)
   semantic=dict(example_id=ident,recording_id=ident,binding=dict(source_sha256='a'*64),semantic_revision='b'*64,sha256=hashlib.sha256(portable).hexdigest(),bytes=len(portable));self.semantics[ident]=semantic
   registered.append(dict(**semantic,resource='RerunXR/AssistantKnowledge/'+ident))
   self.entries.append(dict(id=ident,archive_file=archive_file,archive_bytes=len(archive),archive_sha256=hashlib.sha256(archive).hexdigest(),runtime_qualification=dict(runtime_qualified=True,checks={check:True for check in m.CHECKS})))
  m.write(self.knowledge/'Registry.json',dict(format='rerun-xr-local-knowledge/1',recordings=registered))
  m.write(self.assets/'data-notices.json',dict(recordings=[dict(id=i) for i in m.IDS],files=[]));(self.resources/'DataCredits.json').write_bytes((self.assets/'data-notices.json').read_bytes())
  m.write(self.resources/'index.json',dict(schema=1,recordings=self.entries,data_notices_sha256=m.digest(self.assets/'data-notices.json')));(self.assets/'index.json').write_bytes((self.resources/'index.json').read_bytes())
  self.obsolete=[]
  for ident in ('arkit-scenes','urdf','dicom-mri','aist','pandaset'):
   for directory,suffix in ((self.assets,'.rxba.zst'),(self.knowledge,'.json')):
    for meta in ('','.meta'):
     path=directory/(ident+suffix+meta);path.write_text('old generated content');self.obsolete.append(path)
  for ident in ('aist','pandaset'):
   for suffix in ('.png','.png.meta','-anchors.json','-anchors.json.meta','.provenance.json','.provenance.json.meta'):
    path=self.resources/(ident+suffix);path.write_text('old source artwork/anchor');self.obsolete.append(path)
   for folder in ('MenuIllustrations','MenuDepth'):
    directory=self.resources.parent/folder;directory.mkdir(exist_ok=True)
    for suffix in ('.png','.png.meta','.json','.json.meta','.depth','.depth.meta'):
     path=directory/(ident+suffix);path.write_text('old source illustration/depth');self.obsolete.append(path)
   brand=self.resources.parent/'Brand';brand.mkdir(exist_ok=True)
   for suffix in ('-intro.bytes','-intro.bytes.meta','-intro-provenance.json','-intro-provenance.json.meta'):
    path=brand/(ident+suffix);path.write_text('old recorded source intro');self.obsolete.append(path)
  for suffix in ('','.meta'):
   path=self.assets/('go2-moving.zip'+suffix);path.write_text('old generated zip');self.obsolete.append(path)
  self.custom=self.assets/'my-import.rxba.zst';self.custom.write_text('preserve custom import')
  self.original=self.root/'Datasets/original.rrd';self.original.parent.mkdir();self.original.write_text('preserve original source')
 def test_default_preserves_and_explicit_retirement_prunes_only_known_generated_files(self):
  self.assertFalse(m.retire_generated(self.root,self.entries,self.semantics)['requested']);self.assertTrue(all(p.exists() for p in self.obsolete))
  result=m.retire_generated(self.root,self.entries,self.semantics,enabled=True)
  self.assertEqual(set(result['removed']),{str(p.relative_to(self.root)) for p in self.obsolete});self.assertTrue(all(not p.exists() for p in self.obsolete))
  self.assertEqual(self.custom.read_text(),'preserve custom import');self.assertEqual(self.original.read_text(),'preserve original source')
  self.assertTrue(all((self.assets/e['archive_file']).exists() and (self.knowledge/(e['id']+'.json')).exists() for e in self.entries))
 def test_last_replacement_corruption_prevents_any_retirement(self):
  (self.assets/self.entries[-1]['archive_file']).write_bytes(b'changed')
  with self.assertRaisesRegex(ValueError,'archive is incomplete or changed'):m.retire_generated(self.root,self.entries,self.semantics,enabled=True)
  self.assertTrue(all(p.exists() for p in self.obsolete))
 def test_runtime_qualification_must_cover_every_replacement_before_retirement(self):
  self.entries[-1]['runtime_qualification']['checks']['rendering']=False
  with self.assertRaisesRegex(ValueError,'completed runtime qualifications'):m.retire_generated(self.root,self.entries,self.semantics,enabled=True)
  self.assertTrue(all(p.exists() for p in self.obsolete))
 def test_explicit_development_candidate_prune_preserves_runtime_cache_gate(self):
  for entry in self.entries:entry['runtime_qualification']=dict(runtime_qualified=False,checks={})
  m.write(self.resources/'index.json',dict(schema=1,recordings=self.entries,data_notices_sha256=m.digest(self.assets/'data-notices.json'),retire_obsolete_content=False));(self.assets/'index.json').write_bytes((self.resources/'index.json').read_bytes())
  result=m.retire_generated(self.root,self.entries,self.semantics,enabled=True,development=True)
  self.assertTrue(result['development_candidate_prune']);self.assertEqual(result['runtime_qualification'],'not_claimed')
  self.assertTrue(all(not path.exists() for path in self.obsolete));self.assertFalse(m.read(self.resources/'index.json')['retire_obsolete_content'])
  self.assertEqual(self.custom.read_text(),'preserve custom import');self.assertEqual(self.original.read_text(),'preserve original source')
 def test_missing_replacement_knowledge_prevents_any_retirement(self):
  (self.knowledge/'mast3r-slam.json').unlink()
  with self.assertRaisesRegex(ValueError,'regular generated asset'):m.retire_generated(self.root,self.entries,self.semantics,enabled=True)
  self.assertTrue(all(p.exists() for p in self.obsolete))
 def test_linked_obsolete_file_prevents_partial_prune_and_preserves_its_target(self):
  candidate=self.obsolete[-1];candidate.unlink();candidate.symlink_to(self.original)
  with self.assertRaisesRegex(ValueError,'Linked generated asset'):m.retire_generated(self.root,self.entries,self.semantics,enabled=True)
  self.assertTrue(all(p.exists() for p in self.obsolete));self.assertEqual(self.original.read_text(),'preserve original source')

class FinalApkInventoryTests(unittest.TestCase):
 def test_exact_six_archives_notices_and_public_gate(self):
  with tempfile.TemporaryDirectory() as td:
   root=Path(td);asset=root/'clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/Examples';asset.mkdir(parents=True)
   recipe=root/'recipe.json';recipe.write_text(json.dumps(dict(schema=1,apk_limit_bytes=599000000,recordings=[dict(id=i) for i in m.IDS])))
   notice=b'{"files":[]}';payload=b'fixture compressed bytes';rows=[dict(id=i,archive_file=i+'.rxba.zst',archive_bytes=len(payload),archive_sha256=hashlib.sha256(payload).hexdigest(),runtime_qualification=dict(runtime_qualified=True,distribution_cleared=i!='mast3r-slam')) for i in m.IDS]
   raw=json.dumps(dict(recordings=rows,data_notices_sha256=hashlib.sha256(notice).hexdigest())).encode();(asset/'index.json').write_bytes(raw)
   def apk(extra=False,alter=False,raw_source=False):
    p=root/'test.apk'
    with zipfile.ZipFile(p,'w') as z:
     z.writestr('assets/RerunXRExamples/index.json',raw);z.writestr('assets/RerunXRExamples/data-notices.json',notice)
     for row in rows:z.writestr('assets/RerunXRExamples/'+row['archive_file'],b'tampered' if alter else payload)
     if extra:z.writestr('assets/RerunXRExamples/urdf.rxba.zst',payload)
     if raw_source:z.writestr('assets/RerunXRExamples/source.rrd',b'original source must remain external')
    return p
   args=argparse.Namespace(recipe=recipe,repository=root,apk=apk(),public_release=False)
   self.assertEqual(m.verify_apk(args)['recordings'],list(m.IDS))
   args.public_release=True
   with self.assertRaisesRegex(ValueError,'rights qualification'):m.verify_apk(args)
   args.public_release=False;args.apk=apk(extra=True)
   with self.assertRaisesRegex(ValueError,'obsolete'):m.verify_apk(args)
   args.apk=apk(raw_source=True)
   with self.assertRaisesRegex(ValueError,'undeclared'):m.verify_apk(args)
   args.apk=apk(alter=True)
   with self.assertRaisesRegex(ValueError,'length differs'):m.verify_apk(args)

class DevelopmentArtifactStagingTests(unittest.TestCase):
 def test_archive_generation_defers_roundtrip_and_bounded_audits(self):
  from assistant.semantic.test_semantic import fixture
  with tempfile.TemporaryDirectory() as td:
   root=Path(td);output=root/'output';(output/'packages').mkdir(parents=True)
   recipe=root/'recipe.json';m.write(recipe,dict(schema=1,apk_limit_bytes=599000000,recordings=[dict(id=identity) for identity in m.IDS]))
   for identity in m.IDS:fixture(output/'packages'/identity)
   def generate(package,archive):archive.write_bytes(b'generated development archive')
   args=argparse.Namespace(recipe=recipe,output=output,development=True)
   with patch.object(m,'archive_prepared',side_effect=generate),patch.object(m,'verify_archive') as roundtrip,patch.object(m,'bounded') as bounded:
    rows=m.archive(args)
   roundtrip.assert_not_called();bounded.assert_not_called()
   self.assertTrue(m.read(output/'archives.json')['development_staged'])
   self.assertTrue(all(row['archive_roundtrip_verified'] is False and row['bounded_replay_verified'] is False for row in rows))
 def test_development_materialization_cannot_consume_runtime_or_public_approval(self):
  for arguments in (dict(runtime_proof=Path('proof.json')),dict(public_release=True)):
   with self.subTest(arguments=arguments),self.assertRaisesRegex(ValueError,'runtime/public qualification'):
    m.materialize(argparse.Namespace(development=True,**arguments))

class ManagedNoticePublicationTests(unittest.TestCase):
 def setUp(self):
  self.temp=tempfile.TemporaryDirectory();self.addCleanup(self.temp.cleanup);self.root=Path(self.temp.name);self.assets=self.root/'assets';self.assets.mkdir()
  self.records=[]
  for index in range(44):
   path=self.assets/'notices'/'current'/f'publisher-{index}.txt';path.parent.mkdir(parents=True,exist_ok=True);path.write_text(f'Publisher evidence {index}')
   self.records.append(dict(path=str(path.relative_to(self.assets)),bytes=path.stat().st_size,sha256=m.digest(path)))
  self.stale=self.assets/'notices/go2-moving/rights-pending.json';self.stale.parent.mkdir();self.stale.write_text('retired generated notice');self.stale.with_name(self.stale.name+'.meta').write_text('generated sidecar')
 def publish(self,**kwargs):return m.reconcile_managed_notices(self.root,self.assets,self.records,**kwargs)
 def test_validated_publication_removes_legacy_files_and_sidecars_retaining_all_publishers(self):
  result=self.publish();self.assertEqual(result['retained_files'],44);self.assertFalse(self.stale.exists());self.assertFalse(self.stale.with_name(self.stale.name+'.meta').exists())
  for row in self.records:self.assertEqual(m.digest(self.assets/row['path']),row['sha256'])
  self.assertEqual(self.publish()['removed'],[])
 def test_last_replacement_corruption_prevents_any_removal(self):
  (self.assets/self.records[-1]['path']).write_text('corrupt')
  with self.assertRaisesRegex(ValueError,'Replacement publisher notice differs'):self.publish()
  self.assertTrue(self.stale.exists())
 def test_unknown_notice_preserved_and_prevents_any_removal(self):
  unknown=self.assets/'notices/current/my-notes.txt';unknown.write_text('keep user material')
  with self.assertRaisesRegex(ValueError,'Unmanaged notice file'):self.publish()
  self.assertTrue(self.stale.exists());self.assertEqual(unknown.read_text(),'keep user material')
 def test_previous_manifest_establishes_ownership_but_changed_old_files_are_preserved(self):
  old=self.assets/'notices/current/superseded-license.txt';old.write_text('former publisher evidence');previous=[dict(path=str(old.relative_to(self.assets)),bytes=old.stat().st_size,sha256=m.digest(old))]
  old.write_text('user modified previous file')
  with self.assertRaisesRegex(ValueError,'Previously managed notice changed'):self.publish(previous=previous)
  self.assertTrue(self.stale.exists());old.write_text('former publisher evidence');self.publish(previous=previous);self.assertFalse(old.exists())
 def test_preflight_never_removes_and_linked_input_is_rejected(self):
  self.publish(dry_run=True);self.assertTrue(self.stale.exists())
  target=self.root/'original.txt';target.write_text('preserve');link=self.assets/'notices/current/linked.txt';link.symlink_to(target)
  with self.assertRaisesRegex(ValueError,'Linked managed notice asset'):self.publish()
  self.assertTrue(self.stale.exists());self.assertEqual(target.read_text(),'preserve')

if __name__=='__main__':unittest.main()
