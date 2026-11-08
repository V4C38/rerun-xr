#!/usr/bin/env python3
"""Bake the pinned SO-ARM100 source visuals for the example introduction."""
from pathlib import Path
import json,struct,hashlib
import numpy as np
import argparse,os
parser=argparse.ArgumentParser();parser.add_argument('--package',type=Path,default=Path(os.environ.get('RERUN_XR_BUILDS','/Volumes/M2_EXT_1/Development/Builds'))/'standalone/ui-usability-20261024/urdf');args=parser.parse_args();p=args.package;out=Path('clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/Brand');m=json.loads((p/'manifest.json').read_text());files={f['id']:p/f['path'] for f in m['files']};blobs={}
for page in json.loads((p/'blobs/directory.json').read_text())['pages']:
 b=files[page['file_id']].read_bytes()
 for o in range(32,len(b),64):
  bid,fid,n,off=struct.unpack_from('<QIIQ',b,o);blobs[bid]=(fid,n,off)
def blob(bid):
 fid,n,off=blobs[bid]
 with files[fid].open('rb') as f:f.seek(off);return f.read(n)
s,_=json.JSONDecoder().raw_decode(next((p/'timelines/0000').glob('state-*.pack')).read_text());es=s.get('scene',{}).get('entities',s.get('replace_entities',[]));vs=[];cs=[];centers={}
for e in es:
 if e['kind']!='mesh':continue
 local=[]
 for draw in e['params']['mesh_draws']:
  b=blob(draw['blob_id']);nv,ni=struct.unpack_from('<II',b,24);v=np.ndarray((nv,3),'<f4',b,32);c=np.ndarray((nv,4),'u1',b,32+nv*12);idx=np.ndarray((ni,),'<u4',b,32+nv*16);t=np.array(draw['root_from_mesh']).reshape(4,3).T;v=v@t[:,:3].T+t[:,3];v=v[:,[0,2,1]];v[:,0]*=-1;vs.append(v[idx]);cs.append(c[idx]);local.append(v)
 if local:centers[e['params']['entity_path']]=np.vstack(local).mean(0)
v=np.vstack(vs);c=np.vstack(cs);lo=v.min(0);hi=v.max(0);origin=np.array([(lo[0]+hi[0])/2,lo[1],(lo[2]+hi[2])/2]);scale=.5/max(hi-lo);v=(v-origin)*scale
b=struct.pack('<IIII',0x31525854,1,len(v),len(v))+v.astype('<f4').tobytes()+c.tobytes()+np.arange(len(v),dtype='<i4').tobytes();(out/'ArmRobot.bytes').write_bytes(b)
features={}
for name,part in [('Shoulder','shoulder'),('Elbow','lower_arm'),('Gripper','gripper')]:
 pts=[v for k,v in centers.items() if '/'+part+'/' in k];features[name]=((np.mean(pts,axis=0)-origin)*scale).tolist()
(out/'ArmRobot-provenance.json').write_text(json.dumps({'source_sha256':m['source_sha256'],'source_manifest_sha256':hashlib.sha256((p/'manifest.json').read_bytes()).hexdigest(),'output_sha256':hashlib.sha256(b).hexdigest(),'features':features,'vertices':len(v),'presentation':'Original recorded SO-ARM100 meshes in first recorded pose; uniform scale and centering only'},indent=2)+'\n');print(features)
