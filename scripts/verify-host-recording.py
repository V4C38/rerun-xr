#!/usr/bin/env python3
"""Replay the original user-provided Go2 recording through one real installed host."""
import argparse,asyncio,hashlib,json,os,secrets,socket,struct,subprocess,time
from pathlib import Path
import websockets
SHA='af59ac216a820b432b93da307af4f2dd20c76c39df3d6455ebe8d271b2f00864'
STORE='Recording:dimos:4f8fe84a2b9f4af4a73c449977ab3511'
TIMES=[1792330155551222000,1792330158551222000,1792330155551222000,1792330156551222000]
def port():
 with socket.socket()as s:s.bind(('127.0.0.1',0));return s.getsockname()[1]
def digest(p):
 with p.open('rb')as f:return hashlib.file_digest(f,'sha256').hexdigest()
async def verify(binary,recording,output,cache):
 assert digest(recording)==SHA,'Unrecognized recording; this proof is specific to the original Go2 source'
 output.parent.mkdir(parents=True,exist_ok=True);token=secrets.token_urlsafe(32);endpoint=port();status=port();log=output.with_suffix('.server.log');samples=[]
 env=dict(os.environ,RERUN_XR_TOKEN=token,RERUN_ANALYTICS_ENABLED='false')
 command=[str(binary),'--file',str(recording),'--paging-cache',str(cache),'--replay-memory-mib','1536','--bind',f'127.0.0.1:{endpoint}','--status-bind',f'127.0.0.1:{status}','--no-discovery']
 with log.open('w')as stream:
  process=subprocess.Popen(command,env=env,stdout=stream,stderr=subprocess.STDOUT)
  try:
   deadline=time.monotonic()+300
   while True:
    assert process.poll()is None,'Installed original-source host stopped; see '+str(log)
    try:
     with socket.create_connection(('127.0.0.1',endpoint),timeout=.1):break
    except OSError:pass
    assert time.monotonic()<deadline,'Installed original-source host readiness timed out';await asyncio.sleep(.05)
   async with websockets.connect(f'ws://127.0.0.1:{endpoint}/rerun-xr',max_size=32*1024*1024)as ws:
    async def send(**v):await ws.send(json.dumps(v,separators=(',',':'))+'\n')
    async def receive(kind,predicate=lambda v:True,timeout=300):
     deadline=time.monotonic()+timeout
     for _ in range(8192):
      item=await asyncio.wait_for(ws.recv(),max(.01,deadline-time.monotonic()))
      if isinstance(item,bytes):continue
      value=json.loads(item);assert value['type']!='error',value
      if value['type']==kind and predicate(value):return value
      assert time.monotonic()<deadline,(kind,'deadline')
     raise AssertionError('Bounded source control admission exhausted')
    await send(type='hello_request',protocol='rerun-xr/1',token=token,ts_client=1,max_minor=1,extensions=['paged_replay','entity_attachments'],budgets={'max_points':1000,'max_triangles':1000,'max_image_px':10000,'max_texture_px':8388608})
    hello=await receive('hello');assert hello['server']['version']=='0.39.0-dev.0'and hello['server']['rerun_version']=='0.39.0'
    recording_control=await receive('recording');assert recording_control['store_id']==STORE
    await receive('scene')
    for timestamp in TIMES:
     await send(type='time_request',timeline='log_time',t=timestamp,mode='paused');scene=await receive('scene',lambda v:v['t']==timestamp)
     parts=[]
     for entity in scene['entities']:
      parts.append(entity)
      parts.extend(dict(entity,**attachment)for attachment in entity.get('attachments',[]))
     point=next(p for p in parts if p['kind']=='points'and p.get('blob_ids'));blob=point['blob_ids'][0]
     await send(type='blob_request',blob_ids=[blob])
     for _ in range(8192):
      item=await asyncio.wait_for(ws.recv(),30)
      if not isinstance(item,bytes):
       control=json.loads(item);assert control['type']!='error',control;continue
      if struct.unpack_from('<Q',item,8)[0]==blob:break
     else:raise AssertionError('Original PNTS admission exhausted')
     assert item[:4]==b'PNTS'and len(item)>=72
     n,flags=struct.unpack_from('<II',item,24+36);assert 0<n<=1000 and flags in (1,3,5)
     assert len(item)==24+48+n*(16 if flags==5 else 12)
     samples.append(dict(cursor=timestamp,entity_idx=point['entity_idx'],entity_path=point['params']['entity_path'],blob_id=blob,count=n,sha256=hashlib.sha256(item).hexdigest(),scene_kinds=sorted(set(p['kind']for p in parts))))
    assert samples[0]['sha256']==samples[2]['sha256'],'Repeated original source seek changed delivered bytes'
    assert len(set(p['sha256']for p in samples))>=2,'Different source cursors never changed original delivered cloud'
   result=dict(result='passed',source=str(recording),source_sha256=SHA,store_id=STORE,binary=str(binary),binary_sha256=digest(binary),worker_sha256=digest(binary.with_name('rerun-xr-audio-worker')),protocol='rerun-xr/1',samples=samples,repeat_reverse_seeks=True,synthetic_source=False,physical_robot_connected=False,hardware_verified=False)
   output.write_text(json.dumps(result,indent=2)+'\n');print(json.dumps(result,indent=2));return result
  finally:
   process.terminate()
   try:process.wait(timeout=10)
   except subprocess.TimeoutExpired:process.kill();process.wait()
def main():
 parser=argparse.ArgumentParser();parser.add_argument('--binary',type=Path,required=True);parser.add_argument('--recording',type=Path,required=True);parser.add_argument('--output',type=Path,required=True);parser.add_argument('--paging-cache',type=Path,required=True);args=parser.parse_args()
 asyncio.run(verify(args.binary.resolve(),args.recording.resolve(),args.output.resolve(),args.paging_cache.resolve()))
if __name__=='__main__':main()
