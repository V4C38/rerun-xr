#!/usr/bin/env python3
"""Actual ordinary RRD -> paged WS -> original NOAA f64/native rows and offline IMG.
Only licensed local tiles or --no-map-tiles are used; never requests a public tile provider.
"""
import argparse,asyncio,hashlib,json,os,struct,subprocess,time
from pathlib import Path
import websockets
TOKEN='geo-local-verification-only-token'
class Client:
 def __init__(self,ws):self.ws=ws;self.geo={};self.recording=None;self.scene=None;self.blueprint=None;self.frames=[];self.binary={};self.stats={'full_geo':0,'partial_geo':0,'scene':0,'binary':0}
 async def send(self,**value):await self.ws.send(json.dumps(value,separators=(',',':'),allow_nan=False)+'\n')
 async def next(self):
  raw=await self.ws.recv()
  if isinstance(raw,bytes):
   fourcc,minor,flags,blob,entity,length=struct.unpack('<4sHHQII',raw[:24]);assert len(raw)==24+length and minor<=1 and flags==0;self.binary[blob]=raw;self.stats['binary']+=1;return {'type':'binary','id':blob}
  values=[json.loads(line)for line in raw.splitlines()if line]
  for v in values:
   self.frames.append(v);kind=v.get('type')
   if kind=='error':return v
   if kind=='recording':self.recording=v
   if kind=='scene':self.scene=v;self.stats['scene']+=1
   if kind=='blueprint':self.blueprint=v
   if kind=='subscription':self.geo={view:data for view,data in self.geo.items()if view in v['views']}
   if kind=='geo':
    view=v['view_id'];prior=self.geo.get(view,{})
    if 'features'not in v:assert prior.get('feature_revision')==v['feature_revision'];v={**v,'features':prior['features']};self.stats['partial_geo']+=1
    else:self.stats['full_geo']+=1
    self.geo[view]=v
  return values[-1]if values else{}
 async def wait(self,test,timeout=30):
  deadline=time.monotonic()+timeout
  while not test():
   v=await asyncio.wait_for(self.next(),max(.001,deadline-time.monotonic()))
   if v.get('type')=='error':raise AssertionError(v)
   if time.monotonic()>deadline:raise TimeoutError('Geo wait failed')
 async def error(self,code):
  deadline=time.monotonic()+10
  while time.monotonic()<deadline:
   v=await asyncio.wait_for(self.next(),deadline-time.monotonic())
   if v.get('type')=='error':assert v['code']==code,v;return v
  raise TimeoutError(code)
async def run(args):
 root=args.corpus.parent;reference=json.loads((root/'source-reference.json').read_text());positions=reference['positions'];report={'source_sha256':reference['source_sha256'],'recording_sha256':hashlib.sha256(args.corpus.read_bytes()).hexdigest(),'authenticity':reference['authenticity'],'public_provider_requests':0,'checks':[]}
 async with websockets.connect(f'ws://127.0.0.1:{args.port}/ws',max_size=4*1024*1024)as ws:
  c=Client(ws);await c.send(type='hello_request',protocol='rerun-xr/1',token=TOKEN,ts_client=0,max_minor=1,extensions=['multi_view','entity_attachments','recorded_blueprint','geo_maps','paged_replay','selection'])
  await c.wait(lambda:c.recording is not None and bool(c.geo));maps=[v for v in c.blueprint['views']if v['class']=='Map'];assert len(maps)==3
  first=next(v['view_id']for v in maps if v['name'].startswith('NOAA Katrina'));close=next(v['view_id']for v in maps if v['name'].startswith('Shared source'));mapbox=next(v['view_id']for v in maps if v['name'].startswith('Requested Mapbox'))
  ids={v['path']:v['entity_idx']for v in c.recording['entities']};current=ids['/original/current_position'];archive=ids['/original/observations'];seen={}
  for index in [0,17,33,2,33,0]:
   target=int(positions[index]['t']);await c.send(type='time_request',timeline='recording',t=target,mode='paused')
   await c.wait(lambda:c.scene is not None and c.scene.get('t')==target and any(f['entity_idx']==current and f['sample_time']==target for f in c.geo.get(first,{}).get('features',[])))
   frame=c.geo[first];(args.output.parent/'last-geo-frame.json').write_text(json.dumps({'index':index,'expected':positions[index],'frame':frame},indent=2));assert frame['source_reason']is None,frame;actual=next(f for f in frame['features']if f['entity_idx']==current);assert [struct.pack('<d',v).hex()for v in actual['latlon'][0]]==positions[index]['latlon_f64_bits'];assert len(actual['source_row_id'])==36 and actual['source_row_id'].startswith('row_');rows=[f for f in frame['features']if f['entity_idx']==archive];assert len(rows)==34
   for row in rows:assert [struct.pack('<d',v).hex()for v in row['latlon'][0]]==positions[row['instance']]['latlon_f64_bits']
   stable=(frame['feature_revision'],actual['source_row_id']);assert index not in seen or seen[index]==stable;seen[index]=stable
  report['checks'].append('original NOAA all34 f64 coordinates, native i64 current rows, original RowId and reverse/repeat revisions')
  source_revision=c.geo[first]['feature_revision'];scene_count=c.stats['scene'];await c.send(type='geo_view_request',view_id=first,center=[28.5,-85.0],zoom=4.25,request_id=101)
  await c.wait(lambda:c.geo[first]['control_id']==101);assert c.geo[first]['feature_revision']==source_revision;assert c.stats['scene']==scene_count,'Panning resampled source scene';assert c.geo[first]['center']==[28.5,-85.0]
  before=dict(c.geo[first]);await c.send(type='geo_view_request',view_id=first,center=[91,0],zoom=4,request_id=102);await c.error('geo_view_failed');assert all(c.geo[first][key]==before[key]for key in ['center','zoom','feature_revision','control_id'])
  report['checks'].append('cached pan/zoom partial frame, unchanged source revision/no Scene query, invalid control rollback')
  # Original non-owner member can be inspected and rate-limited without source IDs being rewritten to the panel owner.
  before_scene=c.stats['scene'];await c.send(type='select_request',request_id=5001,offer_id=None,view_id=first,entity_idx=archive,entity_path='/original/observations',space_origin=None,sample_time=int(positions[0]['t']),hit=None,rate_class='geo')
  await c.wait(lambda:any(f.get('type')=='selection'and f.get('request_id')==5001 for f in c.frames));selected=next(f for f in c.frames if f.get('type')=='selection'and f.get('request_id')==5001);assert selected['entity_idx']==archive and selected['rate']['rate_class']=='geo'and selected['components']
  await c.send(type='rate_request',request_id=5002,entity_idx=archive,rate_class='geo',hz=2)
  await c.wait(lambda:c.stats['scene']>before_scene and any(f.get('type')=='rate'and f.get('request_id')==5002 for f in c.frames));rate=next(f for f in c.frames if f.get('type')=='rate'and f.get('request_id')==5002);assert rate['effective_hz']==2 and rate['entity_idx']==archive
  before_scene=c.stats['scene'];await c.send(type='rate_request',request_id=5003,entity_idx=archive,rate_class='geo',hz=None)
  await c.wait(lambda:c.stats['scene']>before_scene and any(f.get('type')=='rate'and f.get('request_id')==5003 for f in c.frames));report['checks'].append('original non-owner geographic source inspection and independent rate override/inherit')
  previous_scene=c.stats['scene'];await c.send(type='budget_request',rates={'geo':2},budgets={'max_texture_px':4194304})
  await c.wait(lambda:c.stats['scene']>previous_scene and c.scene['class_rates']['geo']==2)
  await c.send(type='budget_request',rates={'geo':6,'points':1});await c.error('request_failed');assert c.scene['class_rates']['geo']==2 and c.scene['class_rates']['points']==10
  previous_scene=c.stats['scene'];await c.send(type='budget_request',rates={'geo':5},budgets={'max_texture_px':16777216});await c.wait(lambda:c.stats['scene']>previous_scene and c.scene['class_rates']['geo']==5)
  report['checks'].append('queued Geo class/texture intent preserved and mixed invalid budget transaction rolls back')
  # Show original IDs in two independently configured map views, rather than synthetic source copies.
  await c.send(type='subscribe_request',views=[first,close],active_tabs={},visibility={})
  await c.wait(lambda:close in c.geo and any(e['view_id']==close and e['kind']=='geo'for e in c.scene['entities']))
  assert {f['entity_idx']for f in c.geo[first]['features']}=={f['entity_idx']for f in c.geo[close]['features']};assert c.geo[close]['control_id']==0 and c.geo[close]['zoom']==4.5
  if not args.no_tiles:
   await c.wait(lambda:len(c.geo[first]['tiles'])>0 and c.geo[first]['provider_reason']is None)
   assert 'Natural Earth'in c.geo[first]['provider'];assert 'Natural Earth'in c.geo[first]['attribution']
   for tile in c.geo[first]['tiles']:await c.send(type='blob_request',blob_ids=[tile['blob_id']])
   wanted={t['blob_id']for t in c.geo[first]['tiles']};await c.wait(lambda:wanted.issubset(c.binary))
   for tile in c.geo[first]['tiles']:
    raw=c.binary[tile['blob_id']];assert raw[:4]==b'IMG ';width,height,fmt,space,reserved=struct.unpack('<HHBBH',raw[24:32]);assert (width,height,fmt,space,reserved)==(256,256,2,1,0);original=(root/'tiles'/str(tile['z'])/str(tile['x'])/(str(tile['y'])+'.png')).read_bytes();assert raw[32:]==original,'Tile bytes differ from original-derived offline corpus'
   report['checks'].append('host-only licensed offline tile bytes through ordinary shared IMG payloads and explicit attribution')
  await c.send(type='subscribe_request',views=[],active_tabs={},visibility={});await c.wait(lambda:c.scene is not None and not any(e['kind']=='geo'for e in c.scene['entities']))
  await c.send(type='geo_view_request',view_id=first,center=[0,0],zoom=1,request_id=103);await c.error('geo_view_failed')
  report['checks'].append('hidden Map source suppression and rejected stale viewport control')
  # The actual client retires feature inheritance on hide ACK. Reopening must send a full source array.
  for rapid in [False,True]:
   before_full=c.stats['full_geo'];await c.send(type='subscribe_request',views=[first,close],active_tabs={},visibility={})
   await c.wait(lambda:first in c.geo and close in c.geo and c.stats['full_geo']>before_full)
   assert c.geo[first]['feature_revision']==source_revision and len(c.geo[first]['features'])==35
   await c.send(type='subscribe_request',views=[],active_tabs={},visibility={})
   if not rapid:await c.wait(lambda:not c.geo and not any(e['kind']=='geo'for e in c.scene['entities']))
  before_full=c.stats['full_geo'];await c.send(type='subscribe_request',views=[first,close],active_tabs={},visibility={})
  await c.wait(lambda:first in c.geo and close in c.geo and c.stats['full_geo']>before_full)
  assert {f['entity_idx']for f in c.geo[first]['features']}=={current,archive,ids['/derived/observed_track_prefix']} if len(c.geo[first]['features'])>35 else {f['entity_idx']for f in c.geo[first]['features']}=={current,archive}
  report['checks'].append('committed hide and rapid hide/reopen retire inheritance and receive full original features')
  tab=next(v['container_id']for v in c.blueprint['containers']if v['kind']=='Tabs');await c.send(type='subscribe_request',views=[mapbox],active_tabs={str(tab):1},visibility={});await c.wait(lambda:mapbox in c.geo and any(e['view_id']==mapbox for e in c.scene['entities']))
  if args.no_tiles:
   await c.wait(lambda:'RERUN_MAPBOX_ACCESS_TOKEN'in(c.geo[mapbox]['provider_reason']or''));assert len(c.geo[mapbox]['features'])>=35;report['checks'].append('missing Mapbox token explicit while original geographic features remain visible')
  report['transport']=c.stats;report['result']='passed';report['hardware_verified']=False;args.output.write_text(json.dumps(report,indent=2)+'\n');print(json.dumps(report))
def main():
 p=argparse.ArgumentParser(description=__doc__);p.add_argument('--host',type=Path,required=True);p.add_argument('--corpus',type=Path,required=True);p.add_argument('--output',type=Path,required=True);p.add_argument('--port',type=int,default=8824);p.add_argument('--no-tiles',action='store_true');a=p.parse_args();a.output.parent.mkdir(parents=True,exist_ok=True);env=dict(os.environ,RERUN_XR_TOKEN=TOKEN);env.pop('RERUN_MAPBOX_ACCESS_TOKEN',None);command=[str(a.host),'--file',str(a.corpus),'--bind',f'127.0.0.1:{a.port}','--no-map-tiles','--map-tile-cache',str(a.output.parent/'tile-cache')]
 if not a.no_tiles:command+=['--map-tile-directory',str(a.corpus.parent/'tiles')]
 with(a.output.with_suffix('.host.log')).open('w')as log:
  host=subprocess.Popen(command,env=env,stdout=log,stderr=log)
  try:
   for _ in range(1800):
    if host.poll()is not None:raise RuntimeError('Geo host exited before listening')
    import socket
    try:
     with socket.create_connection(('127.0.0.1',a.port),timeout=.1):break
    except OSError:time.sleep(.1)
   else:raise TimeoutError("Owned Geo host did not open its loopback listener within180s; inspect host startup log")
   asyncio.run(run(a))
  finally:
   if host.poll()is None:
    host.send_signal(__import__('signal').SIGINT)
    try:host.wait(timeout=10)
    except subprocess.TimeoutExpired:host.kill();host.wait()
if __name__=='__main__':main()
