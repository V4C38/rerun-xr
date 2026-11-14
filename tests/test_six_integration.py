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

spec=importlib.util.spec_from_file_location('six_integration',Path(__file__).parents[1]/'scripts/integrate-selection.py')
m=importlib.util.module_from_spec(spec);spec.loader.exec_module(m)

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

class InitialOffsetTests(unittest.TestCase):
 def test_exact_large_source_clock_and_invalid_offsets(self):
  start=1778055579584232192;clock=dict(time_type='temporal')
  self.assertEqual(m.initial_cursor(start,start+1000000000,clock,.04),'1778055579624232192')
  for invalid in (-.1,2,True,float('nan'),.0000000001):
   with self.assertRaises(ValueError):m.initial_cursor(start,start+1000000000,clock,invalid)
  with self.assertRaises(ValueError):m.initial_cursor(0,100,dict(time_type='sequence'),.04)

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
   self.entries.append(dict(id=ident,archive_file=archive_file,archive_bytes=len(archive),archive_sha256=hashlib.sha256(archive).hexdigest()))
  m.write(self.knowledge/'Registry.json',dict(format='rerun-xr-local-knowledge/1',recordings=registered))
  m.write(self.assets/'data-notices.json',dict(recordings=[dict(id=i) for i in m.IDS],files=[]));(self.resources/'DataCredits.json').write_bytes((self.assets/'data-notices.json').read_bytes())
  m.write(self.resources/'index.json',dict(schema=1,recordings=self.entries,data_notices_sha256=m.digest(self.assets/'data-notices.json')));(self.assets/'index.json').write_bytes((self.resources/'index.json').read_bytes())
  self.obsolete=[]
  for ident in ('arkit-scenes','urdf','dicom-mri'):
   for directory,suffix in ((self.assets,'.rxba.zst'),(self.knowledge,'.json')):
    for meta in ('','.meta'):
     path=directory/(ident+suffix+meta);path.write_text('old generated content');self.obsolete.append(path)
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
if __name__=='__main__':unittest.main()
