#!/usr/bin/env python3
"""Validate six real Unity captures, then publish their source-bound thumbnails with rollback."""
import argparse,hashlib,io,json,os,shutil,tempfile
from pathlib import Path
IDS={'go2-moving','ur5-hanoi','nuscenes','hocap','openneuro-mri','mast3r-slam'}
def digest(p):return hashlib.sha256(p.read_bytes()).hexdigest()
def materialize(captures,repository):
 from PIL import Image
 captures,repository=Path(captures),Path(repository)
 resources=repository/'clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/Examples'
 catalogue=json.loads((resources/'index.json').read_text());expected={r['id']:r for r in catalogue['recordings']}
 rows=json.loads((captures/'index.json').read_text())['thumbnails']
 if {r['id'] for r in rows}!=IDS or len(rows)!=6:raise ValueError('Exactly six runtime captures required')
 # Read immutable publication bytes and validate every recording before touching
 # any existing app asset. A late error must not publish a mixed generation.
 publication=[]
 for row in rows:
  ident=row['id'];entry=expected[ident];image=captures/(ident+'.png');sidecar=captures/(ident+'.provenance.json')
  if row.get('application_capture') is not True or row.get('source_sha256')!=entry['source_sha256'] or row.get('manifest_sha256')!=entry['manifest_sha256'] or row.get('presentation_profile')!=entry.get('presentation_profile'):raise ValueError('Stale runtime thumbnail source/profile: '+ident)
  image_bytes=image.read_bytes();sidecar_bytes=sidecar.read_bytes()
  if row['filename']!=ident+'.png' or hashlib.sha256(image_bytes).hexdigest()!=row['thumbnail_sha256']:raise ValueError('Capture image hash differs: '+ident)
  if json.loads(sidecar_bytes)!=row:raise ValueError('Capture provenance sidecar differs from validated index: '+ident)
  with Image.open(io.BytesIO(image_bytes)) as data:
   if data.size!=(600,400) or data.format!='PNG':raise ValueError('Unexpected runtime thumbnail format: '+ident)
   data.load()
  publication.extend([(resources/image.name,image_bytes),(resources/sidecar.name,sidecar_bytes)])
 for target,_ in publication:
  if target.is_symlink() or target.exists() and not target.is_file():raise ValueError('Runtime thumbnail target must be a regular file: '+str(target))
 staging=Path(tempfile.mkdtemp(prefix='.runtime-thumbnails-',dir=resources));preserve_recovery=False;published=[]
 try:
  staged=[]
  for index,(target,content) in enumerate(publication):
   replacement=staging/(str(index)+'.new');replacement.write_bytes(content)
   backup=staging/(str(index)+'.previous') if target.exists() else None
   if backup is not None:shutil.copy2(target,backup)
   staged.append((target,replacement,backup))
  try:
   for target,replacement,backup in staged:
    os.replace(replacement,target);published.append((target,backup))
  except BaseException as publish_error:
   rollback_errors=[]
   for target,backup in reversed(published):
    try:
     if backup is None:target.unlink(missing_ok=True)
     else:os.replace(backup,target)
    except OSError as error:rollback_errors.append(str(error))
   if rollback_errors:
    preserve_recovery=True
    raise RuntimeError('Thumbnail publication failed and rollback needs recovery from '+str(staging)+': '+'; '.join(rollback_errors)) from publish_error
   raise
 finally:
  if not preserve_recovery:shutil.rmtree(staging)
 return rows
if __name__=='__main__':
 p=argparse.ArgumentParser(description=__doc__);p.add_argument('--captures',type=Path,required=True);p.add_argument('--repository',type=Path,default=Path(__file__).resolve().parents[1]);a=p.parse_args();print(json.dumps(materialize(a.captures,a.repository),indent=2))
