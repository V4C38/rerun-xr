"""Real compiler fixture checks for reconstruction source concepts."""
import importlib.util,json,pathlib,struct,tempfile,unittest
S=importlib.util.spec_from_file_location('mast3r_semantics',pathlib.Path(__file__).parents[1]/'scripts/selection_mast3r_semantics.py');m=importlib.util.module_from_spec(S);S.loader.exec_module(m)
class Mast3rSemanticsTests(unittest.TestCase):
 def test_source_binding_and_exact_label_frame_range(self):
  from assistant.semantic.test_semantic import fixture
  with tempfile.TemporaryDirectory() as td:
   root=pathlib.Path(td);source=root/'source.rrd';source.write_bytes(b'fixture reconstruction source');package=root/'package';lo,hi=fixture(package)
   manifest=json.loads((package/'manifest.json').read_text())
   for entry in manifest['files']:
    p=package/entry['path']
    if p.suffix=='.json' or p.name.startswith('state-'):
     p.write_bytes(p.read_bytes().replace(b'clock',b'frame').replace(b'/world/lidar',b'/world/keyframes/keyframe-0/pointcloud'))
   metadata=package/'metadata/recording.json';v=json.loads(metadata.read_text());v['entities'].append(dict(entity_idx=2,path='/world/current_camera/pinhole'));metadata.write_bytes(m.canonical(v))
   checkpoint=package/'timelines/0000/checkpoints.idx';data=bytearray(checkpoint.read_bytes());struct.pack_into('<I',data,52,(package/'timelines/0000/state-0000.pack').stat().st_size);checkpoint.write_bytes(data)
   for entry in manifest['files']:
    p=package/entry['path'];entry['length']=p.stat().st_size;entry['sha256']=m.digest(p)
   manifest['source_sha256']=m.digest(source);(package/'manifest.json').write_bytes(m.canonical(manifest))
   output=root/'semantic';r=m.prepare(source,package,output)
   self.assertTrue(all(r['bilingual_search'].values()));self.assertFalse(r['metric_geometry_qualified']);self.assertFalse(r['distribution_cleared'])
   self.assertEqual([label['names']['en'] for label in r['labels']],['Estimated camera pose'])
   for label in r['labels']:self.assertEqual(label['validity'],dict(timeline='frame',start=str(lo),end=str(hi)))
   source.write_bytes(b'changed')
   with self.assertRaisesRegex(ValueError,'Source/package mismatch'):m.prepare(source,package,root/'stale')
   self.assertFalse((root/'stale').exists())
if __name__=='__main__':unittest.main()
