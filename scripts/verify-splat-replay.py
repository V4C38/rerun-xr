#!/usr/bin/env python3
"""Original CC0 PLY -> pinned SDK RRD -> real WebSocket SPLT oracle."""
import argparse,asyncio,hashlib,json,os,struct
from pathlib import Path

def parts(scene):
 for e in scene['entities']:
  yield e
  for p in e.get('attachments',[]):yield dict(e,**p)
async def verify(args):
 import websockets
 oracle=json.loads(args.oracle.read_text());assert oracle['authentic']and not oracle['synthetic']and oracle['source_count']>=1000000
 cache={};records=[];states=[]
 async with websockets.connect(args.url,max_size=70*1024*1024,open_timeout=30)as ws:
  await ws.send(json.dumps({'type':'hello_request','protocol':'rerun-xr/1','token':args.token,'max_minor':1,'ts_client':0.,'extensions':['splats','entity_attachments','multi_view','paged_replay'],'budgets':{'max_splats':1000000,'max_splat_gpu_bytes':268435456,'max_splat_sh_degree':0}})+'\n')
  async def until(predicate,allow_error=False):
   while True:
    message=await asyncio.wait_for(ws.recv(),180)
    if isinstance(message,bytes):
     fourcc,minor,flags,blob,entity,n=struct.unpack_from('<4sHHQII',message);assert len(message)==24+n and flags==0;cache[blob]=message;continue
    value=json.loads(message)
    if value['type']=='replay_state':states.append(value)
    if value['type']=='error'and not allow_error:raise AssertionError(value)
    if predicate(value):return value
  hello=await until(lambda m:m['type']=='hello');assert'splats'in hello['extensions']
  scene=await until(lambda m:m['type']=='scene')
  if args.require_paged:assert any(v['state']=='ready'and v['mode']=='paged'for v in states),'Required paged source did not become ready'
  async def resources(scene):
   clouds=[e for e in parts(scene)if e['kind']=='splats'];assert len(clouds)==1
   entity=clouds[0];ids=entity['blob_ids'];missing=[id for id in ids if id not in cache]
   if missing:
    await ws.send(json.dumps({'type':'blob_request','blob_ids':missing})+'\n')
    while any(id not in cache for id in missing):
     message=await asyncio.wait_for(ws.recv(),180)
     if isinstance(message,bytes):cache[struct.unpack_from('<Q',message,8)[0]]=message
     else:
      value=json.loads(message)
      if value['type']=='error':raise AssertionError(value)
   return entity
  first=await resources(scene);assert first['params']['source_splats']==oracle['source_count'];assert first['params']['delivered_splats']==1000000 and len(first['blob_ids'])==16
  for sample in oracle['samples']:
   raw=cache[first['blob_ids'][sample['tile']]];assert raw[:4]==b'SPLT';n,flags,radius,degree,reserved=struct.unpack_from('<IIfII',raw,60);assert degree==0 and flags==0 and radius==0 and reserved==0
   minimum=struct.unpack_from('<3f',raw,24);quant=struct.unpack_from('<3f',raw,48);at=80+sample['local_index']*24;position=struct.unpack_from('<3H',raw,at);scale=struct.unpack_from('<3e',raw,at+8);rgba=list(raw[at+20:at+24]);assert rgba==sample['rgba']
   for a in range(3):assert abs(minimum[a]+position[a]*quant[a]-sample['original_position'][a])<=quant[a]*.502+1e-5;assert abs(scale[a]-sample['wire_scale'][a])<1e-8
  for cursor in[0,0,0,0,0]:
   await ws.send(json.dumps({'type':'time_request','timeline':'capture','t':cursor,'mode':'paused'})+'\n');scene=await until(lambda m:m['type']=='scene'and m['t']==cursor);entity=await resources(scene);assert entity['blob_ids']==first['blob_ids'];records.append({'cursor':cursor,'blob_ids':entity['blob_ids'],'params':entity['params']})
  await ws.send(json.dumps({'type':'budget_request','budgets':{'max_splats':0}})+'\n');error=await until(lambda m:m['type']=='error',True);assert error['type']=='error'
  await ws.send(json.dumps({'type':'time_request','timeline':'capture','t':0,'mode':'paused'})+'\n');scene=await until(lambda m:m['type']=='scene'and m['t']==0);entity=await resources(scene);assert entity['blob_ids']==first['blob_ids']and entity['params']['delivered_splats']==1000000
  output={'result':'passed','authentic':True,'synthetic':False,'hardware_verified':False,'source_count':oracle['source_count'],'delivered_count':1000000,'source_samples':len(oracle['samples']),'samples':records,'rollback_preserved':True,'source_ply_sha256':oracle['source_ply_sha256'],'rrd_sha256':oracle['rrd_sha256'],'oracle_sha256':hashlib.sha256(args.oracle.read_bytes()).hexdigest(),'replay_mode':'paged'if any(v['mode']=='paged'for v in states)else'unspecified','source_peak_charged_bytes':max((v['progress']['peak_bytes']for v in states),default=0)};args.output.parent.mkdir(parents=True,exist_ok=True);args.output.write_text(json.dumps(output,indent=2)+'\n');print('AUTHENTIC_SPLAT_TRANSPORT_PASS',len(records),'states',len(oracle['samples']),'original samples')
if __name__=='__main__':
 p=argparse.ArgumentParser();p.add_argument('--url',default=os.environ.get('RERUN_XR_URL','ws://127.0.0.1:8804/ws'));p.add_argument('--token',default=os.environ.get('RERUN_XR_TOKEN'));p.add_argument('--oracle',type=Path,required=True);p.add_argument('--output',type=Path,required=True);p.add_argument('--require-paged',action='store_true');asyncio.run(verify(p.parse_args()))
