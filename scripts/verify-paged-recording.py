#!/usr/bin/env python3
"""Ordinary-file WS replay checks against a named authentic local source/spec."""
import argparse,asyncio,hashlib,json,os,resource,secrets,socket,struct,subprocess,sys,time,urllib.request
from pathlib import Path
import websockets
p=argparse.ArgumentParser();p.add_argument('spec',type=Path);p.add_argument('--binary',type=Path,required=True);p.add_argument('--output',type=Path,required=True);p.add_argument('--memory-mib',type=int,default=768);p.add_argument('--require-over-budget',action='store_true');args=p.parse_args();spec=json.loads(args.spec.read_text());source=Path(spec['source_file']);budget=args.memory_mib*1024*1024
source_sha256=hashlib.file_digest(source.open('rb'),'sha256').hexdigest()
if spec.get('source_sha256'):assert source_sha256==spec['source_sha256'],'Original recording checksum differs'
if args.require_over_budget:assert source.stat().st_size>budget
async def verify(url,token):
 async with websockets.connect(url,max_size=64*1024*1024+24,open_timeout=30) as ws:
  states=[]
  async def send(**values):await ws.send(json.dumps(values)+'\n')
  async def take(kind,predicate=lambda value:True):
   deadline=time.monotonic()+180
   while True:
    raw=await asyncio.wait_for(ws.recv(),max(.01,deadline-time.monotonic()))
    if isinstance(raw,bytes):raise AssertionError('Unrequested binary frame')
    value=json.loads(raw)
    if value['type']=='error':raise AssertionError(value)
    if value['type']=='replay_state':states.append(value)
    if value['type']==kind and predicate(value):return value
  await send(type='hello_request',protocol='rerun-xr/1',token=token,ts_client=time.time(),max_minor=1,extensions=['paged_replay','multi_view','entity_attachments','typed_depth','instance_poses','capsule_dimensions'],budgets={'max_points':1000000})
  hello=await take('hello');assert 'paged_replay' in hello['extensions'];recording=await take('recording');assert not spec.get('store_id') or recording['store_id']==spec['store_id'];await take('scene')
  seen={};matrix=[]
  for cursor in spec['cursors']:
   await send(type='time_request',timeline=spec['timeline'],t=cursor,mode='paused');scene=await take('scene',lambda value:value['timeline']==spec['timeline'] and value['t']==cursor)
   parts=[]
   for entity in scene['entities']:
    parts.append(entity)
    parts.extend(dict(entity,**part) for part in entity.get('attachments',[]))
   paths={part.get('params',{}).get('entity_path') for part in parts};assert set(spec['required_paths'])<=paths,(paths,spec['required_paths'])
   ids=sorted({blob for part in parts for blob in part.get('blob_ids',[])+part.get('resource_blob_ids',[])})
   hashes={};size=0
   for first in range(0,len(ids),256):
    wanted=set(ids[first:first+256]);await send(type='blob_request',blob_ids=sorted(wanted))
    while wanted:
     raw=await asyncio.wait_for(ws.recv(),60)
     if isinstance(raw,str):
      value=json.loads(raw)
      if value['type']=='error':raise AssertionError(value)
      if value['type']=='replay_state':states.append(value)
      continue
     fourcc,minor,flags,blob,entity,length=struct.unpack_from('<4sHHQII',raw);assert blob in wanted and len(raw)==length+24 and minor<=1
     wanted.remove(blob);hashes[str(blob)]=hashlib.sha256(raw).hexdigest();size+=len(raw)
   if cursor in seen:assert hashes==seen[cursor],'Repeat/reverse changed immutable bytes'
   seen[cursor]=hashes;matrix.append({'cursor':cursor,'bytes':size,'resources':len(ids),'parts':[{'path':part.get('params',{}).get('entity_path'),'kind':part['kind'],'view_id':part['view_id'],'source_time':part.get('params',{}).get('sample_time')} for part in parts]})
  assert any(value['state']=='ready' and value['mode']=='paged' for value in states)
  peak=max(value['progress']['peak_bytes'] for value in states);assert peak<=budget
  return {'passed':True,'synthetic':False,'source_file':str(source),'source_bytes':source.stat().st_size,'shared_budget_bytes':budget,'charged_peak_bytes':peak,'seek_matrix':matrix}
with socket.socket() as listener:listener.bind(('127.0.0.1',0));port=listener.getsockname()[1]
args.output.parent.mkdir(parents=True,exist_ok=True)
binary_sha256=hashlib.file_digest(args.binary.open('rb'),'sha256').hexdigest()
token=secrets.token_urlsafe(32);env=dict(os.environ,RERUN_XR_TOKEN=token)
with args.output.with_suffix('.server.log').open('w') as log,subprocess.Popen([str(args.binary),'--file',str(source),'--bind',f'127.0.0.1:{port}','--replay-memory-mib',str(args.memory_mib),'--paging-cache',str(args.output.parent/'source-cache')],env=env,stdout=log,stderr=log) as server:
 try:
  for _ in range(600):
   if server.poll() is not None:raise RuntimeError('Authentic source server exited')
   try:urllib.request.urlopen(f'http://127.0.0.1:{port}/health',timeout=1);break
   except OSError:time.sleep(.1)
  result=asyncio.run(verify(f'ws://127.0.0.1:{port}/ws',token))
 finally:
  server.terminate()
  try:server.wait(timeout=30)
  except subprocess.TimeoutExpired:server.kill();server.wait()
result['binary_sha256']=binary_sha256
result['source_sha256']=hashlib.file_digest(source.open('rb'),'sha256').hexdigest()
result['hardware_verified']=False
result['process_peak_rss_bytes']=resource.getrusage(resource.RUSAGE_CHILDREN).ru_maxrss*(1 if sys.platform=='darwin' else 1024);assert result['process_peak_rss_bytes']<=budget
assert result['source_sha256']==source_sha256,'Source recording was modified'
args.output.write_text(json.dumps(result,indent=2));print(json.dumps(result))
