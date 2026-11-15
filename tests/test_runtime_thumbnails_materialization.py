"""A stale capture or failed publish must never leave mixed library thumbnail generations."""
import hashlib
import importlib.util
import io
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

ROOT=Path(__file__).resolve().parents[1]
spec=importlib.util.spec_from_file_location('runtime_thumbnails',ROOT/'scripts/materialize-runtime-thumbnails.py')
m=importlib.util.module_from_spec(spec);spec.loader.exec_module(m)

@unittest.skipUnless(importlib.util.find_spec('PIL'), 'Pillow required for PNG validation')
class RuntimeThumbnailMaterializationTests(unittest.TestCase):
 def fixture(self,base):
  from PIL import Image
  base=Path(base);captures=base/'captures';captures.mkdir();resources=base/'repo/clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/Examples';resources.mkdir(parents=True)
  png=io.BytesIO();Image.new('RGB',(600,400),(45,80,115)).save(png,format='PNG');image=png.getvalue();rows=[];entries=[]
  for ident in sorted(m.IDS):
   entry=dict(id=ident,source_sha256='a'*64,manifest_sha256='b'*64,presentation_profile={'source_sha256':'a'*64,'initial_content_multiplier':8})
   row=dict(entry,application_capture=True,filename=ident+'.png',thumbnail_sha256=hashlib.sha256(image).hexdigest(),dimensions=[600,400]);rows.append(row);entries.append(entry)
   (captures/(ident+'.png')).write_bytes(image);(captures/(ident+'.provenance.json')).write_text(json.dumps(row))
   (resources/(ident+'.png')).write_bytes(('previous '+ident).encode())
   # Exercise rollback of both existing and newly introduced sidecars.
   if ident!='nuscenes':(resources/(ident+'.provenance.json')).write_bytes(('previous provenance '+ident).encode())
  (captures/'index.json').write_text(json.dumps(dict(thumbnails=rows)));(resources/'index.json').write_text(json.dumps(dict(recordings=entries)))
  return captures,base/'repo',resources,rows
 def snapshot(self,resources):return {p.name:p.read_bytes() for p in resources.iterdir() if p.is_file()}
 def test_last_stale_sidecar_rejects_all_before_publication(self):
  with tempfile.TemporaryDirectory() as directory:
   captures,repo,resources,rows=self.fixture(directory);before=self.snapshot(resources)
   (captures/(rows[-1]['id']+'.provenance.json')).write_text(json.dumps(dict(rows[-1],capture_kind='stale sidecar')))
   with self.assertRaisesRegex(ValueError,'sidecar differs'):m.materialize(captures,repo)
   self.assertEqual(self.snapshot(resources),before);self.assertEqual({p.name for p in resources.iterdir()},set(before))
 def test_late_invalid_image_rejects_all_before_publication(self):
  with tempfile.TemporaryDirectory() as directory:
   captures,repo,resources,rows=self.fixture(directory);before=self.snapshot(resources)
   (captures/(rows[-1]['id']+'.png')).write_bytes(b'incomplete capture')
   with self.assertRaisesRegex(ValueError,'image hash differs'):m.materialize(captures,repo)
   self.assertEqual(self.snapshot(resources),before)
 def test_failed_replace_rolls_back_existing_and_new_files(self):
  with tempfile.TemporaryDirectory() as directory:
   captures,repo,resources,rows=self.fixture(directory);before=self.snapshot(resources);replace=m.os.replace;calls=0
   def fail_once(source,target):
    nonlocal calls
    calls+=1
    if calls==10:raise OSError('Injected final-stage publication failure')
    return replace(source,target)
   with patch.object(m.os,'replace',side_effect=fail_once):
    with self.assertRaisesRegex(OSError,'publication failure'):m.materialize(captures,repo)
   self.assertEqual(self.snapshot(resources),before);self.assertEqual({p.name for p in resources.iterdir()},set(before))
 def test_complete_generation_publishes_matching_images_and_sidecars(self):
  with tempfile.TemporaryDirectory() as directory:
   captures,repo,resources,rows=self.fixture(directory);m.materialize(captures,repo)
   for row in rows:
    self.assertEqual(json.loads((resources/(row['id']+'.provenance.json')).read_text()),row)
    self.assertEqual(m.digest(resources/(row['id']+'.png')),row['thumbnail_sha256'])
   self.assertFalse(any(p.is_dir() for p in resources.iterdir()))
