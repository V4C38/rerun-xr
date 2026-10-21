#!/usr/bin/env python3
"""Ordinary authentic RRD over public WS: original source identity, typed PCM/SERS, seek/hide, paged/eager."""
import argparse,asyncio,array,json,math,os,pathlib,secrets,socket,struct,subprocess,time,urllib.request
import websockets
BASE=1700000000000000001
class Wire:
 def __init__(self,ws):self.ws=ws;self.blobs={};self.catalog={};self.scenes=[];self.targets=[];self.extent=None
 async def send(self,v):await self.ws.send(json.dumps(v)+"\n")
 async def next(self):
  raw=await asyncio.wait_for(self.ws.recv(),120)
  if isinstance(raw,bytes):
   assert len(raw)>=24;kind,minor,flags,blob,entity,n=struct.unpack_from('<4sHHQII',raw);assert minor==1 and flags==0 and n==len(raw)-24;self.blobs[blob]=(kind,raw[24:]);return None
  v=json.loads(raw);kind=v.get('type');assert kind!='error',v
  if kind=='scene':self.scenes.append(v)
  if kind=='audio_target':self.targets.append(v)
  if kind=='audio_extent':self.extent=v
  self.catalog[kind]=v;return v
 async def until(self,predicate):
  end=time.monotonic()+120
  while not predicate():assert time.monotonic()<end,'WS state timeout';await self.next()
 async def audio(self,t=None):
  def match():return self.scenes and (t is None or self.scenes[-1].get('t')==t) and any(p['kind']=='audio'for p in parts(self.scenes[-1]))
  await self.until(match);scene=self.scenes[-1];source=next(p for p in parts(scene)if p['kind']=='audio');ids=source['blob_ids'];await self.send(dict(type='blob_request',blob_ids=ids));await self.until(lambda:all(i in self.blobs for i in ids));return source
 async def seek(self,t):print(json.dumps(dict(seek=t,extent=self.extent)),flush=True);self.scenes.clear();await self.send(dict(type='time_request',timeline='recording',t=t,mode='paused'));return await self.audio(t)
def parts(scene):
 for entity in scene['entities']:
  yield entity
  for p in entity.get('attachments',[]):yield dict(p,view_id=entity['view_id'],entity_idx=entity['entity_idx'])
def verify(w,p,oracle,reference,cadence=0):
 a=p['params']['audio'];assert a['source_start']==BASE and a['source_frames']==oracle['source_frames']and a['source_rate']==44100 and a['source_channels']==2 and a['source_row_id'].startswith('row_')and abs(a['volume']-.7)<1e-6;assert a['source_end']==BASE+math.ceil(a['source_frames']*10**9/44100);assert len(a['chunks'])<=3
 streams=p['params']['delivery_streams'];assert len(streams)==1 and streams[0]['frame_bytes']==192040 and streams[0]['frames_per_second']==cadence and set(streams[0]['blob_ids'])=={c['blob_id']for c in a['chunks']};assert streams[0]['identity'].startswith('audio-pcm:') and len(streams[0]['identity'])<=512;assert p['rate']['source_hz']==0
 pcm=0
 for c in a['chunks']:
  kind,b=w.blobs[c['blob_id']];assert kind==b'PCM ';rate,ch,pad,t=struct.unpack_from('<IHHq',b);assert(rate,ch,pad,t)==(48000,2,0,BASE+c['index']*10**9);assert len(b)==16+c['frames']*4
  for probe in oracle['pcm_probes']:
   frame=probe['output_frame']-c['index']*48000
   if 0<=frame<c['frames']:assert max(abs(x-y)for x,y in zip(struct.unpack_from('<hh',b,16+frame*4),probe['reference_i16']))<=3;pcm+=1
 kind,b=w.blobs[a['waveform_blob_id']];assert kind==b'SERS';view,count,entity,n,flags=struct.unpack_from('<IIIII',b);assert(view,count,entity,n,flags)==(p['view_id'],1,p['entity_idx'],a['waveform_count'],0);assert len(b)==20+n*16;times=struct.unpack_from('<'+str(n)+'q',b,20);lo=struct.unpack_from('<'+str(n)+'f',b,20+n*8);hi=struct.unpack_from('<'+str(n)+'f',b,20+n*12);assert times[0]==a['window'][0]and times[-1]<a['window'][1]
 waves=0
 with reference.open('rb')as f:
  for i in range(0,n,max(1,n//8)):
   first=times[i];end=times[i+1]if i+1<n else a['window'][1];assert first<end;f.seek(first*8);values=array.array('f');values.frombytes(f.read((end-first)*8));mono=[(values[k]+values[k+1])*.5 for k in range(0,len(values),2)];assert abs(min(mono)-lo[i])<2e-5 and abs(max(mono)-hi[i])<2e-5;waves+=1
 return pcm,waves
async def sustained(w,oracle,reference):
 # Exercise ordinary committed playback, not only a succession of paused seeks.
 w.scenes.clear()
 await w.send(dict(type='time_request',timeline='recording',t=BASE+3*10**9,mode='playing',speed=1))
 seen=set();epoch=None;deadline=time.monotonic()+15;last=BASE+3*10**9
 while len(seen)<4:
  assert time.monotonic()<deadline,'Continuous PCM windows did not progress'
  await w.next()
  if not w.scenes:continue
  scene=w.scenes[-1]
  candidates=[p for p in parts(scene)if p['kind']=='audio'and p['params'].get('delivery_streams',[{}])[0].get('frames_per_second')==1]
  if not candidates:continue
  p=candidates[0];a=p['params']['audio'];last=scene['t']
  if epoch is None:epoch=a['epoch']
  assert a['epoch']==epoch,'Normal forward playback reset the audio epoch'
  first=a['chunks'][0]['index']
  if first in seen:continue
  ids=p['blob_ids'];await w.send(dict(type='blob_request',blob_ids=ids));await w.until(lambda:all(i in w.blobs for i in ids))
  verify(w,p,oracle,reference,cadence=1);seen.add(first)
 await w.seek(last)
 assert max(seen)-min(seen)>=3
 return dict(windows=len(seen),source_seconds=max(seen)-min(seen),stable_epoch=True,derived_cadence=1)
async def run(a,mode):
 with socket.socket()as s:s.bind(('127.0.0.1',0));port=s.getsockname()[1]
 token=secrets.token_urlsafe(32);log=a.output.parent/(mode+'.server.log');cmd=[str(a.server),'--file',str(a.recording),'--bind',f'127.0.0.1:{port}','--paging-cache',str(a.output.parent/'pages'),'--status-bind','127.0.0.1:0','--no-discovery']
 if mode=='eager':cmd+=['--eager-file']
 env=dict(os.environ,RERUN_XR_TOKEN=token,RERUN_XR_AUDIO_CACHE=str(a.output.parent/('audio-cache-'+mode)));proofs=waves=0
 with log.open('w')as stream:
  child=subprocess.Popen(cmd,stdout=stream,stderr=subprocess.STDOUT,env=env)
  try:
   end=time.monotonic()+120
   while True:
    assert child.poll()is None,'Server exited: '+str(log)
    try:
     with urllib.request.urlopen(f'http://127.0.0.1:{port}/health',timeout=1)as response:assert response.status==200;break
    except OSError:pass
    assert time.monotonic()<end,'startup timeout';await asyncio.sleep(.1)
   async with websockets.connect(f'ws://127.0.0.1:{port}/ws',max_size=4*1024*1024)as ws:
    w=Wire(ws);await w.send(dict(type='hello_request',protocol='rerun-xr/1',token=token,max_minor=1,ts_client=1,extensions=['multi_view','entity_attachments','recorded_blueprint','audio_pcm']));source=await w.audio();assert'audio_pcm'in w.catalog['hello']['extensions'];identity=source['params']['audio']['source_identity'];native=next(t for t in w.catalog['recording']['timelines']if t['name']=='recording');assert native['range']==[BASE,BASE],native
    oracle=json.loads(a.oracle.read_text());old=None
    for t in [BASE,BASE+60*10**9,BASE+10**9,BASE+60*10**9,source['params']['audio']['source_end']]:
     p=await w.seek(t);meta=p['params']['audio'];assert meta['source_identity']==identity;assert old is None or old!=meta['epoch'];old=meta['epoch'];c,d=verify(w,p,oracle,a.reference);proofs+=c;waves+=d
    view=source['view_id'];await w.send(dict(type='audio_window_request',view_id=view,entity_idx=source['entity_idx'],first_frame=256,end_frame=512));w.scenes.clear();await w.until(lambda:w.scenes and any(p['kind']=='audio'and p['params']['audio']['window']==[256,512]for p in parts(w.scenes[-1])));p=await w.audio();c,d=verify(w,p,oracle,a.reference);proofs+=c;waves+=d
    w.scenes.clear();await w.send(dict(type='subscribe_request',views=[]));await w.until(lambda:bool(w.scenes));assert not any(p['kind']=='audio'for p in parts(w.scenes[-1]));w.scenes.clear();await w.send(dict(type='subscribe_request',views=[view]));p=await w.audio();assert p['params']['audio']['source_identity']==identity;assert w.extent['source']=='derived_audio'and w.extent['native_range']==[BASE,BASE];playing=await sustained(w,oracle,a.reference);await w.send(dict(type='time_request',t=BASE+10**9,mode='playing',speed=2));await w.until(lambda:any(t['playing']and t['speed']==2 for t in w.targets));await w.until(lambda:any(p.get('params',{}).get('delivery_streams',[{}])[0].get('frames_per_second')==2 for p in parts(w.scenes[-1])));await ws.close()
   async with websockets.connect(f'ws://127.0.0.1:{port}/ws',max_size=4*1024*1024)as legacy:
    old=Wire(legacy);await old.send(dict(type='hello_request',protocol='rerun-xr/1',token=token,max_minor=0,ts_client=1,extensions=[]));await old.until(lambda:bool(old.scenes));assert 'audio_pcm'not in old.catalog['hello']['extensions'];assert not any(p['kind']=='audio'for p in parts(old.scenes[-1]));assert any('AssetAudio'in p.get('params',{}).get('reason','')for p in parts(old.scenes[-1])),old.scenes[-1]

   return dict(mode=mode,result='passed',pcm_probes=proofs,original_frame_extrema=waves,seek_reverse_repeat=True,source_identity=True,original_row_clock=True,derived_extent_separate=True,hidden_restore=True,two_x_target_silent_by_client_contract=True,legacy_explicit_card=True,derived_pcm_delivery_cadence=True,sustained_playback=playing)
  finally:
   child.terminate()
   try:child.wait(timeout=10)
   except subprocess.TimeoutExpired:
    child.kill();child.wait(timeout=5);raise AssertionError('Audio host did not drain on SIGTERM')
   assert child.returncode==0,('Audio host shutdown failed',child.returncode,log)
def main():
 p=argparse.ArgumentParser();p.add_argument('--server',type=pathlib.Path,required=True);p.add_argument('--recording',type=pathlib.Path,required=True);p.add_argument('--oracle',type=pathlib.Path,required=True);p.add_argument('--reference',type=pathlib.Path,required=True);p.add_argument('--output',type=pathlib.Path,required=True);a=p.parse_args();a.output.parent.mkdir(parents=True,exist_ok=True)
 result=[asyncio.run(run(a,m))for m in ['eager','paged']];a.output.write_text(json.dumps(dict(result='passed',runs=result,hardware_verified=False),indent=2)+'\n');print(json.dumps(result))
if __name__=='__main__':main()
