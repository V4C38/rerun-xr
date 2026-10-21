#!/usr/bin/env python3
"""Authentic Go2 + production WS controls + unmodified DimOS dispatcher.
Only ephemeral loopback servers are started; no robot modules are instantiated.
"""
import asyncio,hashlib,json,os,secrets,signal,socket,struct,subprocess,sys,threading,time
from pathlib import Path
from dimos.core.global_config import global_config
from dimos.visualization.rerun.websocket_server import RerunWebSocketServer
import websockets
BUILDS=Path(os.getenv('RERUN_XR_BUILDS','/Volumes/M2_EXT_1/Development/Builds'))
C=Path(os.getenv('RERUN_XR_CONTROLS_EVIDENCE',str(BUILDS/'m6-controls')))
C.mkdir(parents=True,exist_ok=True)
SOURCE=Path(os.getenv('RERUN_XR_GO2_RECORDING','/Volumes/M2_EXT_1/Development/Datasets/m2/go2-ar-nyboesgade-1.rrd'))
SHA='af59ac216a820b432b93da307af4f2dd20c76c39df3d6455ebe8d271b2f00864'
STORE='Recording:dimos:4f8fe84a2b9f4af4a73c449977ab3511'
TIME=1792330155551222000
TOKEN=os.getenv("RERUN_XR_TOKEN") or secrets.token_hex(32)
def port():
 with socket.socket() as s:s.bind(('127.0.0.1',0));return s.getsockname()[1]
class Peer:
 def __init__(self,ws):self.ws=ws;self.messages=[];self.blobs={};self.task=asyncio.create_task(self.read())
 async def read(self):
  async for raw in self.ws:
   if isinstance(raw,bytes):self.blobs[struct.unpack_from('<Q',raw,8)[0]]=raw
   else:
    if len(self.messages)>=4096:raise RuntimeError('Bounded proof control queue exhausted')
    self.messages.append(json.loads(raw))
 async def send(self,**frame):await self.ws.send(json.dumps(frame,separators=(',',':'))+'\n')
 async def get(self,kind,predicate=lambda v:True,timeout=60):
  deadline=time.monotonic()+timeout
  while time.monotonic()<deadline:
   for i,v in enumerate(self.messages):
    if v.get('type')=='error':raise RuntimeError(v)
    if v.get('type')==kind and predicate(v):return self.messages.pop(i)
   if self.task.done():await self.task;raise RuntimeError('Source socket ended')
   await asyncio.sleep(.005)
  raise TimeoutError((kind,self.messages[-3:]))
 async def close(self):
  await self.ws.close()
  try:await self.task
  except websockets.exceptions.ConnectionClosed:pass
async def open_peer(url):
 peer=Peer(await websockets.connect(url,max_size=32*1024*1024))
 await peer.send(type='hello_request',protocol='rerun-xr/1',token=TOKEN,ts_client=1,max_minor=1,extensions=['selection','paged_replay','entity_attachments'],budgets={'max_points':1000,'max_triangles':1000,'max_image_px':10000,'max_texture_px':8388608})
 hello=await peer.get('hello');assert hello['capabilities']['viewer_sync']['available']
 # A cold original recording indexes before its first scene; this is source readiness, not control latency.
 await peer.get('scene',timeout=300);await peer.send(type='time_request',timeline='log_time',t=TIME,mode='paused')
 scene=await peer.get('scene',lambda v:v['t']==TIME)
 return peer,scene
async def test(url,points,twists,lock):
 print("production: connect two original-source peers",flush=True)
 a,scene=await open_peer(url);b,_=await open_peer(url)
 print("production: peers ready",flush=True)
 try:
  for p in [a,b]:
   await p.send(type='link_request',request_id=1,action='join',group='real-go2',authority='clients',desktop=False)
   ack=await p.get('link_result');assert ack['ok'] and ack['update']['store_id']==STORE
   print('production: joined peer revision',ack['update']['revision'],flush=True)
  revision=ack['update']['revision'];clock_cases=[]
  for mode in ['paused','playing']:
   for speed in [.5,1,2]:
    print('production: clock',mode,speed,flush=True)
    await a.send(type='time_request',timeline='log_time',t=TIME,mode=mode,speed=speed)
    await a.get('time',lambda v:v['speed']==speed and v['mode']==mode)
    print('production: local intent accepted',mode,speed,flush=True)
    update=await b.get('link_update',lambda v:v['update']['revision']>revision)
    revision=update['update']['revision'];assert update['update']['playback']==dict(mode=mode,speed=speed)
    own=await a.get('link_update',lambda v:v['update']['revision']==revision)
    assert own.get('local_commit') is True and own['update']==update['update'], 'issuer committed clock metadata differs from peer'
    clock_cases.append(update['update'])
  # Leave before source-seeking to select authentic source bytes. No synthetic hit payload.
  for p in [a,b]:await p.send(type='link_request',request_id=2,action='leave');assert not (await p.get('link_result'))['linked']
  print("production: shared clock cases passed",flush=True)
  goal_time=TIME+123457 # unique cursor distinguishes this explicit paused epoch from queued clock cases
  await a.send(type='time_request',timeline='log_time',t=goal_time,mode='paused');scene=await a.get('scene',lambda v:v['t']==goal_time)
  parts=[]
  for entity in scene['entities']:
   parts.append(entity)
   for part in entity.get('attachments',[]):parts.append(dict(entity,**part))
  part=next(p for p in parts if p['kind']=='points' and p['blob_ids'])
  blob=part['blob_ids'][0];await a.send(type='blob_request',blob_ids=[blob])
  deadline=time.monotonic()+10
  while blob not in a.blobs:
   if time.monotonic()>deadline:raise TimeoutError('Original Go2 PNTS')
   await asyncio.sleep(.005)
  data=a.blobs[blob];assert data[:4]==b'PNTS';payload=data[24:];minimum=struct.unpack_from('<3f',payload,0);scale=struct.unpack_from('<3f',payload,24);quantized=struct.unpack_from('<3H',payload,48)
  position=[minimum[i]+scale[i]*quantized[i] for i in range(3)]
  await a.send(type='select_request',request_id=1,offer_id=scene['selection_offer'],view_id=part['view_id'],entity_idx=part['entity_idx'],entity_path=part['params']['entity_path'],space_origin='/',sample_time=goal_time,hit=dict(kind='point',primitive_index=0,pose_index=0,blob_id=blob,pos=position))
  selected=await a.get('selection');assert selected['request_id']==1
  print("production: original PNTS selection validated",flush=True)
  await a.send(type='writeback_request',kind='click',request_id=1,selection_request_id=1,offer_id=scene['selection_offer'])
  delivered=await a.get('writeback');assert delivered['ok'],delivered
  deadline=time.monotonic()+3
  while not points:
   if time.monotonic()>deadline:raise TimeoutError('Actual DimOS PointStamped')
   await asyncio.sleep(.01)
  with lock:
   point=points[-1];actual=[point.x,point.y,point.z]
  expected=[position[0]+1,position[1]+2,position[2]]
  assert all(abs(x-y)<1e-7 for x,y in zip(actual,expected)) and point.frame_id=='/test/planner'
  # Preserve the old complete scene while source conversion is pending, but
  # never reuse its goal credential after this explicit navigation intent.
  await a.send(type='time_request',timeline='log_time',t=goal_time+1,mode='paused')
  await a.send(type='writeback_request',kind='click',request_id=2,selection_request_id=1,offer_id=scene['selection_offer'])
  invalidated=await a.get('writeback');assert not invalidated['ok'] and 'invalidated' in invalidated['reason'],invalidated
  await a.get('scene',lambda value:value['t']==goal_time+1)
  with lock:assert len(points)==1,'Revoked goal escaped through pending source pages'
  await a.send(type='writeback_request',kind='twist',request_id=3,linear=[.25,0,0],angular=[0,0,.1]);assert (await a.get('writeback'))['ok']
  await b.send(type='writeback_request',kind='twist',request_id=1,linear=[.2,0,0],angular=[0,0,0]);rejected=await b.get('writeback');assert not rejected['ok'] and 'controller' in rejected['reason'].lower()
  await asyncio.sleep(.35)
  await a.send(type='writeback_request',kind='heartbeat',request_id=4);assert (await a.get('writeback'))['ok']
  # A heartbeat is liveness only; the actual input lease still expires at500ms.
  deadline=time.monotonic()+1
  while True:
   with lock:rows=list(twists)
   moved=[r for r in rows if r[1].linear.x==.25]
   stopped=[r for r in rows if moved and r[0]>moved[-1][0] and r[1].linear.x==0 and r[1].angular.z==0]
   if stopped:break
   if time.monotonic()>deadline:raise TimeoutError('Original DimOS silence Stop')
   await asyncio.sleep(.005)
  latency=stopped[0][0]-moved[-1][0];assert latency<.8,('Heartbeat improperly renewed input',latency)
  await a.send(type='writeback_request',kind='stop',request_id=5);assert (await a.get('writeback'))['ok']
  return dict(result='passed',replay_memory_limit_mib=1536,source_budget_peak_bytes=max([m.get('progress',{}).get('peak_bytes',0) for peer in (a,b) for m in peer.messages if m.get('type')=='replay_state'] or [0]),authentic_source=str(SOURCE),source_sha256=SHA,store_id=STORE,source_time=TIME,captured_goal_cursor=goal_time,clock_cases=clock_cases,original_point_blob_id=blob,original_point_blob_sha256=hashlib.sha256(data).hexdigest(),source_selection=selected,planner_point=actual,planner_frame=point.frame_id,authored_test_calibration=True,actual_unmodified_dimos_dispatch=True,pending_navigation_goal_rejected=invalidated,exclusive_owner_rejected=rejected,input_silence_stop_seconds=latency,physical_robot_connected=False,hardware_verified=False)
 finally:await a.close();await b.close()
def main():
 assert hashlib.file_digest(SOURCE.open('rb'),'sha256').hexdigest()==SHA
 binary=Path(sys.argv[1]).resolve();assert binary.is_file()
 signal.signal(signal.SIGTERM,lambda *_:sys.exit(0))
 global_config.update(rerun_host='127.0.0.1',rerun_websocket_server_port=0)
 module=RerunWebSocketServer();points=[];twists=[];lock=threading.Lock()
 def collect(dest,value):
  with lock:dest.append(value)
 unsub=[module.clicked_point.subscribe(lambda v:collect(points,v)),module.tele_cmd_vel.subscribe(lambda v:collect(twists,(time.monotonic(),v)))]
 module.start();child=None
 try:
  navigation=C/'navigation-test.json';navigation.write_text(json.dumps(dict(store_id=STORE,space_origin='/',frame_id='/test/planner',planner_from_origin=[1,0,0,1,0,1,0,2,0,0,1,0,0,0,0,1])))
  hostport=port();env=dict(os.environ,RERUN_XR_TOKEN=TOKEN)
  with (C/'production-host.log').open('w') as log:
   child=subprocess.Popen([str(binary),'--file',str(SOURCE),'--paging-cache',str(C/'paging-cache'),'--replay-memory-mib','1536','--bind',f'127.0.0.1:{hostport}','--status-bind',f'127.0.0.1:{port()}','--no-discovery','--dimos',f'ws://127.0.0.1:{module.bound_port}/ws','--dimos-navigation',str(navigation)],env=env,stdout=log,stderr=subprocess.STDOUT)
   deadline=time.monotonic()+300
   while True:
    if child.poll() is not None:raise RuntimeError('Production host exited; inspect production-host.log')
    try:
     with socket.create_connection(('127.0.0.1',hostport),timeout=.1):break
    except OSError:
     if time.monotonic()>deadline:raise TimeoutError('Production host')
     time.sleep(.1)
   report=asyncio.run(test(f'ws://127.0.0.1:{hostport}/rerun-xr',points,twists,lock))
   report['server_sha256']=hashlib.file_digest(binary.open('rb'),'sha256').hexdigest()
   source=Path(sys.modules[RerunWebSocketServer.__module__].__file__);report['dimos_source_sha256']=hashlib.file_digest(source.open('rb'),'sha256').hexdigest()
   (C/'production-verification.json').write_text(json.dumps(report,indent=2)+'\n');print('PASS original Go2 production links, validated goal and actual unmodified DimOS dispatcher')
   if '--hold' in sys.argv:
    (C/'readiness.json').write_text(json.dumps(dict(endpoint=f'ws://127.0.0.1:{hostport}/rerun-xr',server_sha256=report['server_sha256'],proof=str(C/'production-verification.json'),robot_connected=False))+'\n')
    print('production: holding owned loopback host for parent Unity runner',flush=True)
    deadline=time.monotonic()+min(900,int(os.getenv('RERUN_XR_CONTROLS_HOLD_SECONDS','600')))
    while time.monotonic()<deadline:time.sleep(.1)
 finally:
  if child is not None:
   child.send_signal(signal.SIGTERM)
   try:child.wait(timeout=10)
   except subprocess.TimeoutExpired:child.kill();child.wait()
  for stop in unsub:stop()
  module.stop()
if __name__=='__main__':main()
