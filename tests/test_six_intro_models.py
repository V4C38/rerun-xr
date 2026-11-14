"""Sourced intro geometry remains bounded and keeps smooth normals/provenance."""
import hashlib
import importlib.util
import json
from pathlib import Path
import struct
import tempfile
import unittest
ROOT=Path(__file__).resolve().parents[1]
spec=importlib.util.spec_from_file_location('six_intro_models',ROOT/'scripts/prepare-six-intro-models.py')
m=importlib.util.module_from_spec(spec);spec.loader.exec_module(m)
class OriginalIntroModelTests(unittest.TestCase):
 def test_sourced_assets_have_bounded_indexed_meshes_and_locked_provenance(self):
  folder=ROOT/'clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/Brand'
  for name in ['BimanualRig','SensorVehicle','HandCaptureRig','ReconstructionCamera']:
   raw=(folder/(name+'.bytes')).read_bytes();magic,version,n,count=struct.unpack_from('<4I',raw)
   self.assertEqual((magic,version),(0x32525854,2));self.assertGreater(n,1000);self.assertLessEqual(n,600000);self.assertEqual(count%3,0);self.assertLessEqual(count,1800000);self.assertEqual(len(raw),16+28*n+4*count)
   vertices=list(struct.iter_unpack('<3f',raw[16:16+12*n]));self.assertTrue(all(abs(v)<1 for p in vertices for v in p))
   normals=list(struct.iter_unpack('<3f',raw[16+12*n:16+24*n]));self.assertTrue(all(abs(sum(c*c for c in normal)-1)<.001 for normal in normals))
   indices=struct.unpack_from('<'+'I'*count,raw,16+28*n);self.assertLess(max(indices),n)
   provenance=json.loads((folder/(name+'-provenance.json')).read_text());self.assertEqual(provenance['output_sha256'],hashlib.sha256(raw).hexdigest());self.assertIn('source_sha256',provenance);self.assertEqual(provenance['license'],{'BimanualRig':'BSD-3-Clause AND BSD-2-Clause','HandCaptureRig':'CC-BY-3.0','ReconstructionCamera':'CC0-1.0','SensorVehicle':'CC-BY-4.0'}[name]);self.assertNotIn('Original authored geometry',provenance['source']);self.assertTrue((folder/(name+'-LICENSE.txt')).is_file())
   self.assertEqual(provenance['vertices'],n);self.assertEqual(provenance['triangles'],count//3)
 def test_six_profiles_have_matching_narration_in_both_languages(self):
  source=(ROOT/'clients/unity/Assets/RerunXRUnityClient/Runtime/ExampleIntroduction.cs').read_text()
  catalogue=json.loads((ROOT/'clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/Narration/Catalogue.json').read_text())
  lines={x['id']:x for x in catalogue['lines']}
  self.assertEqual(len(lines),len(catalogue['lines']))
  self.assertEqual(len({(x['language'],x['text']) for x in lines.values()}),len(lines))
  for id in ['go2-moving','ur5-hanoi','nuscenes','hocap','openneuro-mri','mast3r-slam']:
   self.assertIn('case "'+id+'":',source)
   for kind in ['title','transition']:
    for locale in ['', '.zh']:
     row=lines['example.'+id+'.'+kind+locale];self.assertTrue(row['text']);self.assertEqual(row['language'],'zh' if locale else 'en')
  self.assertNotIn('navigating an apartment',source)
 def test_retired_showcase_assets_and_profiles_cannot_reappear(self):
  resources=ROOT/'clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR'
  source=(ROOT/'clients/unity/Assets/RerunXRUnityClient/Runtime/ExampleIntroduction.cs').read_text()
  catalogue=json.loads((resources/'Narration/Catalogue.json').read_text())
  ids={row['id'] for row in catalogue['lines']}
  for legacy in ['arkit-scenes','urdf','dicom-mri']:
   self.assertNotIn('case "'+legacy+'":',source)
   self.assertFalse((resources/'Examples'/(legacy+'.png')).exists())
   self.assertFalse((resources/'MenuDepth'/(legacy+'.png')).exists())
   self.assertFalse((resources/'Brand'/(legacy+'Illustration.png')).exists())
   self.assertFalse(any(i.startswith('example.'+legacy+'.') for i in ids))
  self.assertFalse(any(i.startswith(('guidance.costmap','label.shoulder','label.elbow','label.gripper','label.ipad-subject')) for i in ids))
  for retired in ['ArmRobot','IpadPro']:
   self.assertFalse((resources/'Brand'/(retired+'.bytes')).exists())
  for shared in ['Go2Robot','MriScanner']:
   self.assertTrue((resources/'Brand'/(shared+'.bytes')).is_file())

if __name__=='__main__':unittest.main()
