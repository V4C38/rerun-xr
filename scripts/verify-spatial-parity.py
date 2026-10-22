#!/usr/bin/env python3
"""Native axes, clamped primitives, and original SDK rows over ordinary eager/paged replay; owns and reaps its host."""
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
   assert kind in (b'LINE',b'INST',b'POSE',b'MESH'),kind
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

async def exercise(a,token,reference):
 extensions=['transform_axes','line_radii','multi_view','entity_attachments','instance_poses','retained_placements','recorded_blueprint']
 count=0;ids={};original=None
 async with websockets.connect(a.url,max_size=4*1024*1024,max_queue=4,ping_interval=None) as ws:
  p=Peer(ws);await p.send(type='hello_request',protocol='rerun-xr/1',token=token,max_minor=1,extensions=extensions,ts_client=time.time())
  hello=await p.until('hello');assert 'transform_axes' in hello['extensions']
  await p.until('blueprint');views=[v['view_id']for v in p.blueprint['views']if v['class']=='Spatial3D'];assert len(views)==2,p.blueprint
  await p.ready(await p.until('scene'))
  for t in [0,6,12,24,6,0]:
   scene=await p.seek(t);rows=parts(scene)
   if t==0:
    wire=next(v for v in rows if v['params'].get('entity_path')=='/wires'and v['view_id']==views[0]and v['kind']=='lines')
    encoded=[]
    for blob in wire['blob_ids']:
     kind,minor,entity,payload=p.blobs[blob];encoded.append((struct.pack('<4sHHQII',kind,minor,0,blob,entity,len(payload))+payload).hex())
    a.output.with_suffix('.render.json').write_text(json.dumps(dict(synthetic=True,entity_idx=wire['entity_idx'],frames=encoded,source=wire['params']['entity_path']),indent=2)+'\n')
   for row in rows:
    path=row['params'].get('entity_path');key=(row['view_id'],path)
    if path:assert ids.setdefault(key,row['entity_idx'])==row['entity_idx']
   axis=[v for v in rows if v['params'].get('entity_path')=='/axes' and v['kind']=='lines']
   if t==12:assert not axis;continue
   assert len(axis)==2,axis
   assert axis[0]['entity_idx']==axis[1]['entity_idx']and axis[0]['blob_ids']==axis[1]['blob_ids']
   for row in axis:
    draws=row['params']['axes_draws'];assert len(draws)==1
    draw=draws[0];blob=draw['blob_id'];kind,minor,entity,payload=p.blobs[blob]
    assert kind==b'LINE'and minor==0 and entity==row['entity_idx']
    n,vertices,flags,radius=struct.unpack_from('<IIIf',payload);assert(n,vertices,flags,radius)==(3,6,4,1.)
    xyz=struct.unpack_from('<18f',payload,32);assert xyz[3]==(-2. if t==24 else 1.)
    assert list(payload[-12:])==[255,105,129,255,0,178,102,255,122,149,255,255]
    golden=next(case for case in reference['cases']if case['name']==('axes_-2.0'if t==24 else'axes_1.0'));assert payload==bytes.fromhex(golden['frame_hex'])[24:]
    matrix=draw['presentation']['axis_frames'][0]['root_from_axes'];assert matrix[9:]==([4.,2.,3.]if t==6 else[1.,2.,3.]),matrix
    assert draw['presentation']['show_frame'] is True
    assert len(row['blob_ids'])==(1 if t==24 else 2)
    if t!=24:
     if original is None:original=blob
     assert blob==original,'Current TF re-encoded immutable axes'
     regular=next(b for b in row['blob_ids']if b!=blob);_,m,_,body=p.blobs[regular]
     assert struct.unpack_from('<IIIf',body)==(1,2,0,.05000000074505806)
    count+=9
   for path in ['/wires','/zero','/solids']:
    candidates=[row for row in rows if row['params'].get('entity_path')==path and row['kind']in('lines','instances','mesh')]
    assert len(candidates)==2,(path,candidates)
    assert candidates[0]['entity_idx']==candidates[1]['entity_idx']and candidates[0]['blob_ids']==candidates[1]['blob_ids']
    count+=2
    if path=='/wires':
     colors=[]
     for blob in candidates[0]['blob_ids']:
      _,minor,_,payload=p.blobs[blob];n,points,flags,radius=struct.unpack_from('<IIIf',payload);at=20+n*4+points*12;colors.extend(tuple(payload[at+i*4:at+i*4+4])for i in range(n))
     assert colors.count((240,120,30,255))==12 and colors.count((30,180,170,255))==24 and len(colors)==36,colors
    if path=='/zero':
     for blob in candidates[0]['blob_ids']:
      _,minor,_,payload=p.blobs[blob];n,points,flags,radius=struct.unpack_from('<IIIf',payload);assert minor==1 and flags==8
      bits=struct.unpack_from('<'+'I'*n,payload,20+n*4+points*12+n*4);assert all(value==0x80000000 for value in bits)

  await p.send(type='subscribe_request',views=views[:1]);await p.until('subscription');one=await p.ready(await p.until('scene'));assert all(v['view_id']==views[0]for v in parts(one))
  await p.send(type='subscribe_request',views=[]);await p.until('subscription');before=p.binary;hidden=await p.until('scene');assert hidden['entities']==[]and p.binary==before
  await p.send(type='subscribe_request',views=views);await p.until('subscription');await p.ready(await p.until('scene'))
 for minor in [0,1]:
  async with websockets.connect(a.url,max_size=4*1024*1024,max_queue=4,ping_interval=None) as ws:
   p=Peer(ws);await p.send(type='hello_request',protocol='rerun-xr/1',token=token,max_minor=minor,extensions=[v for v in extensions if v!='transform_axes'],ts_client=time.time())
   hello=await p.until('hello');assert 'transform_axes'not in hello['extensions'];await p.until('blueprint');scene=await p.ready(await p.until('scene'))
   same_source=[v for v in parts(scene)if v['params'].get('entity_path')=='/axes'];legacy=[v for v in same_source if v['kind']=='lines'];assert legacy and all('transform_axes'in(v['params'].get('reason')or'')and'axes_draws'not in v['params']and len(v['blob_ids'])==1 for v in legacy),(minor,legacy)
   assert all(v['kind']in('lines','labels')and'axes_draws'not in v['params']for v in same_source),(minor,same_source)
   for row in same_source:
    if row['kind']=='labels':assert row['blob_ids']==[]and row['params'].get('source_kind')=='TransformAxes3D'and all(label['text']=='tf#/axes'and label['anchor']==[1.,2.,3.]for label in row['labels']),row
   for row in legacy:
    kind,_,_,payload=p.blobs[row['blob_ids'][0]];assert kind==b'LINE'and struct.unpack_from('<II',payload)==(1,2),'Legacy peer received unavailable axes instead of its compatible ordinary line'
 return dict(checks=count,seeks=6,views=2,immutable_resources_shared=True,hidden_extraction_suppressed=True,legacy_diagnostics=True)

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
