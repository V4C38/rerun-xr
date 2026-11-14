"""Original pose files, RRD samples and exact nanosecond binding must agree."""
import importlib.util,json,sys,tempfile,unittest
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parents[1]/'scripts'))
spec=importlib.util.spec_from_file_location('recording_anchors',Path(__file__).resolve().parents[1]/'scripts/prepare-recording-anchors.py');m=importlib.util.module_from_spec(spec);spec.loader.exec_module(m)

@unittest.skipUnless(importlib.util.find_spec('rerun') and importlib.util.find_spec('numpy'),'actual Rerun SDK and NumPy required')
class OriginalPoseAnchors(unittest.TestCase):
 def fixture(self,root):
  import rerun as rr
  source=root/'source.rrd';data=root/'001';(data/'lidar').mkdir(parents=True)
  poses=[{'position':dict(x=i*.1,y=i*.2,z=1),'heading':dict(x=0,y=0,z=0,w=1)} for i in range(80)]
  times=[1557539924.49981+i*.1 for i in range(80)]
  for name,value in [('poses',poses),('timestamps',times)]: (data/'lidar'/(name+'.json')).write_text(json.dumps(value))
  record=rr.RecordingStream('source-pose-anchor-fixture');record.save(str(source))
  for i in range(80):
   record.set_time('frame_index',sequence=i);record.set_time('timestamp',timestamp=m.source_timestamp_ns(times[i])/1e9)
   xyz,q=m.pose_fields(poses[i]);record.log('world/ego',rr.Transform3D(translation=xyz,quaternion=q))
  record.flush();record.disconnect()
  acquisition=root/'acquisition.json';self.receipt(acquisition,data)
  source.with_suffix('.provenance.json').write_text(json.dumps(dict(source_acquisition_sha256=m.sha(acquisition),rrd_sha256=m.sha(source))))
  package=root/'package';package.mkdir();(package/'manifest.json').write_text(json.dumps(dict(source_sha256=m.sha(source),store_id='fixture-store')))
  return acquisition,source,package,root/'anchors.json',data
 def receipt(self,acquisition,data):
  files=[dict(path='pandaset/001/lidar/'+p.name,sha256=m.sha(p),bytes=p.stat().st_size) for p in (data/'lidar').iterdir()]
  acquisition.write_text(json.dumps(dict(frames=80,source_root=str(data),scene='001',files=files)))
 def test_actual_eighty_pose_rows_and_immutable_source_binding(self):
  with tempfile.TemporaryDirectory() as tmp:
   acquisition,source,package,output,data=self.fixture(Path(tmp));before=m.sha(source)
   result=m.build(acquisition,source,package,output);value=json.loads(output.read_text())
   self.assertEqual(result['rows'],80);self.assertEqual(value['samples'][0]['time'],'1557539924499810048');self.assertEqual(len({r['source_row_id'] for r in value['samples']}),80)
   self.assertEqual(value['binding']['replay_manifest_sha256'],m.sha(package/'manifest.json'));self.assertEqual(m.sha(source),before)
   p=data/'lidar/poses.json';p.write_bytes(p.read_bytes()+b' ')
   with self.assertRaisesRegex(ValueError,'file differs'):m.build(acquisition,source,package,output)
 def test_actual_rrd_rejects_changed_original_pose_quaternion(self):
  with tempfile.TemporaryDirectory() as tmp:
   acquisition,source,package,output,data=self.fixture(Path(tmp));p=data/'lidar/poses.json';values=json.loads(p.read_text());values[17]['heading']=dict(x=0,y=0,z=1,w=0);p.write_text(json.dumps(values));self.receipt(acquisition,data)
   source.with_suffix('.provenance.json').write_text(json.dumps(dict(source_acquisition_sha256=m.sha(acquisition),rrd_sha256=m.sha(source))))
   with self.assertRaisesRegex(ValueError,'Actual RRD pose differs'):m.build(acquisition,source,package,output)
if __name__=='__main__':unittest.main()
