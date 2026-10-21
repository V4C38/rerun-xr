#!/usr/bin/env python3
"""Check real unchanged Go2 scalar rows against the original source chunk oracle."""
import argparse,ast,asyncio,bisect,datetime,hashlib,json,os,secrets,struct,subprocess,time,urllib.request
from pathlib import Path
import websockets
class Client:
 def __init__(self,ws):self.ws=ws;self.blueprint=None;self.scenes=[];self.requests={}
 async def send(self,**value):await self.ws.send(json.dumps(value)+'\n')
 async def until(self,kind,predicate=lambda v:True):
  for _ in range(50):
   raw=await asyncio.wait_for(self.ws.recv(),20);assert isinstance(raw,str),'Tables fabricate no binary resources';v=json.loads(raw)
   assert v['type']!='error',v
   if v['type']=='blueprint':self.blueprint=v
   if v['type']=='scene':self.scenes.append(v)
   if v['type']==kind and predicate(v):return v
  raise AssertionError('Missing '+kind)
 async def page(self,descriptor,anchor=None,before=False,rows=12,offset=0,columns=5,controls=None,expect_error=False):
  view=descriptor['view_id'];request=self.requests.get(view,0)+1;self.requests[view]=request
  await self.send(type='table_request',view_id=view,request_id=request,epoch=descriptor['params']['table']['epoch'],window=dict(anchor=anchor,direction='before' if before else 'after',rows=rows,column_offset=offset,columns=columns),controls=controls)
  return await self.until('table_error' if expect_error else 'table_page',lambda v:v['request_id']==request)
def parts(scene):
 return [dict(part,entity_idx=e['entity_idx'],view_id=e['view_id']) for e in scene['entities'] for part in [e]+e.get('attachments',[])]
def control(latest=False,not_null=None,range_=None):return dict(timeline=None,range=range_,not_null=not_null,latest_at=latest,select=None,entity_order=[],auto_scroll=False)
class Oracle:
 def __init__(self,reference):
  self.timeline=reference['timeline'];self.rows=reference['samples'][self.timeline];self.times=sorted({r['time'] for r in self.rows});self.sources={p:sorted([r for r in self.rows if r['path']==p],key=lambda r:(r['time'],r['row_id'])) for p in reference['paths']};self.clocks={p:[r['time'] for r in rows] for p,rows in self.sources.items()};self.checked=0
 def verify(self,wire,expected,latest=False):
  page=wire['page'];assert page['timeline']==self.timeline and page['time_type']==('sequence'if self.timeline=='log_tick'else'temporal');assert [r['time'] for r in page['rows']]==expected,([r['time'] for r in page['rows']],expected)
  assert page['scanned_candidates']<=129 and len(json.dumps(wire).encode())<530000
  for row in page['rows']:
   assert len(row['cells'])==len(page['columns'])
   for column,cell in zip(page['columns'],row['cells']):
    if column['timeline'] is not None:
     if self.timeline=='log_tick':assert cell['text']==str(row['time']);continue
     seconds,nanos=divmod(row['time'],1_000_000_000);expected_time=datetime.datetime.fromtimestamp(seconds,datetime.timezone.utc).strftime('%Y-%m-%dT%H:%M:%S')+(('.'+str(nanos).zfill(9)[:3 if nanos%1_000_000==0 else 6 if nanos%1000==0 else 9])if nanos else '');assert cell['text']==expected_time,(cell['text'],expected_time);continue
    path=column['entity_path'];i=bisect.bisect_right(self.clocks[path],row['time'])-1;source=self.sources[path][i] if i>=0 and (latest or self.clocks[path][i]==row['time']) else None
    if source is None:assert cell['null'] and cell['text']=='' and cell['source_row_id'] is None;continue
    assert not cell['null'];assert cell['source_time']==source['time'];assert cell['source_row_id']==source['row_id'];values=ast.literal_eval(cell['text']);assert len(values)==len(source['values'])==cell['instances'];assert not cell['truncated']
    for value,recorded in zip(values,source['values']):assert struct.pack('>d',value).hex()==recorded['bits'],(path,row['time'],value,recorded)
    self.checked+=1
  return page
async def exercise(args,token,reference):
 oracle=Oracle(reference)
 async with websockets.connect(args.url,max_size=4*1024*1024,ping_interval=None)as ws:
  c=Client(ws);await c.send(type='hello_request',protocol='rerun-xr/1',token=token,max_minor=1,extensions=['multi_view','entity_attachments','recorded_blueprint','table_panels','rich_series']+(['paged_replay']if args.require_paged else []),ts_client=time.time())
  hello=await c.until('hello');assert 'table_panels'in hello['extensions'];assert not args.require_paged or 'paged_replay'in hello['extensions'];await c.until('blueprint');assert c.blueprint['source']=='recording';scene=await c.until('scene');tables=[p for p in parts(scene)if p['kind']=='table'];assert len(tables)==2,(c.blueprint,scene)
  tables.sort(key=lambda p:p['params']['table']['query']['latest_at']);sparse,filled=tables;assert set(sparse['params']['table']['source_ids'])==set(filled['params']['table']['source_ids']);assert len(sparse['params']['table']['source_ids'])==4
  for anchor in [None,oracle.times[100],oracle.times[-40],oracle.times[100]]:
   expected=oracle.times[:12]if anchor is None else oracle.times[bisect.bisect_right(oracle.times,anchor):][:12]
   for descriptor,latest in [(sparse,False),(filled,True)]:oracle.verify(await c.page(descriptor,anchor),expected,latest)
  page=oracle.verify(await c.page(sparse),oracle.times[:12]);second=oracle.verify(await c.page(sparse,page['next']),oracle.times[12:24]);oracle.verify(await c.page(sparse,second['previous'],True),oracle.times[:12])
  oracle.verify(await c.page(sparse,oracle.times[200],True),oracle.times[188:200])
  page=oracle.verify(await c.page(sparse,offset=3,columns=2),oracle.times[:12]);assert page['column_offset']==3 and len(page['columns'])==2
  page=oracle.verify(await c.page(sparse,controls=control(True)),oracle.times[:12],True)
  column=next(col for col in page['columns']if col['entity_path'] is not None);path=column['entity_path'];filtered=oracle.clocks[path][:12]
  oracle.verify(await c.page(sparse,controls=control(False,dict(entity_path=path,component=column['component']))),filtered)
  lo,hi=oracle.times[50],oracle.times[59];oracle.verify(await c.page(sparse,controls=control(False,range_=[lo,hi])),oracle.times[50:60])
  await c.page(sparse,rows=129,expect_error=True)
  # Rejection preserves the last valid range control transaction.
  oracle.verify(await c.page(sparse),oracle.times[50:60])
  await c.send(type='subscribe_request',views=[]);await c.until('subscription');hidden=await c.until('scene');assert not hidden['entities'];await c.page(sparse,expect_error=True)
  await c.send(type='subscribe_request',views=[p['view_id']for p in tables]);await c.until('subscription');scene=await c.until('scene');restored=[p for p in parts(scene)if p['kind']=='table'];assert len(restored)==2
  tick=Oracle(dict(reference,timeline='log_tick'));tick_controls=control();tick_controls['timeline']='log_tick';tick.verify(await c.page(sparse,controls=tick_controls),tick.times[:12]);tick.verify(await c.page(sparse,tick.times[100],True),tick.times[88:100]);oracle.verify(await c.page(sparse,controls=control()),oracle.times[:12]);oracle.checked+=tick.checked
  for cursor in [oracle.times[200],oracle.times[50],oracle.times[-1],oracle.times[200]]:
   await c.send(type='time_request',timeline=oracle.timeline,t=cursor,mode='paused');await c.until('time',lambda v:v['t']==cursor);scene=await c.until('scene',lambda v:v['t']==cursor);assert all(p['params']['table']['cursor']==cursor for p in parts(scene)if p['kind']=='table')
  return dict(source_rows=len(oracle.rows),source_channels=len(oracle.sources),exact_cell_proofs=oracle.checked,source_clock=oracle.timeline,forward_reverse_repeat=True,horizontal_window=True,independent_views=True,independent_table_timeline=True,not_null_range_latest_at=True,rejected_controls_atomic=True,hidden_source_queries_rejected=True)
async def run(args):
 reference=json.loads(args.reference.read_text());assert hashlib.sha256(args.recording.read_bytes()).hexdigest()==reference['recording_sha256'];token=secrets.token_hex(24);process=None;args.output.parent.mkdir(parents=True,exist_ok=True);log=args.output.with_suffix('.server.log').open('w')
 try:
  bind=args.url.split('//')[1].split('/')[0];process=subprocess.Popen([str(args.server),'--file',str(args.recording),'--bind',bind]+(['--paging-cache',str(args.output.parent/'paging-cache')]if args.require_paged else ['--eager-file']),env=dict(os.environ,RERUN_XR_TOKEN=token),stdout=log,stderr=subprocess.STDOUT)
  deadline=time.monotonic()+60
  while True:
   assert process.poll() is None,'Server exited; inspect '+str(args.output.with_suffix('.server.log'))
   try:
    with urllib.request.urlopen('http://'+bind+'/health',timeout=1)as response:
     if response.status==200:break
   except OSError:pass
   assert time.monotonic()<deadline,'Source startup timed out';await asyncio.sleep(.2)
  result=await exercise(args,token,reference);args.output.write_text(json.dumps(dict(result='passed',server_binary=str(args.server),server_sha256=hashlib.file_digest(args.server.open('rb'),'sha256').hexdigest(),authentic_source_rows=True,authored_sdk_blueprint=True,original_recorded_table_layout=False,source_sha256=reference['source_sha256'],recording_sha256=reference['recording_sha256'],hardware_verified=False,paged=args.require_paged,**result),indent=2)+'\n');print('PASS real Go2 Table source/wire exact original scalar bits, RowIds and nanosecond clocks; bounded pages, controls, repeated/reverse/hidden queries')
 finally:
  if process:
   process.terminate()
   try:process.wait(timeout=10)
   except subprocess.TimeoutExpired:process.kill();process.wait()
  log.close()
if __name__=='__main__':
 base=Path(os.environ['RERUN_XR_BUILDS'])/'table-next';p=argparse.ArgumentParser(description=__doc__);p.add_argument('--require-paged',action='store_true');p.add_argument('--server',type=Path,default=Path(os.environ.get('RERUN_XR_SERVER',base/'target/debug/rerun-xr-server')));p.add_argument('--url',default='ws://127.0.0.1:8918/ws');p.add_argument('--reference',type=Path,default=base/'source-reference.json');p.add_argument('--recording',type=Path,default=base/'go2-source-tables.rrd');p.add_argument('--output',type=Path,default=base/'transport-verification.json');asyncio.run(run(p.parse_args()))
