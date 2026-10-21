#!/usr/bin/env python3
"""Local live qualification only: recorded-value SDK replay, NOT physical robot/headset/Wi-Fi evidence."""
import argparse,asyncio,collections,hashlib,json,os,pathlib,re,secrets,socket,ssl,struct,subprocess,time,urllib.request
BASE=1_800_000_000_000_000_001
SOURCE_SAMPLES=[]
SOURCE_IMAGE_HASHES=set()
HOST_IDENTITY=None
ROOT=pathlib.Path(__file__).resolve().parent
class Peer:
 def __init__(self,ws):
  self.ws=ws;self.partial={};self.cache=collections.OrderedDict();self.cache_bytes=0;self.peak_cache=0;self.outstanding=set();self.events={};self.scene=None;self.times=[];self.errors=[];self.revisions=0;self.blob_frames=0;self.segments=0;self.max_queue=0;self.entity_ids={};self.stopped=False;self.bytes=0;self.history_truncated=False;self.lifecycle=set();self.lifecycle_evidence={};self.presence_ready=False;self.checked_point_bodies=set();self.source_point_proofs=0;self.source_image_hashes=set()
 async def send(self,**v):await self.ws.send(json.dumps(v,separators=(',',':'))+'\n')
 async def read(self):
  while True:
   raw=await self.ws.recv();self.bytes+=len(raw)
   if isinstance(raw,bytes)and raw[:4]==b'NSEG':
    _,minor,flags,ident,kind,size,total,offset=struct.unpack_from('<4sHHQIIII',raw);assert minor==1 and flags==0 and kind in(0,1) and size==len(raw)-24 and total<=4*1024*1024
    if offset==0:assert kind not in self.partial;self.partial[kind]=[ident,total,bytearray()]
    active=self.partial[kind];assert(active[0],active[1],len(active[2]))==(ident,total,offset);active[2].extend(raw[32:]);self.segments+=1
    assert len(active[2])<=total
    if len(active[2])<total:continue
    raw=bytes(active[2]);del self.partial[kind]
    if kind:raw=raw.decode('utf8')
   if isinstance(raw,bytes):
    kind,minor,flags,blob,entity,size=struct.unpack_from('<4sHHQII',raw);assert len(raw)==size+24 and minor in(0,1)
    if kind==b'PNTS':
     count=struct.unpack_from('<I',raw,24+36)[0];assert 0<count<=8192
     digest=hashlib.sha256(raw[24:]).digest()
     if count==4096 and digest not in self.checked_point_bodies and len(self.checked_point_bodies)<64:
      vectors=struct.unpack_from('<9f',raw,24);positions=list(struct.iter_unpack('<4H',raw[72:72+count*8]));colors=raw[72+count*8:72+count*12]
      for sample in SOURCE_SAMPLES:
       found=False
       for i,q in enumerate(positions):
        if colors[i*4:i*4+4]!=bytes(sample['rgba']):continue
        if all(abs(vectors[j]+q[j]*vectors[6+j]-sample['position'][j])<=abs(vectors[6+j])*2+1e-4 for j in range(3)):found=True;break
       assert found,'Original world-space Go2 vertex/color absent after native SDK/server replay';self.source_point_proofs+=1
      self.checked_point_bodies.add(digest)
    if kind==b'IMG ' and SOURCE_IMAGE_HASHES:
     width,height,fmt=struct.unpack_from('<HHB',raw,24);assert(width,height,fmt)==(320,180,1),(width,height,fmt)
     digest=hashlib.sha256(raw[32:]).hexdigest();assert digest in SOURCE_IMAGE_HASHES,'Delivered camera container is not one of the original derived source frames';self.source_image_hashes.add(digest)
    assert kind in(b'PNTS',b'IMG ',b'LINE',b'MESH',b'INST'),kind
    if blob in self.cache:assert self.cache[blob]==raw;self.cache.move_to_end(blob)
    else:self.cache[blob]=raw;self.cache_bytes+=len(raw)
    self.outstanding.discard(blob);self.blob_frames+=1
    while self.cache_bytes>8*1024*1024:_,old=self.cache.popitem(last=False);self.cache_bytes-=len(old)
    self.peak_cache=max(self.peak_cache,self.cache_bytes);assert self.cache_bytes<=8*1024*1024
    return
   v=json.loads(raw);kind=v.get('type');self.events[kind]=v
   if kind=='error':
    self.errors=(self.errors+[v])[-64:];assert v.get('code')in('blob_unavailable',),v
    missing=int(v['blob_id']);required={i for part in parts(self.scene or{})for i in part.get('blob_ids',[])+part.get('resource_blob_ids',[])};assert missing not in required,v;self.outstanding.discard(missing)
   if kind=='network_status':self.max_queue=max(self.max_queue,int(v['queued_bytes']),int(v['peak_queue_bytes']));assert self.max_queue<=32*1024*1024
   if kind=='recording_update':self.history_truncated|=bool(v.get('history_truncated'));assert v.get('upstream_history_complete')in(None,True,False)
   if kind=='source_state':assert v.get('state')not in('failed','resync_required'),v
   if kind=='time':self.times=(self.times+[v])[-16:]
   if kind=='scene':
    self.scene=v;self.revisions+=1
    if self.presence_ready:assert {'/source/static_map','/source/replayed_map','/source/camera'}<={p.get('params',{}).get('entity_path')for p in parts(v)},'A required genuine replay source disappeared'
    # Prove clear/add at known source-clock windows, not incidental startup absence.
    phase=(v.get('t',BASE)-BASE)%60_000_000_000;present=any(p.get('params',{}).get('entity_path')=='/synthetic/lifecycle'for p in parts(v))
    expected=True if 10_000_000_000<=phase<=20_000_000_000 else False if 40_000_000_000<=phase<=50_000_000_000 else None
    if expected is not None and present==expected:self.lifecycle.add(expected);self.lifecycle_evidence[str(expected).lower()]=v['t']
    for p in parts(v):
     path=p.get('params',{}).get('entity_path')
     if path:
      if path in self.entity_ids:assert self.entity_ids[path]==p['entity_idx']
      self.entity_ids[path]=p['entity_idx']
    ids={i for p in parts(v)for i in p.get('blob_ids',[])+p.get('resource_blob_ids',[])}
    assert len(ids)<=32 and len(self.outstanding)<=256
    missing=list(ids-self.cache.keys()-self.outstanding)
    if missing:self.outstanding.update(missing);await self.send(type='blob_request',blob_ids=missing)
   return
 async def pump(self):
  try:
   while not self.stopped:await self.read()
  except Exception:
   if not self.stopped:raise
 async def until(self,predicate,timeout=25):
  end=time.monotonic()+timeout
  while not predicate():
   if self.task.done():self.task.result()
   assert time.monotonic()<end,'peer state timeout'
   await asyncio.sleep(.02)
 async def close(self):
  self.stopped=True;await self.ws.close();await asyncio.gather(self.task,return_exceptions=True)
def parts(v):
 for e in v.get('entities',[]):
  yield e
  for a in e.get('attachments',[]):yield dict(a,view_id=e.get('view_id',0),entity_idx=e['entity_idx'])
def port():
 with socket.socket()as s:s.bind(('127.0.0.1',0));return s.getsockname()[1]
def json_url(url):
 with urllib.request.urlopen(url,timeout=3)as v:return json.load(v)
async def connect(url,context,token,bitrate=8,network=True):
 import websockets
 ws=await websockets.connect(url,ssl=context,max_size=4*1024*1024,max_queue=2,close_timeout=3);p=Peer(ws);p.task=asyncio.create_task(p.pump())
 await p.send(type='hello_request',protocol='rerun-xr/1',token=token,host_identity=HOST_IDENTITY,ts_client=time.time(),max_minor=1,extensions=['live','multi_view','entity_attachments']+(['network_budget']if network else[]),rates={'points':2,'images':1,'depth':1,'meshes':1,'transforms':2},budgets={'max_points':8192,'max_live_points':8192,'max_triangles':1024,'max_instances':32,'max_image_px':57600,'max_texture_px':230400,**({'max_bitrate_mbps':bitrate}if network else{})})
 # Initial paused activation can legitimately sit before a retained stream's first row.
 await p.until(lambda:p.scene is not None)
 assert 'live'in p.events['hello']['extensions']
 await p.send(type='time_request',mode='follow_live')
 await p.until(lambda:p.times and p.times[-1]['mode']=='follow_live')
 await p.until(lambda:p.scene.get('t')==p.times[-1]['t'] and {'/source/static_map','/source/replayed_map','/source/camera'}<={part.get('params',{}).get('entity_path')for part in parts(p.scene)})
 p.presence_ready=True
 return p
async def control(p):
 start=time.monotonic();await p.send(type='time_request',mode='paused');await p.until(lambda:p.times[-1]['mode']=='paused');paused=p.times[-1]['t'];await asyncio.sleep(1.1);assert p.times[-1]['t']==paused
 latest=p.events.get('recording_update',p.events.get('recording'));clock=next(v for v in latest['timelines']if v['name']=='soak_clock');lo,hi=clock['range'];target=max(lo,hi-500_000_000)
 for t in[max(lo,target-1_000_000_000),max(lo,target-500_000_000),target]:await p.send(type='time_request',timeline='soak_clock',t=t,mode='paused')
 await p.until(lambda:p.scene and p.scene.get('t')==target and p.times[-1]['t']==target)
 await p.send(type='time_request',mode='follow_live');await p.until(lambda:p.times[-1]['mode']=='follow_live');return time.monotonic()-start
async def sampled_status(url,attempts=3):
 last=None;unavailable=[]
 for _ in range(attempts):
  try:last=await asyncio.to_thread(json_url,url)
  except (OSError,TimeoutError)as error:
   unavailable.append(type(error).__name__);continue
  value=last['summary']['memory']
  if value['limit_bytes']>0:
   assert 0<value['charged_bytes']<=value['peak_bytes']<=value['limit_bytes']==1024*1024*1024,value
   return last,value,unavailable
  unavailable.append('source_meter_busy');await asyncio.sleep(.1)
 return last,None,unavailable
async def slow(url,context,token,primary,status_url):
 p=await connect(url,context,token,network=False);p.stopped=True;p.task.cancel();await asyncio.gather(p.task,return_exceptions=True)
 observed,dual_memory,unavailable=await sampled_status(status_url)
 dual_clients=len(observed['summary']['clients'])if observed else None;dual_unavailable=len(unavailable)
 assert dual_clients in(None,2)
 ids=list({b for x in parts(p.scene)for b in x.get('blob_ids',[])})
 before=primary.revisions
 for _ in range(64):await p.send(type='blob_request',blob_ids=ids)
 # Deliberately stop reading while the other client executes real controls.
 latency=await control(primary);await asyncio.sleep(3);assert primary.revisions>before
 requested=sum(len(p.cache[i])for i in ids if i in p.cache)*64;p.ws.transport.abort();await p.ws.wait_closed();p.cache.clear();p.partial.clear();return {'primary_control_seconds':latency,'slow_reader_wire':'legacy_minor_layouts_over_source_bound_TLS','duplicate_resource_requests':64,'requested_cached_resource_bytes':requested,'cancelled_connection':True,'server_pending_bytes_unobservable':True,'two_client_memory':dual_memory,'two_clients':dual_clients,'memory_busy_retries':dual_unavailable}
async def main(a):
 global SOURCE_SAMPLES,SOURCE_IMAGE_HASHES,HOST_IDENTITY
 out=a.output;out.mkdir(parents=True,exist_ok=True);token=secrets.token_urlsafe(32);wsport,statusport,grpcport=port(),port(),port();env=dict(os.environ,RERUN_XR_TOKEN=token)
 cmd=[str(a.server),'--serve',f'127.0.0.1:{grpcport}','--bind',f'127.0.0.1:{wsport}','--tls','--status-bind',f'127.0.0.1:{statusport}','--no-discovery','--no-map-tiles','--live-memory-mib','1024']
 processes=[];primary=None;metrics=[];controls=[];reconnects=0;slow_readers=0;started=None;lifecycles=set();lifecycle_examples={};truncated=False
 hostlog=(out/'host.log').open('w');producerlog=(out/'producer.log').open('w')
 try:
  host=subprocess.Popen(cmd,env=env,stdout=hostlog,stderr=hostlog);processes.append(host)
  for _ in range(1800):
   assert host.poll()is None,'host exited'
   try:status=await asyncio.to_thread(json_url,f'http://127.0.0.1:{statusport}/api/status');break
   except OSError:await asyncio.sleep(.1)
  else:raise TimeoutError('TLS/status readiness')
  # Trust the leaf of this owned loopback process only; no public transport/pairing claim.
  pem=await asyncio.to_thread(ssl.get_server_certificate,('127.0.0.1',wsport));HOST_IDENTITY=status['identity'];assert hashlib.sha256(ssl.PEM_cert_to_DER_cert(pem)).hexdigest()==HOST_IDENTITY['certificate_sha256'];context=ssl.create_default_context(cadata=pem)
  producer=subprocess.Popen([str(a.producer),f'rerun+http://127.0.0.1:{grpcport}/proxy',str(a.source),str(out/'source'),str(a.seconds+60)],env=env,stdout=producerlog,stderr=producerlog);processes.append(producer)
  for _ in range(2400):
   assert producer.poll()is None,'producer exited before ready'
   if(out/'source/producer-progress.json').exists():break
   await asyncio.sleep(.1)
  else:raise TimeoutError('native source producer readiness')
  provenance=json.loads((out/'source/provenance.json').read_text());SOURCE_SAMPLES=provenance['point_samples'];SOURCE_IMAGE_HASHES={image['sha256']for image in provenance['images']};assert len(SOURCE_SAMPLES)==8 and len(SOURCE_IMAGE_HASHES)==8
  url=f'wss://127.0.0.1:{wsport}/ws';primary=await connect(url,context,token);started=time.monotonic();next_probe=20;next_reconnect=90;last_cursor=None;last_progress=started
  with(out/'metrics.jsonl').open('w')as stream:
   while time.monotonic()-started<a.seconds:
    assert host.poll()is None and producer.poll()is None,'owned source/host exited'
    primary.task.done()and primary.task.result()
    elapsed=time.monotonic()-started;lifecycles.update(primary.lifecycle);lifecycle_examples.update(primary.lifecycle_evidence);truncated|=primary.history_truncated
    if elapsed>=next_probe:controls.append(await slow(url,context,token,primary,f'http://127.0.0.1:{statusport}/api/status'));slow_readers+=1;next_probe+=120
    if elapsed>=next_reconnect:
     expected=dict(primary.entity_ids);await primary.close();primary=await connect(url,context,token);assert all(primary.entity_ids.get(k)==v for k,v in expected.items()if k in primary.entity_ids);reconnects+=1;next_reconnect+=300
    status,mem,unavailable=await sampled_status(f'http://127.0.0.1:{statusport}/api/status');memory_busy=len(unavailable)
    rss=int(subprocess.check_output(['ps','-o','rss=','-p',str(host.pid)],text=True).strip())*1024;assert rss<1536*1024*1024,'host RSS runaway'
    cursor=primary.scene.get('t');progress=json.loads((out/'source/producer-progress.json').read_text())
    if last_cursor is None or cursor>last_cursor:last_cursor=cursor;last_progress=time.monotonic()
    assert time.monotonic()-last_progress<20,'Source cursor stopped progressing while native producer continued'
    assert cursor>=progress['last_derived_time']-10_000_000_000,'Follow-live source lag exceeded10 seconds'
    row={'elapsed':round(elapsed,3),'memory':mem,'memory_busy_retries':memory_busy,'host_rss_bytes':rss,'clients':len(status['summary']['clients'])if status else None,'unavailable_memory_samples':unavailable,'client_cache_bytes':primary.cache_bytes,'client_peak_cache_bytes':primary.peak_cache,'source_point_proofs_this_connection':primary.source_point_proofs,'source_image_proofs_this_connection':len(primary.source_image_hashes),'scene_revisions_this_connection':primary.revisions,'scene_t':primary.scene.get('t'),'network_queue_peak_bytes':primary.max_queue,'history_truncated':primary.history_truncated,'producer':json.loads((out/'source/producer-progress.json').read_text()),'reconnects':reconnects,'slow_readers':slow_readers};metrics.append(row);stream.write(json.dumps(row,separators=(',',':'))+'\n');stream.flush()
    assert (status is None or len(status['summary']['clients'])<=2) and (out/'host.log').stat().st_size<8*1024*1024 and (out/'producer.log').stat().st_size<8*1024*1024
    (out/'progress.json').write_text(json.dumps(row,indent=2)+'\n');await asyncio.sleep(5)
  assert sum(row['memory']is not None for row in metrics)>=max(1,a.seconds//8), 'Insufficient authoritative memory samples'
  assert reconnects>=a.seconds//400
  if a.seconds>=120:
   assert lifecycles=={True,False},'Synthetic clear/add lifecycle did not reach actual scene'
   assert any(case['two_client_memory']is not None for case in controls),'No authoritative memory sample while both clients were active'
  assert primary.source_image_hashes==SOURCE_IMAGE_HASHES,'All eight original camera containers must traverse current live connection'
  # Measure the actual plateau honestly; retain raw data rather than fit away pressure peaks.
  last=metrics[-max(2,len(metrics)//6):];spread=max(v['host_rss_bytes']for v in last)-min(v['host_rss_bytes']for v in last)
  assert spread<128*1024*1024,'last-period RSS did not stabilize'
  result={'result':'passed','wall_seconds':time.monotonic()-started,'configured_seconds':a.seconds,'samples':len(metrics),'known_memory_samples':sum(row['memory']is not None for row in metrics),'unknown_memory_samples':sum(row['memory']is None for row in metrics),'control_seconds':controls,'client_reconnects':reconnects,'slow_reader_cancel_cases':slow_readers,'last_period_rss_spread_bytes':spread,'server_sha256':hashlib.file_digest(a.server.open('rb'),'sha256').hexdigest(),'producer_sha256':hashlib.file_digest(a.producer.open('rb'),'sha256').hexdigest(),'synthetic_clear_add_states':sorted(lifecycles),'synthetic_clear_add_source_time_evidence':lifecycle_examples,'history_truncated_reported':truncated,'original_camera_container_sha256s_verified':sorted(primary.source_image_hashes),'source_provenance':json.loads((out/'source/provenance.json').read_text()),'physical_live_go2':False,'unity_gpu_soak':False,'headset_wifi_thermal_verified':False,'twenty_four_hour_soak':False}
  (out/'verification.json').write_text(json.dumps(result,indent=2)+'\n');print(json.dumps({k:v for k,v in result.items()if k!='source_provenance'}),flush=True)
 finally:
  if primary:await primary.close()
  shutdown=[]
  for p in reversed(processes):
   if p.poll()is None:
    t=time.monotonic();p.terminate()
    try:p.wait(timeout=8)
    except subprocess.TimeoutExpired:p.kill();p.wait(timeout=3)
    shutdown.append({'pid':p.pid,'exit_code':p.returncode,'seconds':time.monotonic()-t})
  (out/'shutdown.json').write_text(json.dumps(shutdown,indent=2)+'\n');hostlog.close();producerlog.close()
if __name__=='__main__':
 p=argparse.ArgumentParser(description=__doc__);p.add_argument('--server',type=pathlib.Path,required=True);p.add_argument('--producer',type=pathlib.Path,required=True);p.add_argument('--source',type=pathlib.Path,required=True);p.add_argument('--seconds',type=int,default=1800);p.add_argument('--output',type=pathlib.Path,required=True);a=p.parse_args();assert 30<=a.seconds<=86400;asyncio.run(main(a))
