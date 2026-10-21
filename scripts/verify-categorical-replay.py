#!/usr/bin/env python3
"""Public WS proof: authentic static categories/degrees plus separately declared synthetic lifecycle/types."""
import argparse,asyncio,hashlib,json,math,os,secrets,subprocess,time,urllib.request
from pathlib import Path
import websockets

def parts(scene):
    return [dict(p,view_id=e['view_id'],entity_idx=e['entity_idx']) for e in scene['entities'] for p in [e]+e.get('attachments',[])]
class Client:
    def __init__(self,ws):self.ws=ws;self.blueprint=None;self.scenes=0
    async def send(self,**value):await self.ws.send(json.dumps(value)+"\n")
    async def until(self,kind,predicate=lambda v:True,timeout=60,error=False):
        end=time.monotonic()+timeout
        while time.monotonic()<end:
            raw=await asyncio.wait_for(self.ws.recv(),end-time.monotonic());assert isinstance(raw,str),'Categorical panels must not invent binary GPU resources'
            value=json.loads(raw)
            if value['type']=='error' and not error:raise AssertionError(value)
            if value['type']=='scene':self.scenes+=1
            if value['type']=='blueprint':self.blueprint=value
            if value['type']==kind and predicate(value):return value
        raise AssertionError('Missing '+kind)
    async def seek(self,t):
        await self.send(type='time_request',timeline='frame',t=t,mode='paused');await self.until('time',lambda v:v['t']==t);return await self.until('scene',lambda v:v['t']==t)
    async def control(self,view,epoch,**controls):
        await self.send(type='categorical_view_request',view_id=view,epoch=epoch,controls=controls);await self.until('categorical_view_ack',lambda v:v['view_id']==view);return await self.until('scene')

def panels(scene):return {p['view_id']:p for p in parts(scene) if p['kind'] in ('states','bars')}
def data(scene,view):return panels(scene)[view]['params']['categorical']
def observed(scene,views,reference,offset=0,x_window=None):
    states=data(scene,views['club']);assert states['total_lanes']==34 and states['lane_offset']==offset,states
    lanes=states['groups'][0]['lanes'];assert len(lanes)==min(8,34-offset)
    for lane in lanes:
        i=lane['source_instance'];assert offset<=i<offset+8
        phases=[p for p in lane['phases'] if p['content'] is not None];assert len(phases)==1
        p=phases[0];assert p['source_start'] is None and p['source_end'] is None,'Invented observed timestamp'
        assert p['content']['value']==reference['nodes'][i]['club'] and p['content']['rgba']==reference['nodes'][i]['rgba']
    chart=data(scene,views['degrees'])['charts'][0];degree=[0]*34
    for edge in reference['edges']:degree[int(edge['source'])]+=1;degree[int(edge['target'])]+=1
    assert chart['source_time'] is None and chart['source_dtype']=='U32' and chart['source_value_count']==34
    expected={i for i in range(34) if x_window is None or i+1>=x_window[0] and i<=x_window[1]}
    assert {b['source_index'] for b in chart['reduced']['bars']}==expected
    for b in chart['reduced']['bars']:assert b['left']==b['source_index'] and b['width']==1 and b['value']==degree[b['source_index']]
    return len(lanes)+len(expected)

async def exercise(args,token,reference):
    proofs=0;seeks=0
    async with websockets.connect(args.url,max_size=16*1024*1024,ping_interval=None) as ws:
        c=Client(ws);await c.send(type='hello_request',protocol='rerun-xr/1',token=token,max_minor=1,extensions=['multi_view','entity_attachments','recorded_blueprint','state_timelines','bar_charts','rich_series','paged_replay'],ts_client=time.time())
        hello=await c.until('hello');assert {'state_timelines','bar_charts'}<=set(hello['extensions']);await c.until('blueprint');bp=c.blueprint;assert bp['source']=='recording';args.output.with_name('wire-blueprint.json').write_text(json.dumps(bp,indent=2)+'\n')
        keys=[('club','Observed club'),('degrees','Observed network'),('lifecycle','Synthetic state'),('basic','Synthetic bin'),('numeric','Synthetic native')]
        views={key:next(v['view_id'] for v in bp['views'] if v['name'].startswith(prefix)) for key,prefix in keys};scene=await c.until('scene');assert len(panels(scene))==5,[(p['kind'],p['view_id'],p.get('params',{}).get('reason')) for p in parts(scene)]
        proofs+=observed(scene,views,reference)
        club_epoch=data(scene,views['club'])['epoch'];scene=await c.control(views['club'],club_epoch,window=[0,21],lane_offset=8);proofs+=observed(scene,views,reference,8)
        bar_epoch=data(scene,views['degrees'])['epoch'];scene=await c.control(views['degrees'],bar_epoch,x_range=[0,10],y_range=[0,20],legend=False);proofs+=observed(scene,views,reference,8,[0,10]);assert data(scene,views['degrees'])['legend'] is False
        await c.send(type='categorical_view_request',view_id=views['club'],epoch=club_epoch,controls={'window':[20,0]});error=await c.until('error',error=True);assert error['code']=='request_failed',error
        await c.send(type='categorical_view_request',view_id=views['club'],epoch=club_epoch,controls={'window':[0,21],'lane_offset':8192});error=await c.until('error',error=True);assert error['code']=='request_failed',error
        scene=await c.seek(0);seeks+=1;assert data(scene,views['club'])['window']==[0,21] and data(scene,views['club'])['lane_offset']==8
        lifecycle_epoch=data(scene,views['lifecycle'])['epoch'];scene=await c.control(views['lifecycle'],lifecycle_epoch,window=[0,21],lane_offset=0)
        expected=[(0,5,'idle'),(5,10,'run'),(10,12,None),(12,20,None),(20,21,'idle')]
        first=data(scene,views['lifecycle'])['groups'][0]['lanes'][0]['phases'];actual=[(p['start'],p['end'],None if p['content'] is None else p['content']['value']) for p in first]
        # Consecutive null reset events collapse under the pinned phase construction.
        assert actual==[(0,5,'idle'),(5,10,'run'),(10,20,None),(20,21,'idle')],actual
        original_ids={v:p['entity_idx'] for v,p in panels(scene).items()}
        for cursor in [5,7,10,12,20,0,20,10,0]:
            scene=await c.seek(cursor);seeks+=1;proofs+=observed(scene,views,reference,8,[0,10]);assert {v:p['entity_idx'] for v,p in panels(scene).items()}==original_ids
            basic=data(scene,views['basic'])['charts'];assert bool(basic)==(cursor!=10 and cursor!=12)
            if cursor==0:
                bars=basic[0]['reduced']['bars'];assert [(b['left'],b['width'],b['value']) for b in bars]==[(0,2,3),(3,-1,-2),(1,-1,7),(-3,-1,1)]
        expected_types=[('U8',[1.,2.,3.]),('U16',[1.,2.,3.]),('U32',[1.,2.,3.]),('U64',[1.,2.,float(2**64-1)]),('I8',[-1.,2.,3.]),('I16',[-1.,2.,3.]),('I32',[-1.,2.,3.]),('I64',[-1.,2.,float(-(2**63))]),('F16',[-1.5,2.]),('F32',[-1.5,2.,3.25]),('F64',[-1.5,2.,3.25])]
        for index,(dtype,values) in enumerate(expected_types):
            scene=await c.seek(30+3*index);seeks+=1;chart=data(scene,views['numeric'])['charts'][0];assert chart['source_dtype']==dtype and [b['value'] for b in chart['reduced']['bars']]==values,(dtype,chart);proofs+=len(values)
        scene=await c.seek(90);seeks+=1;chart=data(scene,views['numeric'])['charts'][0];assert chart['source_value_count']==2050 and len(chart['reduced']['bars'])<=1024
        for b in chart['reduced']['bars']:assert b['value']==(-b['source_index'] if b['source_index']%2==0 else b['source_index'])
        scene=await c.seek(95);seeks+=1;chart=data(scene,views['numeric'])['charts'][0];assert chart['source_value_count']==1000000 and chart['reduced']['source_count']==1000000 and len(chart['reduced']['bars'])<=1024;assert min(b['source_index'] for b in chart['reduced']['bars'])==0 and max(b['source_index'] for b in chart['reduced']['bars'])==999999
        for b in chart['reduced']['bars']:assert b['value']==b['source_index']==b['left'] and b['width']==1000000
        scene=await c.control(views['lifecycle'],lifecycle_epoch,window=[24,28],lane_offset=0);iso=data(scene,views['lifecycle'])['groups'][0]['lanes'][0]['phases'];assert any(p['content'] is not None and p['content']['value']=='2026-10-21T12:34:56Z' and p['source_start']==25 for p in iso)
        await c.send(type='subscribe_request',views=[]);await c.until('subscription');empty=await c.until('scene');assert not empty['entities']
        await c.send(type='subscribe_request',views=list(views.values()));await c.until('subscription');await c.until('scene');scene=await c.seek(0);seeks+=1;proofs+=observed(scene,views,reference,8,[0,10])
    async with websockets.connect(args.url,max_size=16*1024*1024,ping_interval=None) as ws:
        c=Client(ws);await c.send(type='hello_request',protocol='rerun-xr/1',token=token,max_minor=1,extensions=['multi_view','entity_attachments','recorded_blueprint','rich_series'],ts_client=time.time());await c.until('hello');await c.until('blueprint');scene=await c.until('scene');assert not panels(scene);assert any(p['kind']=='view_card' for p in parts(scene))
    return dict(authentic_static_observations=True,derived_degrees=True,observed_temporal_transitions=False,separate_synthetic_lifecycle=True,exact_source_proofs=proofs,seeks=seeks,all_eleven_native_types=True,million_bars_synthetic=True,hidden_restore=True,legacy_cards=True,malformed_controls_rollback=True)

async def run(args):
    reference=json.loads(args.reference.read_text());assert hashlib.sha256((args.reference.parent/'networkx-social-3.4.2.py').read_bytes()).hexdigest()==reference['source_sha256'];assert hashlib.sha256((args.reference.parent/'NETWORKX-LICENSE.txt').read_bytes()).hexdigest()==reference['license_sha256'];args.output.parent.mkdir(parents=True,exist_ok=True);token=secrets.token_hex(24);process=None
    with args.output.with_suffix('.server.log').open('w') as log:
        try:
            if args.server:
                bind=args.url.split('//')[1].split('/')[0];process=subprocess.Popen([str(args.server),'--file',str(args.recording),'--bind',bind,'--status-bind','127.0.0.1:0','--no-discovery','--paging-cache',str(args.output.parent/'page-cache'),'--replay-memory-mib','768'],env=dict(os.environ,RERUN_XR_TOKEN=token),stdout=log,stderr=subprocess.STDOUT);end=time.monotonic()+60
                while True:
                    assert process.poll() is None,'Server exited; see server log'
                    try:
                        with urllib.request.urlopen('http://'+bind+'/health',timeout=1) as response:
                            if response.status==200:break
                    except OSError:pass
                    assert time.monotonic()<end,'Server startup timed out';await asyncio.sleep(.2)
            else:token=os.environ['RERUN_XR_TOKEN']
            result=await exercise(args,token,reference);args.output.write_text(json.dumps(dict(result='passed',original_source_sha256=reference['source_sha256'],license_sha256=reference['license_sha256'],recording_sha256=hashlib.sha256(args.recording.read_bytes()).hexdigest(),hardware_verified=False,**result),indent=2)+'\n');print('PASS categorical genuine static source/derived degree + synthetic lifecycle/types/reduction/controls/hidden/legacy')
        finally:
            if process:
                process.terminate()
                try:process.wait(timeout=10)
                except subprocess.TimeoutExpired:process.kill();process.wait()
if __name__=='__main__':
    p=argparse.ArgumentParser(description=__doc__);p.add_argument('--server',type=Path);p.add_argument('--url',default='ws://127.0.0.1:8834/ws');p.add_argument('--reference',type=Path,default=Path('/Volumes/M2_EXT_1/Development/Datasets/m5/zachary-karate-club/source-reference.json'));p.add_argument('--recording',type=Path,required=True);p.add_argument('--output',type=Path,required=True);asyncio.run(run(p.parse_args()))
