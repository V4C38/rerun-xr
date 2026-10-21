#!/usr/bin/env python3
"""Authentic OpenNeuro MRI source/transport oracle; no Unity acceptance is implied.

Run through scripts/dev with an external Python environment containing websockets==15.0.1.
"""
import argparse,asyncio,hashlib,json,os,struct
from pathlib import Path

def parts(scene):
 for e in scene['entities']:
  yield e
  for p in e.get('attachments',[]):yield dict(e,**p)

def expected_matrix(entry):
 a=entry['root_from_entity'];d=entry['tensor_dimensions'];size=entry['voxel_size']
 # Tensor is [z,y,x], geometric dimensions are[x,y,z].
 xyz=d[::-1];m=[]
 for col in range(3):m.extend([a[col*3+r]*xyz[col]*size[col] for r in range(3)]+[0.])
 m.extend(a[9:12]+[1.]);return m

async def verify(args):
 import websockets
 manifest=json.loads(args.manifest.read_text());assert manifest['authentic'] and not manifest['synthetic']
 entries={e['path']:e for e in manifest['entries']};records=[];cache={}
 async with websockets.connect(args.url,max_size=70*1024*1024,open_timeout=20)as ws:
  await ws.send(json.dumps({'type':'hello_request','protocol':'rerun-xr/1','token':args.token,'max_minor':1,'ts_client':0.,'extensions':['volumes','volume_f16','entity_attachments','multi_view'],'budgets':{'max_volume_voxels':16777216,'max_volume_gpu_bytes':134217728,'max_volume_edge':2048,'volume_storage_bytes_per_voxel':4}})+'\n')
  async def until(predicate):
   while True:
    message=await asyncio.wait_for(ws.recv(),90)
    if isinstance(message,bytes):
     assert len(message)>=24;fourcc,minor,flags,blob,entity,n=struct.unpack_from('<4sHHQII',message);assert len(message)==24+n and flags==0;cache[blob]=message;continue
    value=json.loads(message)
    if value['type']=='error':raise AssertionError(value)
    if predicate(value):return value
  hello=await until(lambda m:m['type']=='hello');assert 'volume_f16' in hello['extensions']
  initial=await until(lambda m:m['type']=='scene')
  frames=entries['/mri/bold']['frames'];order=[0,len(frames)-1,4,8,4,1,0,15,7,3,12,0]
  for i in order:
   cursor=frames[i]['time_ns'];await ws.send(json.dumps({'type':'time_request','timeline':'capture','t':cursor,'mode':'paused'})+'\n')
   scene=await until(lambda m:m['type']=='scene'and m['t']==cursor)
   volumes=[e for e in parts(scene)if e['kind']=='volume'];assert len(volumes)==2
   missing=[e['blob_ids'][0]for e in volumes if e['blob_ids'][0]not in cache]
   if missing:
    await ws.send(json.dumps({'type':'blob_request','blob_ids':missing})+'\n')
    while any(blob not in cache for blob in missing):
     raw=await asyncio.wait_for(ws.recv(),90)
     if isinstance(raw,bytes):cache[struct.unpack_from('<Q',raw,8)[0]]=raw
     else:
      value=json.loads(raw)
      if value['type']=='error':raise AssertionError(value)
   samples=[]
   for entity in volumes:
    path=entity['params']['entity_path'];assert entity['params'].get('reason') is None,(path,entity['params'].get('reason'));entry=entries[path];source=entry['frames'][0 if path=='/mri/t1'else i];blob=entity['blob_ids'][0];raw=cache[blob];assert raw[:4]==b'VOLM'and struct.unpack_from('<H',raw,4)[0]==1
    w,h,d,encoding,palette=struct.unpack_from('<HHHBB',raw,24);assert [w,h,d]==entry['tensor_dimensions'][::-1]and encoding==2
    texels=raw[60:60+2*w*h*d];assert hashlib.sha256(texels).hexdigest()==source['sha256']
    matrix=expected_matrix(entry);actual=entity['params']['world_from_volume'];assert max(abs(a-b)for a,b in zip(matrix,actual))<1e-6
    assert entity['params']['source_sample_time']==(None if path=='/mri/t1'else source['time_ns'])
    samples.append({'path':path,'blob_id':blob,'file':str(args.manifest.parent/source['file']),'sha256':source['sha256'],'dimensions':[w,h,d],'world_from_volume':matrix,'source_sample_time':None if path=='/mri/t1'else source['time_ns']})
   records.append({'cursor':cursor,'volumes':samples})
 output={'result':'passed','authentic':True,'synthetic':False,'hardware_verified':False,'manifest':str(args.manifest),'manifest_sha256':hashlib.sha256(args.manifest.read_bytes()).hexdigest(),'samples':records,'exact_original_f16':True,'calibration_full_affine':True,'repeated_reverse':True}
 args.output.parent.mkdir(parents=True,exist_ok=True);args.output.write_text(json.dumps(output,indent=2)+'\n');print('AUTHENTIC_VOLUME_TRANSPORT_PASS',len(records),'states')
if __name__=='__main__':
 p=argparse.ArgumentParser();p.add_argument('--url',default=os.environ.get('RERUN_XR_URL','ws://127.0.0.1:8798/ws'));p.add_argument('--token',default=os.environ.get('RERUN_XR_TOKEN'));p.add_argument('--manifest',type=Path,required=True);p.add_argument('--output',type=Path,required=True);asyncio.run(verify(p.parse_args()))
