#!/usr/bin/env python3
"""Derive full-recording root bounds for the pinned spatial examples."""
import argparse,hashlib,itertools,json,math,struct
from pathlib import Path

def prepare(package):
 manifest=json.loads((package/'manifest.json').read_text());files={f['id']:package/f['path'] for f in manifest['files']};blobs={}
 for page in json.loads((package/'blobs/directory.json').read_text())['pages']:
  raw=files[page['file_id']].read_bytes()
  for off in range(32,len(raw),64):
   bid,fid,n,pos=struct.unpack_from('<QIIQ',raw,off);blobs[bid]=(fid,n,pos)
 cache={};low=[math.inf]*3;high=[-math.inf]*3;count=0
 def bounds(bid):
  if bid in cache:return cache[bid]
  fid,n,pos=blobs[bid]
  with files[fid].open('rb') as f:f.seek(pos);raw=f.read(n)
  if raw[:4]==b'PNTS':result=(struct.unpack_from('<3f',raw,24),struct.unpack_from('<3f',raw,36))
  elif raw[:4]==b'MESH':
   nv=struct.unpack_from('<I',raw,24)[0];lo=[math.inf]*3;hi=[-math.inf]*3
   for xyz in struct.iter_unpack('<3f',raw[32:32+nv*12]):
    for axis in range(3):lo[axis]=min(lo[axis],xyz[axis]);hi[axis]=max(hi[axis],xyz[axis])
   result=(lo,hi)
  else:result=None
  cache[bid]=result;return result
 decoder=json.JSONDecoder()
 for path in sorted((package/'timelines/0000').glob('state-*.pack')):
  raw=path.read_text();off=0
  while off<len(raw):
   while off<len(raw) and raw[off].isspace():off+=1
   if off==len(raw):break
   state,off=decoder.raw_decode(raw,off)
   for entity in state.get('scene',{}).get('entities',state.get('replace_entities',[])):
    par=entity['params'];path=par.get('entity_path','')
    if entity['kind']=='points' and path=='/world/lidar':draws=[(bid,par.get('root_from_geometry')) for bid in entity['blob_ids']]
    elif entity['kind']=='mesh' and (path=='/world/mesh' or 'costmap' in path):draws=[(d['blob_id'],d['root_from_mesh']) for d in par.get('mesh_draws',[])]
    else:continue
    for bid,matrix in draws:
     box=bounds(bid)
     if box is None:continue
     matrix=matrix or [1,0,0,0,1,0,0,0,1,0,0,0]
     for xyz in itertools.product(*[(box[0][i],box[1][i]) for i in range(3)]):
      for axis in range(3):
       v=sum(xyz[j]*matrix[j*3+axis] for j in range(3))+matrix[9+axis];low[axis]=min(low[axis],v);high[axis]=max(high[axis],v)
     count+=1
 if not count or not all(math.isfinite(v) for v in low+high):raise ValueError('No valid spatial bounds: '+str(package))
 result=dict(schema=1,source_sha256=manifest['source_sha256'],coordinate_frame='recorded root RFU',units='metres',bounds_min=low,bounds_max=high,placements=count)
 target=package/'presentation/spatial-fit.json';target.parent.mkdir(exist_ok=True);target.write_text(json.dumps(result,indent=2)+'\n');relative='presentation/spatial-fit.json';entry=next((f for f in manifest['files'] if f['path']==relative),None)
 if entry is None:entry=dict(id=max(f['id'] for f in manifest['files'])+1,path=relative);manifest['files'].append(entry)
 entry.update(length=target.stat().st_size,sha256=hashlib.sha256(target.read_bytes()).hexdigest());(package/'manifest.json').write_text(json.dumps(manifest,sort_keys=True,separators=(',',':')))
 print(package.name,result)
 return result
if __name__=='__main__':
 parser=argparse.ArgumentParser();parser.add_argument('--packages',type=Path,default=Path('/Volumes/M2_EXT_1/Development/Builds/standalone/ui-usability-20261024'));a=parser.parse_args()
 for name in ['go2-moving','arkit-scenes']:prepare(a.packages/name)
