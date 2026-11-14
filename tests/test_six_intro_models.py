"""Original intro geometry and semantic feature placement stay bounded/reproducible."""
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
 def test_baked_assets_match_original_builder_and_feature_bounds(self):
  folder=ROOT/'clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/Brand'
  expected={'BimanualRig','SensorVehicle','HandCaptureRig','ReconstructionCamera'}
  models=list(m.models());self.assertEqual({x[0] for x in models},expected)
  with tempfile.TemporaryDirectory() as scratch:
   for name,model,features in models:
    generated=Path(scratch)/(name+'.bytes');model.save(generated,features)
    raw=(folder/(name+'.bytes')).read_bytes();self.assertEqual(raw,generated.read_bytes())
    magic,version,n,indices=struct.unpack_from('<4I',raw);self.assertEqual((magic,version),(0x31525854,1));self.assertEqual(n,indices);self.assertLess(n,600000);self.assertEqual(len(raw),16+20*n)
    vertices=list(struct.iter_unpack('<3f',raw[16:16+12*n]));self.assertTrue(all(abs(v)<1 for p in vertices for v in p))
    self.assertEqual(list(struct.unpack_from('<'+'I'*n,raw,16+16*n)),list(range(n)))
    self.assertEqual(len(features),2)
    lo=[min(p[i] for p in vertices) for i in range(3)];hi=[max(p[i] for p in vertices) for i in range(3)]
    for feature in features.values():
     for i in range(3):self.assertGreaterEqual(feature[i],lo[i]-.001);self.assertLessEqual(feature[i],hi[i]+.001)
    provenance=json.loads((folder/(name+'-provenance.json')).read_text());self.assertEqual(provenance['output_sha256'],hashlib.sha256(raw).hexdigest());self.assertIn('not recording calibration',provenance['presentation'])
 def test_six_profiles_have_matching_narration_in_both_languages(self):
  source=(ROOT/'clients/unity/Assets/RerunXRUnityClient/Runtime/ExampleIntroduction.cs').read_text()
  catalogue=json.loads((ROOT/'clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/Narration/Catalogue.json').read_text())
  lines={x['id']:x for x in catalogue['lines']}
  self.assertEqual(len(lines),len(catalogue['lines']))
  self.assertEqual(len({(x['language'],x['text']) for x in lines.values()}),len(lines))
  for id in ['go2-moving','aist','pandaset','hocap','openneuro-mri','mast3r-slam']:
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
