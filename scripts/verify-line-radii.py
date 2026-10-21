#!/usr/bin/env python3
"""Original SDK line/arrow rows over ordinary eager/paged replay; owns and reaps its host."""
import argparse,asyncio,hashlib,json,math,os,secrets,socket,struct,subprocess,time,urllib.request
from pathlib import Path
import websockets

def parts(scene):return [dict(p,view_id=e['view_id'],entity_idx=e['entity_idx']) for e in scene['entities'] for p in [e]+e.get('attachments',[])]
class Peer:
 def __init__(self,ws):self.ws=ws;self.blobs={};self.blueprint=None;self.binary=0
 async def send(self,**v):await self.ws.send(json.dumps(v)+'\n')
 async def next(self):
  raw=await asyncio.wait_for(self.ws.recv(),60)
  if isinstance(raw,bytes):
   kind,minor,flags,blob,entity,size=struct.unpack_from('<4sHHQII',raw);assert len(raw)==24+size and flags==0
   assert kind in (b'LINE',b'INST',b'POSE'),kind
   self.blobs[blob]=(kind,minor,entity,raw[24:]);self.binary+=1;return None
  value=json.loads(raw)
  if value['type']=='blueprint':self.blueprint=value
  return value
 async def until(self,kind,predicate=lambda v:True):
  for _ in range(1000):
   value=await self.next()
   if value is None:continue
   assert value['type']!='error',value
   if value['type']==kind and predicate(value):return value
  raise AssertionError('Missing '+kind)
 async def ready(self,scene):
  ids={i for p in parts(scene) for i in p['blob_ids']+p.get('resource_blob_ids',[])}
  missing=ids-self.blobs.keys()
  if missing:await self.send(type='blob_request',blob_ids=sorted(missing))
  while not ids<=self.blobs.keys():
   value=await self.next();assert value is None or value['type']!='error',value
  return scene
 async def seek(self,t):
  await self.send(type='time_request',timeline='frame',t=t,mode='paused');await self.until('time',lambda v:v['t']==t)
  return await self.ready(await self.until('scene',lambda v:v['t']==t))

def line(payload):
 n,count,flags,radius=struct.unpack_from('<IIIf',payload);assert n>0 and flags in (0,4,8,16)
 offsets=struct.unpack_from('<'+'I'*(n+1),payload,16);assert offsets[0]==0 and offsets[-1]==count
 at=20+n*4;colors=[list(payload[at+count*12+i*4:at+count*12+i*4+4])for i in range(n)]
 tail=at+count*12+n*4;values=struct.unpack_from('<'+'I'*((len(payload)-tail)//4),payload,tail)
 assert len(payload)==tail+(n if flags==8 else count if flags==16 else 0)*4
 return flags,values,colors

def verify(peer,scene,reference):
 checks=0;rows=reference['source_rows'];groups={}
 for part in parts(scene):groups.setdefault(part['params'].get('entity_path'),[]).append(part)
 for path,variants in groups.items():
  if not path or not path.startswith('/world/lines/'):continue
  assert len(variants)==2 and len({p['entity_idx']for p in variants})==1
  assert variants[0]['blob_ids']==variants[1]['blob_ids'],'Views duplicated immutable resources'
  assert all(p['kind']=='lines'for p in variants)
  p=variants[0];blob=p['blob_ids'][0];kind,minor,entity,payload=peer.blobs[blob];assert kind==b'LINE'and minor==1 and entity==p['entity_idx']
  flags,values,colors=line(payload);assert flags==8
  originals=[r for r in rows if r['entity_path']==path and r.get('radii_bits') and r['time']==scene['t']]
  assert len(originals)==1;original=originals[0];assert original['row_id'].startswith('row_')and len(original['row_id'])==36
  expected=original['radii_bits'];n=struct.unpack_from('<I',payload)[0];expected=tuple(expected[min(i,len(expected)-1)]for i in range(n))
  assert values==expected,(path,values,expected);checks+=n
  if path.endswith('/world'):assert colors==[[255,40,80,255],[40,180,220,255]]
 for p in groups.get('/world/arrows/mixed',[]):
  assert p['kind']=='instances'and len(p['blob_ids'])==4
  result=[]
  for blob in p['blob_ids']:
   kind,minor,entity,payload=peer.blobs[blob];primitive,flags,reserved,n=struct.unpack_from('<BBHI',payload);assert kind==b'INST'and reserved==0 and entity==p['entity_idx'];assert minor==int(flags in (1,4));result.append((primitive,flags,n));checks+=1
  assert result==[(3,4,1),(4,4,1),(3,1,2),(4,1,2)]
 return checks

async def exercise(a,token,reference):
 extensions=['line_radii','arrow_radii','instance_picking','selection','multi_view','entity_attachments','instance_poses','recorded_blueprint']
 count=0;identities={};repeat={}
 async with websockets.connect(a.url,max_size=4*1024*1024,max_queue=4,ping_interval=None)as ws:
  p=Peer(ws);await p.send(type='hello_request',protocol='rerun-xr/1',token=token,max_minor=1,extensions=extensions,ts_client=time.time())
  hello=await p.until('hello');assert {'line_radii','arrow_radii','instance_picking'}<=set(hello['extensions'])
  await p.until('blueprint');views=[v['view_id']for v in p.blueprint['views']if v['class']=='Spatial3D'];assert len(views)==2
  await p.ready(await p.until('scene'))
  for t in [15,0,5,10,15,5,15]:
   scene=await p.seek(t)
   if t==10:assert not any(p['params'].get('entity_path','').startswith('/world/')and p['kind']in('lines','instances')for p in parts(scene));continue
   count+=verify(p,scene,reference)
   for part in parts(scene):
    key=(part['view_id'],part['params'].get('entity_path'));old=identities.setdefault(key,part['entity_idx']);assert old==part['entity_idx']
   if t==15:
    blobs={p['params'].get('entity_path'):p['blob_ids']for p in parts(scene)}
    if repeat:assert blobs==repeat
    repeat=blobs
  arrow=next(p for p in parts(scene)if p['kind']=='instances'and p['view_id']==views[0]);blob=arrow['blob_ids'][2]
  request=dict(type='select_request',request_id=91,offer_id=scene['selection_offer'],view_id=arrow['view_id'],entity_idx=arrow['entity_idx'],entity_path=arrow['params']['entity_path'],space_origin='/',sample_time=scene['t'],hit=dict(kind='instance',primitive_index=1,pose_index=0,blob_id=blob,pos=[11,20,32]))
  await p.send(**request);ack=await p.until('selection');assert ack['hit']['primitive_index']==1 and ack['hit']['kind']=='instance'and ack['hit']['index_semantics']=='delivered resource primitive; not an original source instance';count+=1
  request['request_id']=92;request['hit']['primitive_index']=2;await p.send(**request)
  for _ in range(30):
   error=await p.next()
   if error and error['type']=='error':break
  else:raise AssertionError('Out-of-range instance accepted')
  await p.send(type='subscribe_request',views=[views[0]]);await p.until('subscription');one=await p.ready(await p.until('scene'));assert all(v['view_id']==views[0]for v in parts(one))
  await p.send(type='subscribe_request',views=[]);await p.until('subscription');before=p.binary;hidden=await p.until('scene');assert hidden['entities']==[]and before==p.binary
  await p.send(type='subscribe_request',views=views);await p.until('subscription');await p.ready(await p.until('scene'))
 async with websockets.connect(a.url,max_size=4*1024*1024,max_queue=4,ping_interval=None)as ws:
  p=Peer(ws);await p.send(type='hello_request',protocol='rerun-xr/1',token=token,max_minor=0,extensions=extensions,ts_client=time.time());hello=await p.until('hello');assert 'line_radii'not in hello['extensions']and'instance_picking'not in hello['extensions'];await p.until('blueprint');scene=await p.ready(await p.until('scene'))
  assert any(v['kind']=='unsupported'and'line_radii'in(v['params'].get('reason')or'')for v in parts(scene))
  arrows=[v for v in parts(scene)if v['params'].get('entity_path')=='/world/arrows/mixed'];assert arrows and all(len(v['blob_ids'])==2 and'Screen-space'in v['params']['reason']for v in arrows)
 return dict(checks=count,seeks=7,views=2,immutable_resources_shared=True,hidden_extraction_suppressed=True,delivered_instance_selection=True,legacy_diagnostics=True)

async def run(a):
 a.output.parent.mkdir(parents=True,exist_ok=True);reference=json.loads(a.reference.read_text());token=secrets.token_hex(24);process=None
 with a.output.with_suffix('.server.log').open('w')as log:
  try:
   with socket.socket()as listener:listener.bind(('127.0.0.1',0));port=listener.getsockname()[1]
   a.url=f'ws://127.0.0.1:{port}/ws'
   command=[str(a.server),'--file',str(a.recording),'--bind',f'127.0.0.1:{port}','--status-bind','127.0.0.1:0','--no-discovery','--replay-memory-mib','768','--paging-cache',str(a.output.parent/'page-cache')]+(['--eager-file']if a.eager else[])
   process=subprocess.Popen(command,env=dict(os.environ,RERUN_XR_TOKEN=token),stdout=log,stderr=subprocess.STDOUT);until=time.monotonic()+180
   while True:
    assert process.poll()is None,'Server exited; see log'
    try:
     with urllib.request.urlopen(f'http://127.0.0.1:{port}/health',timeout=1):break
    except OSError:pass
    assert time.monotonic()<until,'Source startup deadline';await asyncio.sleep(.2)
   result=await exercise(a,token,reference)
   with a.recording.open('rb')as stream:digest=hashlib.file_digest(stream,'sha256').hexdigest()
   report=dict(result='passed',recording_sha256=digest,eager=a.eager,synthetic=True,physical_headset=False,**result);a.output.write_text(json.dumps(report,indent=2)+'\n');print(json.dumps(report))
  finally:
   if process:
    process.terminate()
    try:process.wait(timeout=10)
    except subprocess.TimeoutExpired:process.kill();process.wait()
    a.output.with_suffix('.shutdown.json').write_text(json.dumps(dict(pid=process.pid,reaped=True,exit_code=process.returncode))+'\n')
if __name__=='__main__':
 p=argparse.ArgumentParser(description=__doc__);p.add_argument('--server',type=Path,required=True);p.add_argument('--recording',type=Path,required=True);p.add_argument('--reference',type=Path,required=True);p.add_argument('--output',type=Path,required=True);p.add_argument('--eager',action='store_true');asyncio.run(run(p.parse_args()))
