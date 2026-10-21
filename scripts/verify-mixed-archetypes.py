#!/usr/bin/env python3
"""Original SDK multi-archetype /shared rows through ordinary recorded views; owns/reaps host."""
import argparse,asyncio,hashlib,io,json,math,os,secrets,socket,struct,subprocess,time,urllib.request
from pathlib import Path
import websockets
from PIL import Image

def parts(scene):return [dict(p,view_id=e['view_id'],entity_idx=e['entity_idx'])for e in scene['entities']for p in [e]+e.get('attachments',[])]
def points(body):
 lo=struct.unpack_from('<3f',body);scale=struct.unpack_from('<3f',body,24);n,flags,radius=struct.unpack_from('<IIf',body,36)
 assert n==2 and flags in(1,3,5)and radius>0
 xyz=[tuple(lo[a]+struct.unpack_from('<H',body,48+i*8+a*2)[0]*scale[a]for a in range(3))for i in range(n)]
 colors=[list(body[48+n*8+i*4:48+n*8+i*4+4])for i in range(n)]
 return xyz,colors

def image(body):
 w,h,fmt,space,reserved=struct.unpack_from('<HHBBH',body);assert(w,h,space,reserved)==(2,2,1,0)
 if fmt==4:assert len(body)==24;return [list(body[i:i+4])for i in range(8,len(body),4)]
 assert fmt==2,'RGBA alpha requires lossless raw/PNG';return[list(v)for v in Image.open(io.BytesIO(body[8:])).convert('RGBA').getdata()]

def series(body):
 view,count=struct.unpack_from('<II',body);at=8;result=[]
 for _ in range(count):
  idx,n,flags=struct.unpack_from('<III',body,at);at+=12;assert flags<=7
  times=struct.unpack_from('<'+'q'*n,body,at);at+=n*8
  low=struct.unpack_from('<'+'f'*n,body,at);at+=n*4;high=struct.unpack_from('<'+'f'*n,body,at);at+=n*4
  if flags&1:at+=n*8
  values=struct.unpack_from('<'+'f'*n,body,at)if flags&4 else low
  if flags&4:at+=n*4
  breaks=list(body[at:at+n])if flags&2 else None
  if flags&2:at+=n
  result.append(dict(id=idx,times=times,low=low,high=high,values=values,breaks=breaks))
 assert at==len(body);return view,result

class Peer:
 def __init__(self,ws):self.ws=ws;self.blobs={};self.blueprint=None;self.binary=0
 async def send(self,**v):await self.ws.send(json.dumps(v)+'\n')
 async def next(self):
  raw=await asyncio.wait_for(self.ws.recv(),60)
  if isinstance(raw,bytes):
   kind,minor,flags,blob,entity,size=struct.unpack_from('<4sHHQII',raw);assert len(raw)==24+size and flags==0
   self.blobs[blob]=(kind,minor,entity,raw[24:]);self.binary+=1;return None
  value=json.loads(raw)
  assert value['type']!='error',value
  if value['type']=='blueprint':self.blueprint=value
  return value
 async def until(self,kind,pred=lambda v:True):
  for _ in range(1000):
   v=await self.next()
   if v is not None and v['type']==kind and pred(v):return v
  raise AssertionError('Missing '+kind)
 async def ready(self,scene):
  ids={i for p in parts(scene)for i in p['blob_ids']+p.get('resource_blob_ids',[])}
  missing=ids-self.blobs.keys()
  if missing:await self.send(type='blob_request',blob_ids=sorted(missing))
  while not ids<=self.blobs.keys():await self.next()
  return scene
 async def seek(self,t):
  await self.send(type='time_request',timeline='frame',t=t,mode='paused');await self.until('time',lambda v:v['t']==t)
  return await self.ready(await self.until('scene',lambda v:v['t']==t))

def verify(peer,scene,ref,views,identity=None,hidden=None):
 t=scene['t'];rows={r['frame']:r for r in ref['rows']};allparts=parts(scene);source=[p for p in allparts if p['params'].get('entity_path')=='/shared'];assert not any(p['kind']=='unsupported'for p in source),source
 known_ids={p['entity_idx']for p in source};assert len(known_ids)==1,source
 source_id=next(iter(known_ids));assert identity is None or source_id==identity
 for p in source:assert p['view_id'] in views.values() and (hidden is None or p['view_id']!=hidden)
 alive=t<10 or t>=20;epoch=20 if t>=20 else 0
 for view,kind in [('Spatial3D','points'),('Spatial2D','image')]:
  variants=[p for p in source if p['view_id']==views[view]and p['kind']==kind]
  if views[view]==hidden:assert not variants;continue
  assert len(variants)==int(alive),(t,view,variants)
  if not alive:continue
  p=variants[0];assert p['blob_ids'];assert len(p['blob_ids'])==1
  blob=peer.blobs[p['blob_ids'][0]];assert blob[2]==source_id
  if kind=='points':
   assert blob[0]==b'PNTS';xyz,rgba=points(blob[3]);actual=sorted(zip(xyz,rgba));expected=sorted(zip(rows[epoch]['points'],[[255,80,0,255],[0,180,255,255]]));assert all(all(abs(x-y)<1e-5 for x,y in zip(a[0],b[0]))and a[1]==b[1]for a,b in zip(actual,expected)),(t,actual,expected)
  else:assert blob[0]==b'IMG 'and image(blob[3])==rows[epoch]['rgba']
  # Multiple compatible views must reference the original immutable payload, not create view-tagged clones.
  for other in source:
   if other['kind']==kind:assert other['blob_ids']==p['blob_ids']
 doc=next(p for p in source if p['view_id']==views['TextDocument']and p['kind']=='text_document')
 document=doc['params']['document']
 if t==10:assert document is None
 else:assert document['text']==rows[t]['text']and document['entity_idx']==source_id and document['entity_path']=='/shared'
 plot=next(p for p in source if p['view_id']==views['TimeSeries']and p['kind']=='series')
 channels=plot['params']['channels'];assert len(channels)==1 and channels[0]['entity_idx']==source_id and channels[0]['entity_path']=='/shared'
 view,data=series(peer.blobs[plot['blob_ids'][0]][3]);assert view==views['TimeSeries']and len(data)==1
 expected=[(r['frame'],r['scalar'])for r in ref['rows']if 'scalar'in r]
 actual=list(zip(data[0]['times'],data[0]['values']));assert actual==expected,(actual,expected)
 assert all(a==b for a,b in zip(data[0]['low'],data[0]['high']))
 return source_id,{(p['view_id'],p['kind']):tuple(p['blob_ids'])for p in source}

async def exercise(a,token,ref):
 async with websockets.connect(a.url,max_size=8*1024*1024,max_queue=4,ping_interval=None)as ws:
  peer=Peer(ws);await peer.send(type='hello_request',protocol='rerun-xr/1',token=token,max_minor=1,extensions=['multi_view','entity_attachments','instance_poses','recorded_blueprint','rich_series'],ts_client=time.time())
  hello=await peer.until('hello');assert {'multi_view','recorded_blueprint','rich_series'}<=set(hello['extensions']);await peer.until('blueprint');bp=peer.blueprint;assert bp.get('recorded')is True or bp.get('layout_source')=='recorded' or len(bp.get('containers',[]))==2
  views={v['class']:v['view_id']for v in bp['views']};assert set(views)=={'Spatial3D','Spatial2D','TextDocument','TimeSeries'}
  await peer.ready(await peer.until('scene'));await peer.send(type='plot_window_request',view_id=views['TimeSeries'],start=0,end=26,pixels=640);await peer.ready(await peer.until('scene',lambda v:any(p['kind']=='series'and p['params'].get('window')==[0,26]for p in parts(v))))
  identity=None;repeat={};checks=0
  for t in ref['seek_order']:
   scene=await peer.seek(t);identity,blobs=verify(peer,scene,ref,views,identity);checks+=1
   if t in repeat:assert repeat[t]==blobs,'Repeated seek changed immutable resources'
   repeat[t]=blobs
  # One presentation can be hidden without affecting the other compatible classes on the source.
  for name in ['Spatial2D','Spatial3D']:
   hidden=views[name];await peer.send(type='subscribe_request',views=[v for v in views.values()if v!=hidden]);await peer.until('subscription');scene=await peer.ready(await peer.until('scene'));verify(peer,scene,ref,views,identity,hidden);assert all(p['view_id']!=hidden for p in parts(scene));checks+=1
   await peer.send(type='subscribe_request',views=list(views.values()));await peer.until('subscription');scene=await peer.ready(await peer.until('scene'));verify(peer,scene,ref,views,identity);checks+=1
  return dict(checks=checks,seeks=len(ref['seek_order']),source_entity_idx=identity,original_views=views,exact_image_points_documents_scalars=True,repeat_reverse_clear_recreate=True,one_view_hidden_others_retained=True,immutable_blob_identity=True)

async def run(a):
 ref=json.loads(a.reference.read_text());assert ref['synthetic'];assert hashlib.sha256(a.recording.read_bytes()).hexdigest()==ref['rrd_sha256'];a.output.parent.mkdir(parents=True,exist_ok=True);token=secrets.token_hex(24);process=None
 try:
  with socket.socket()as s:s.bind(('127.0.0.1',0));port=s.getsockname()[1]
  a.url=f'ws://127.0.0.1:{port}/ws';log=a.output.with_suffix('.server.log').open('w')
  process=subprocess.Popen([str(a.server),'--file',str(a.recording),'--bind',f'127.0.0.1:{port}','--status-bind','127.0.0.1:0','--no-discovery','--replay-memory-mib','768','--paging-cache',str(a.output.parent/'page-cache')]+(['--eager-file']if a.eager else[]),env=dict(os.environ,RERUN_XR_TOKEN=token),stdout=log,stderr=subprocess.STDOUT)
  deadline=time.monotonic()+180
  while True:
   assert process.poll()is None,'Server exited; see log'
   try:
    with urllib.request.urlopen(f'http://127.0.0.1:{port}/health',timeout=1):break
   except OSError:pass
   assert time.monotonic()<deadline,'Startup deadline';await asyncio.sleep(.2)
  result=await exercise(a,token,ref);report=dict(result='passed',synthetic=True,authentic_demo_evidence=False,rrd_sha256=ref['rrd_sha256'],eager=a.eager,hardware_verified=False,**result);a.output.write_text(json.dumps(report,indent=2)+'\n');print(json.dumps(report))
 finally:
  if process:
   process.terminate()
   try:process.wait(timeout=10)
   except subprocess.TimeoutExpired:process.kill();process.wait()
   a.output.with_suffix('.shutdown.json').write_text(json.dumps(dict(pid=process.pid,reaped=True,exit_code=process.returncode))+'\n');log.close()
if __name__=='__main__':
 p=argparse.ArgumentParser(description=__doc__);p.add_argument('--server',type=Path,required=True);p.add_argument('--recording',type=Path,required=True);p.add_argument('--reference',type=Path,required=True);p.add_argument('--output',type=Path,required=True);p.add_argument('--eager',action='store_true');asyncio.run(run(p.parse_args()))
