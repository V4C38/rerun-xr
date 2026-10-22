#!/usr/bin/env python3
"""Ordinary CLI import acceptance against licensed source files, not generated sensor rows."""
import argparse,asyncio,hashlib,json,os,re,secrets,socket,struct,subprocess,time,urllib.request,urllib.parse,threading,http.server as httpserver,functools
from pathlib import Path
import websockets

def parts(scene):return [dict(p,view_id=e['view_id'],entity_idx=e['entity_idx'])for e in scene['entities']for p in [e]+e.get('attachments',[])]
class Client:
 def __init__(self,ws):self.ws=ws;self.binary={};self.recordings=None;self.recording=None;self.blueprint=None;self.video=[];self.time=None
 async def send(self,**v):await self.ws.send(json.dumps(v)+'\n')
 async def next(self):
  raw=await asyncio.wait_for(self.ws.recv(),60)
  if isinstance(raw,bytes):
   fourcc,minor,flags,blob,entity,size=struct.unpack_from('<4sHHQII',raw);assert flags==0 and len(raw)==24+size
   self.binary[blob]=raw;return None
  v=json.loads(raw)
  assert v['type']not in ('error','request_failed','network_budget_unsatisfiable'),v
  if v['type']=='recordings':self.recordings=v
  if v['type']=='recording':self.recording=v
  if v['type']=='blueprint':self.blueprint=v
  if v['type']=='video_stream':self.video.append(v)
  if v['type']=='time':self.time=v
  return v
 async def until(self,kind):
  for _ in range(2000):
   v=await self.next()
   if v and v['type']==kind:return v
  raise AssertionError('Missing '+kind)
 async def scene(self):return await self.until('scene')
async def verify_episode_scalars(c,scene,expected):
 plots=[p for p in parts(scene)if p['kind']=='series'];assert plots,scene
 first=next(t['range'][0]for t in c.recording['timelines']if t['name']==c.time['timeline'])
 views={p['view_id']for p in plots}
 for view in views:await c.send(type='plot_window_request',view_id=view,start=first,end=first+1,pixels=640);scene=await c.scene()
 plots=[p for p in parts(scene)if p['kind']=='series'];ids={i for p in plots for i in p['blob_ids']};await c.send(type='blob_request',blob_ids=list(ids))
 while not ids<=c.binary.keys():await c.next()
 checked=set()
 for p in plots:
  styles={row['series_idx']:row for row in p['params']['channels']}
  for blob in p['blob_ids']:
   frame=c.binary[blob];assert frame[:4]==b'SERS';_,count=struct.unpack_from('<II',frame,24);at=32
   for _ in range(count):
    identity,n,flags=struct.unpack_from('<III',frame,at);at+=12;times=struct.unpack_from('<'+'q'*n,frame,at);at+=8*n;lo=struct.unpack_from('<'+'f'*n,frame,at);at+=4*n;hi=struct.unpack_from('<'+'f'*n,frame,at);at+=4*n
    at+=8*n if flags&1 else 0;at+=4*n if flags&4 else 0;at+=n if flags&2 else 0
    style=styles[identity];path=style['entity_path'];column=style['column']
    if path in('/action','/observation.state'):
     value=expected[path[1:]][column];assert n>0 and times[0]==first,(style,times,first)
     assert struct.pack('<f',lo[0])==struct.pack('<f',hi[0])==struct.pack('<f',value),(style,lo,hi,value)
     checked.add((path,column))
   assert at==len(frame)
 assert len(checked)==38,checked
 return len(checked)


async def verify_sequence_stream_keyframe(c,timeline):
 # Pinned v3 converts B-frames to BF0/GOP250: independent reference confirms
 # frame30 is an interframe, so its preceding source GOP starts at frame0.
 previous={v['stream_id']for v in c.video}
 await c.send(type='time_request',timeline=timeline,t=30,mode='paused')
 for _ in range(2000):
  await c.next()
  controls=[v for v in c.video if v['stream_id']not in previous and v['target_pts']==30]
  if controls:config=controls[-1];break
 else:raise AssertionError('Missing original sequence video seek configuration')
 assert config['timescale']==0,config
 stream=config['stream_id']
 for _ in range(2000):
  packets=[]
  for frame in c.binary.values():
   if frame[:4]==b'VSMP':
    sid,codec,key,pad,pts=struct.unpack_from('<IBBHq',frame,24)
    if sid==stream:packets.append((pts,key))
  if len(packets)>=2:break
  await c.next()
 else:raise AssertionError('No original sequence video packets')
 packets.sort()
 assert packets[0]==(0,1)and packets[1]==(1,0),packets
 assert all(key==int(pts==0)for pts,key in packets),packets
 return dict(target_frame=30,preceding_keyframe=0,timescale=0,checked_packets=len(packets))

async def exercise(url,token,kind,oracle):
 async with websockets.connect(url,max_size=8*1024*1024,max_queue=8,ping_interval=None)as ws:
  c=Client(ws);await c.send(type='hello_request',protocol='rerun-xr/1',token=token,max_minor=1,extensions=['multi_view','entity_attachments','table_panels','rich_series','video_streams'],decoders=['h264'],ts_client=time.time())
  await c.until('hello');await c.until('recordings')
  if len(c.recordings['recordings'])>1:await c.send(type='recording_request',store_id=c.recordings['recordings'][0]['store_id'])
  scene=await c.scene();assert c.recording and c.blueprint
  if kind=='parquet':
   tables=[p for p in parts(scene)if p['kind']=='table'];assert len(tables)==1,(scene,c.blueprint)
   table=tables[0];await c.send(type='table_request',view_id=table['view_id'],request_id=1,epoch=table['params']['table']['epoch'],window=dict(anchor=None,direction='after',rows=8,column_offset=0,columns=8),controls=None)
   page=(await c.until('table_page'))['page'];assert [r['time']for r in page['rows']]==list(range(8)),page
   checks=0
   for row in page['rows']:
    for column,cell in zip(page['columns'],row['cells']):
     path=column.get('entity_path')
     if path not in ('/action','/observation.state','/timestamp'):continue
     key=path[1:];expected=oracle['first_rows'][row['time']][key];expected=expected if isinstance(expected,list)else[expected]
     actual=[float(v)for v in re.findall(r'(?<![A-Za-z_])[+-]?(?:\d+\.?\d*|\.\d+)(?:[eE][+-]?\d+)?',cell['text'])]
     assert len(actual)==len(expected),(column,cell,expected)
     assert [struct.pack('<f',v).hex()for v in actual]==[struct.pack('<f',v).hex()for v in expected],(column,cell,expected)
     assert cell['source_row_id'].startswith('row_')and not cell['null']and not cell['truncated'];checks+=len(actual)
   assert checks>=8*39,checks
   return dict(value_checks=checks,rows=8,source_clock='upstream-derived row_index ordinal',table_members=table['params']['table']['source_ids'])
  if kind.startswith('image'):
   clock=next(t for t in c.recording['timelines']if t['name']=='@static_navigation');assert clock['range']==[0,0]and clock['navigation']['source']=='derived_ui'and not clock['navigation']['playback']and not clock['navigation']['stepping'],clock
   images=[p for p in parts(scene)if p['kind']=='image'];assert images,scene
   ids={blob for image in images for blob in image['blob_ids']};await c.send(type='blob_request',blob_ids=list(ids))
   while not ids<=c.binary.keys():await c.next()
   original=oracle['image_sha256'];assert any(hashlib.sha256(c.binary[blob][32:]).hexdigest()==original for blob in ids),'Original source PNG bytes changed'
   return dict(original_png_bytes=True,static_source=True)
  if kind=='video':
   videos=[p for p in parts(scene)if p['kind']=='video'];assert videos,(scene,c.video)
   return dict(native_video=True,source_entities=[v['entity_idx']for v in videos])
  # Each genuine LeRobot episode is a separate recording; normal providers keep feature IDs.
  entries=c.recordings.get('recordings',[]);assert len(entries)==3,c.recordings
  seen=[]
  for entry in entries:
   store=entry['store_id'];await c.send(type='recording_request',store_id=store);scene=await c.scene()
   rows=parts(scene);paths={p.get('params',{}).get('entity_path')for p in rows}
   assert any(p['kind']=='series'for p in rows)and '/task'in paths,(store,rows)
   assert any(p['kind']=='video'for p in rows),(store,rows)
   assert '/__source_import_diagnostics'not in paths,(store,'Imported video must not be described as missing media',rows)
   episode=int(re.search(r'episode_(\d+)',store).group(1));version='v21_apple_storage'if kind=='lerobot-v2'else'v30_apple_storage';value_checks=await verify_episode_scalars(c,scene,oracle['episodes'][version][str(episode)])
   native_seek=await verify_sequence_stream_keyframe(c,c.time['timeline'])if kind=='lerobot-v3'and episode==0 else None
   timeline=c.time['timeline'];clock=next(t for t in c.recording['timelines']if t['name']==timeline);start,end=clock['range'];identities={p.get('params',{}).get('entity_path'):p['entity_idx']for p in parts(scene)if p.get('params',{}).get('entity_path')};seeks=[]
   for target in [end,(start+end)//2,start,start]:
    await c.send(type='time_request',timeline=timeline,t=target,mode='paused')
    for _ in range(2000):
     candidate=await c.next()
     if candidate and candidate['type']=='scene'and candidate['t']==target:scene=candidate;break
    else:raise AssertionError('Missing exact seek scene')
    current=parts(scene);assert any(p['kind']=='video'for p in current),(store,target,current)
    for part in current:
     path=part.get('params',{}).get('entity_path')
     if path in identities:assert identities[path]==part['entity_idx'],(path,identities[path],part['entity_idx'])
    seeks.append(target)
   seen.append(dict(store=store,value_checks=value_checks,repeat_reverse_seeks=seeks,sequence_native_seek=native_seek))
  return dict(episodes=len(seen),stores=seen,original_features=True)
async def run(a):
 import pyarrow.parquet as pq
 corpus=a.corpus.resolve();raw=corpus/'v21_apple_storage/data/chunk-000/episode_000000.parquet';table=pq.read_table(raw);oracle=dict(first_rows=table.slice(0,8).to_pylist(),parquet_sha256=hashlib.sha256(raw.read_bytes()).hexdigest(),image_sha256=hashlib.sha256(a.image.read_bytes()).hexdigest())
 oracle['episodes']={}
 for version in ['v21_apple_storage','v30_apple_storage']:
  oracle['episodes'][version]={}
  if version.startswith('v21'):
   for episode in range(3):oracle['episodes'][version][str(episode)]=pq.read_table(corpus/version/f'data/chunk-000/episode_{episode:06d}.parquet').slice(0,1).to_pylist()[0]
  else:
   v3=pq.read_table(corpus/version/'data/chunk-000/file-000.parquet')
   for episode in range(3):oracle['episodes'][version][str(episode)]=v3.filter(__import__('pyarrow.compute',fromlist=['equal']).equal(v3['episode_index'],episode)).slice(0,1).to_pylist()[0]
 a.output.mkdir(parents=True,exist_ok=True);(a.output/'independent-source-reference.json').write_text(json.dumps(oracle,indent=2)+'\n');reports=[]
 cases=[('parquet',raw),('image',a.image),('image-http',None),('image-http-root',None),('video',corpus/'v21_apple_storage/videos/chunk-000/observation.image/episode_000000.mp4'),('lerobot-v2',corpus/'v21_apple_storage'),('lerobot-v3',corpus/'v30_apple_storage')]
 for kind,source in cases:
  http=None;http_thread=None
  if kind.startswith('image-http'):
   if kind=='image-http-root':
    class OriginalImage(httpserver.BaseHTTPRequestHandler):
     def do_GET(self):
      body=a.image.read_bytes();self.send_response(200);self.send_header('Content-Type','image/png');self.send_header('Content-Length',str(len(body)));self.end_headers();self.wfile.write(body)
    handler=OriginalImage
   else:handler=functools.partial(httpserver.SimpleHTTPRequestHandler,directory=str(a.image.parent))
   http_server=httpserver.ThreadingHTTPServer(('127.0.0.1',0),handler);http_thread=threading.Thread(target=http_server.serve_forever,daemon=True);http_thread.start();source=f'http://127.0.0.1:{http_server.server_port}'+(''if kind=='image-http-root'else'/'+urllib.parse.quote(a.image.name));http=http_server
  token=secrets.token_hex(24)
  with socket.socket()as sock:sock.bind(('127.0.0.1',0));port=sock.getsockname()[1]
  bind=f'127.0.0.1:{port}';process=None
  with (a.output/f'{kind}.server.log').open('w')as log:
   try:
    process=subprocess.Popen([str(a.server),'open',str(source),'--bind',bind,'--status-bind','127.0.0.1:0','--no-discovery'],env=dict(os.environ,RERUN_XR_TOKEN=token),stdout=log,stderr=subprocess.STDOUT)
    deadline=time.monotonic()+120
    while True:
     assert process.poll()is None,f'{kind} host exited; inspect log'
     try:
      with urllib.request.urlopen(f'http://{bind}/health',timeout=1)as response:
       if response.status==200:break
     except OSError:pass
     assert time.monotonic()<deadline,f'{kind} startup deadline';await asyncio.sleep(.2)
    result=await exercise(f'ws://{bind}/ws',token,kind,oracle);reports.append(dict(kind=kind,source=str(source),**result));print('PASS '+kind,flush=True)
   finally:
    if process:
     process.terminate()
     try:process.wait(timeout=10)
     except subprocess.TimeoutExpired:process.kill();process.wait()
     if http:
      http.shutdown();http.server_close();http_thread.join(timeout=5);assert not http_thread.is_alive(),'HTTP source worker did not stop'
     (a.output/f'{kind}.shutdown.json').write_text(json.dumps(dict(pid=process.pid,returncode=process.returncode,reaped=True))+'\n')
 report=dict(passed=True,server_sha256=hashlib.sha256(a.server.read_bytes()).hexdigest(),licensed_corpus_provenance=str(corpus/'PROVENANCE.json'),authentic_robot_source=True,upstream_fixture_video_transcodes=True,hardware=False,cases=reports);(a.output/'verification.json').write_text(json.dumps(report,indent=2)+'\n')
if __name__=='__main__':
 p=argparse.ArgumentParser(description=__doc__);p.add_argument('--server',required=True,type=Path);p.add_argument('--corpus',required=True,type=Path);p.add_argument('--image',required=True,type=Path);p.add_argument('--output',required=True,type=Path);asyncio.run(run(p.parse_args()))
