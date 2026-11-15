#!/usr/bin/env python3
"""Validate six real Unity runtime captures and install their source-bound library thumbnails."""
import argparse,hashlib,json,shutil
from pathlib import Path
IDS={'go2-moving','ur5-hanoi','nuscenes','hocap','openneuro-mri','mast3r-slam'}
def digest(p):return hashlib.sha256(p.read_bytes()).hexdigest()
def materialize(captures,repository):
 from PIL import Image
 resources=repository/'clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/Examples'
 catalogue=json.loads((resources/'index.json').read_text());expected={r['id']:r for r in catalogue['recordings']}
 rows=json.loads((captures/'index.json').read_text())['thumbnails']
 if {r['id'] for r in rows}!=IDS or len(rows)!=6:raise ValueError('Exactly six runtime captures required')
 for row in rows:
  ident=row['id'];entry=expected[ident];image=captures/(ident+'.png')
  if row.get('application_capture') is not True or row.get('source_sha256')!=entry['source_sha256'] or row.get('manifest_sha256')!=entry['manifest_sha256'] or row.get('presentation_profile')!=entry.get('presentation_profile'):raise ValueError('Stale runtime thumbnail source/profile: '+ident)
  if row['filename']!=ident+'.png' or digest(image)!=row['thumbnail_sha256']:raise ValueError('Capture image hash differs')
  with Image.open(image) as data:
   if data.size!=(600,400) or data.format!='PNG':raise ValueError('Unexpected runtime thumbnail format')
  shutil.copyfile(image,resources/image.name);shutil.copyfile(captures/(ident+'.provenance.json'),resources/(ident+'.provenance.json'))
 return rows
if __name__=='__main__':
 p=argparse.ArgumentParser(description=__doc__);p.add_argument('--captures',type=Path,required=True);p.add_argument('--repository',type=Path,default=Path(__file__).resolve().parents[1]);a=p.parse_args();print(json.dumps(materialize(a.captures,a.repository),indent=2))
