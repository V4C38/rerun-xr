#!/usr/bin/env python3
"""Actual SDK-authored 4D/clear/transform public-wire supplement; not authentic corpus."""
import argparse,asyncio,json,os,struct
from pathlib import Path
async def main(a):
 import websockets
 source=json.loads(a.manifest.read_text());assert source['synthetic']and not source['authentic'];cache={};records=[]
 async with websockets.connect(a.url,max_size=70*1024*1024)as ws:
  await ws.send(json.dumps({'type':'hello_request','protocol':'rerun-xr/1','token':a.token,'max_minor':1,'ts_client':0.,'extensions':['splats','instance_poses','entity_attachments'],'budgets':{'max_splats':1000000,'max_splat_sh_degree':0}})+'\n')
  async def until(predicate):
   while True:
    m=await asyncio.wait_for(ws.recv(),60)
    if isinstance(m,bytes):cache[struct.unpack_from('<Q',m,8)[0]]=m;continue
    m=json.loads(m)
    if m['type']=='error':raise AssertionError(m)
    if predicate(m):return m
  await until(lambda m:m['type']=='hello');await until(lambda m:m['type']=='scene')
  for index in[0,1,2,3,4,0,2,1,3,4,0]:
   expected=source['cases'][index];cursor=expected['t'];await ws.send(json.dumps({'type':'time_request','timeline':'capture','t':cursor,'mode':'paused'})+'\n');scene=await until(lambda m:m['type']=='scene'and m['t']==cursor)
   parts=[]
   for entity in scene['entities']:parts.append(entity);parts.extend(dict(entity,**part)for part in entity.get('attachments',[]))
   clouds=[p for p in parts if p['kind']=='splats'];assert sum(c['params']['rendered_splats']for c in clouds)==expected['count'],(expected,clouds)
   if clouds:
    c=clouds[0];p=c['params'];assert p['sample_time']==expected['sample_time'],(expected,p)
    assert max(abs(p['world_from_splats'][0][12+i]-expected['translation'][i])for i in range(3))<1e-6,(expected,p)
    missing=[id for id in c['blob_ids']if id not in cache]
    if missing:
     await ws.send(json.dumps({'type':'blob_request','blob_ids':missing})+'\n')
     while any(id not in cache for id in missing):
      m=await asyncio.wait_for(ws.recv(),60)
      if isinstance(m,bytes):cache[struct.unpack_from('<Q',m,8)[0]]=m
      elif json.loads(m)['type']=='error':raise AssertionError(m)
    for id in c['blob_ids']:
     raw=cache[id];n=struct.unpack_from('<I',raw,60)[0]
     for i in range(n):assert list(raw[80+i*24+20:80+i*24+24])==expected['rgba']
   records.append({'cursor':cursor,'rendered_splats':expected['count'],'blob_ids':[id for c in clouds for id in c['blob_ids']]})
 a.output.write_text(json.dumps({'result':'passed','authentic':False,'synthetic':True,'hardware_verified':False,'samples':records,'independent_geometry_and_transform_rates':True},indent=2)+'\n');print('SDK_SPLAT_LIFECYCLE_WIRE_PASS',len(records),'seeks')
if __name__=='__main__':
 p=argparse.ArgumentParser();p.add_argument('--url',default=os.environ.get('RERUN_XR_URL','ws://127.0.0.1:8804/ws'));p.add_argument('--token',default=os.environ.get('RERUN_XR_TOKEN'));p.add_argument('--manifest',type=Path,required=True);p.add_argument('--output',type=Path,required=True);asyncio.run(main(p.parse_args()))
