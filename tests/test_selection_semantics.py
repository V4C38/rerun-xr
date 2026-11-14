import copy
import importlib.util
import json
from pathlib import Path
import tempfile
import unittest

spec=importlib.util.spec_from_file_location('selection_semantics',Path(__file__).resolve().parents[1]/'scripts/selection_semantics.py')
m=importlib.util.module_from_spec(spec);spec.loader.exec_module(m)

class SemanticStaging(unittest.TestCase):
 def setUp(self):
  self.temp=tempfile.TemporaryDirectory();self.addCleanup(self.temp.cleanup);self.root=Path(self.temp.name)
  self.source=self.root/'source.rrd';self.source.write_bytes(b'original fixture bytes')
  from assistant.semantic.test_semantic import fixture
  package=self.root/'package';lo,hi=fixture(package);self.lo=str(lo);self.hi=str(hi)
  self.replay=package/'manifest.json';manifest=json.loads(self.replay.read_text());manifest['source_sha256']=m.digest(self.source);manifest['timelines']=['clock'];self.replay.write_bytes(m.canonical(manifest))
  p=dict(kind='publisher',review='passed',evidence_refs=['e'])
  interval=dict(timeline='clock',start=self.lo,end=self.hi)
  self.value=dict(schema=1,binding=dict(source_sha256=m.digest(self.source),replay_manifest_sha256=m.digest(self.replay),store_id='Recording:test:original'),timeline=dict(name='clock',start=self.lo,end=self.hi),evidence=[dict(ref='e',source_sha256=m.digest(self.source),locator='fixture rows 0..10')],objects=[dict(ref='cloth',entity_path='/fixture/cloth',names=dict(en='Cloth',zh='布料'),aliases=['towel'],validity=interval,provenance=p)],labels=[dict(ref='label',object_ref='cloth',anchor=dict(space='image',camera_entity='/fixture/camera',uv=[.4,.5]),validity=interval,provenance=p)])
 def test_freeze_verify_no_portable_claim(self):
  p=self.root/'in.json';p.write_text(json.dumps(self.value));out=self.root/'out'
  r=m.stage(p,self.source,self.replay,out)
  self.assertTrue(r['reviewed_inputs_ready']);self.assertFalse(r['portable_query_compatible'])
  self.assertEqual(m.verify(out,self.source,self.replay)['counts']['objects'],1)
  with self.assertRaises(ValueError):m.stage(p,self.source,self.replay,out)
 def test_stale_source_rejected(self):
  self.source.write_bytes(b'changed')
  with self.assertRaises(ValueError):m.validate(self.value,self.source,self.replay)
 def test_unscaled_image_cannot_be_metric(self):
  self.value['labels'][0]['anchor']=dict(space='recording_root',xyz=[0,0,0],frame='world',units='m')
  with self.assertRaises(ValueError):m.validate(self.value,self.source,self.replay)
 def test_model_requires_pinned_weights_and_review(self):
  p=self.value['objects'][0]['provenance']=dict(kind='model',review='pending',evidence_refs=['e'],model_id='test',software_revision='fixture')
  with self.assertRaises(ValueError):m.validate(self.value,self.source,self.replay)
  p['checkpoint_sha256']='a'*64
  self.assertFalse(m.validate(self.value,self.source,self.replay)['reviewed_inputs_ready'])
 def test_invalid_clock_and_evidence(self):
  self.value['labels'][0]['validity']=dict(timeline='clock',start=self.lo,end=str(int(self.hi)+1))
  with self.assertRaises(ValueError):m.validate(self.value,self.source,self.replay)
  self.value['labels'][0]['validity']=dict(timeline='clock',start=self.lo,end=self.hi)
  self.value['labels'][0]['provenance']={**self.value['labels'][0]['provenance'],'evidence_refs':['absent']}
  with self.assertRaises(ValueError):m.validate(self.value,self.source,self.replay)
 def test_tampered_frozen_input(self):
  p=self.root/'in.json';p.write_text(json.dumps(self.value));out=self.root/'out';m.stage(p,self.source,self.replay,out)
  (out/'input.json').write_bytes(b'{}')
  with self.assertRaises(ValueError):m.verify(out,self.source,self.replay)

 def test_panda_adapter_uses_real_compiler_and_bilingual_search(self):
  from assistant.semantic.test_semantic import fixture
  package=self.root/'actual-package';fixture(package)
  manifest=json.loads((package/'manifest.json').read_text())
  for entry in manifest['files']:
   path=package/entry['path']
   if path.suffix=='.json' or path.name.startswith('state-'):
    raw=path.read_bytes().replace(b'clock',b'timestamp').replace(b'/world/lidar',b'/world/boxes');path.write_bytes(raw)
    entry['length']=len(raw);entry['sha256']=m.digest(path)
  # State length changes require updating checkpoint descriptor and binary index.
  import struct
  state=package/'timelines/0000/state-0000.pack';idx=package/'timelines/0000/checkpoints.idx'
  b=bytearray(idx.read_bytes());struct.pack_into('<I',b,52,len(state.read_bytes()));idx.write_bytes(b)
  for entry in manifest['files']:
   path=package/entry['path'];entry['length']=path.stat().st_size;entry['sha256']=m.digest(path)
  manifest['source_sha256']=m.digest(self.source);(package/'manifest.json').write_bytes(m.canonical(manifest))
  prov=dict(rrd_sha256=m.digest(self.source),source_revision='fixture',scene='fixture',source_acquisition_sha256='b'*64,rows=[dict(lidar_timestamp_ns='1792330200551222010')]);self.source.with_suffix('.provenance.json').write_text(json.dumps(prov))
  binding=dict(schema=1,source_revision='fixture',scene='fixture',source_acquisition_sha256='b'*64,class_observation_counts={'Car':1,'Pedestrian':1},bindings=[dict(source_uuid='car',label='Car',frame=0,timestamp_ns='1792330200551222010',center=[1,2,3]),dict(source_uuid='person',label='Pedestrian',frame=0,timestamp_ns='1792330200551222010',center=[3,2,1])]);bp=self.root/'bindings.json';bp.write_text(json.dumps(binding))
  output=self.root/'publisher-semantic';r=m.panda_prepare(self.source,package/'manifest.json',bp,output)
  self.assertEqual(r['labels'][0]['validity']['start'],'1792330200551222010');self.assertEqual(r['publisher_tracks'],2);self.assertTrue(all(r['bilingual_class_search'].values()));self.assertFalse(r['individual_instance_highlight_available'])
  self.assertEqual(json.loads(output.with_name(output.name+'.local.json').read_text())['format'],'rerun-xr-local-recording/1')

 def test_specialist_stream_counts_match_database_and_portable(self):
  import struct
  from assistant.semantic.bundle import prepare_semantics,SemanticStore
  from assistant.semantic.mobile import recording_document
  from assistant.semantic.preparation_specialists import SpecialistRegistry
  class ExtraStream:
   name='extra'
   def prepare(self,context,artifact):
    context.database.execute('INSERT INTO streams VALUES(?,?,?,?,?,?,?)',('extra',context.entity_refs['/world/lidar'],'clock','Scalars:scalars','f32','{}',1))
    context.database.execute('INSERT INTO measurements VALUES(?,?,?,?)',('extra',int(self_time),'f'*32,struct.pack('<If',1,2.5)))
  self_time=self.lo
  output=self.root/'with-specialist'
  result=prepare_semantics(self.replay.parent,output,specialist_registry=SpecialistRegistry((ExtraStream(),),revision='fixture/1'),specialist_inputs={'extra':'fixture'})
  self.assertEqual(result['stream_count'],2);self.assertEqual(result['measurement_row_count'],5)
  with SemanticStore(output,self.replay.parent) as store:self.assertEqual(len(store.measurement_streams()['streams']),2)
  portable=recording_document(output,self.replay.parent)
  self.assertEqual(len(portable['measurements']),2);self.assertEqual(portable['measurements']['extra']['rows'][0]['values'],[2.5])
  from unittest.mock import patch
  with patch('assistant.semantic.bundle.MAX_ROWS',4):
   with self.assertRaisesRegex(ValueError,'two million component rows'):
    prepare_semantics(self.replay.parent,self.root/'over-limit',specialist_registry=SpecialistRegistry((ExtraStream(),),revision='fixture/1'),specialist_inputs={'extra':'fixture'})
  self.assertFalse((self.root/'over-limit').exists())

if __name__=='__main__':unittest.main()
