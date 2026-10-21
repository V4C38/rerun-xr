#!/usr/bin/env python3
"""Original-row mapping proof over ordinary eager/paged WS replay; no generated robot samples."""
import argparse, asyncio, hashlib, json, math, os, secrets, struct, subprocess, time, urllib.request
from pathlib import Path
import websockets


def parts(scene):
    return [dict(p,view_id=e['view_id'],entity_idx=e['entity_idx'])
            for e in scene['entities'] for p in [e]+e.get('attachments',[])]

class Client:
    def __init__(self,ws): self.ws=ws; self.partial=None; self.blueprint=None
    async def send(self,**value): await self.ws.send(json.dumps(value)+'\n')
    async def next(self):
        while True:
            raw=await asyncio.wait_for(self.ws.recv(),90)
            if isinstance(raw,bytes):
                magic,minor,flags,identity,kind,size,total,offset=struct.unpack_from('<4sHHQIIII',raw)
                assert magic==b'NSEG' and minor==1 and flags==0 and kind==1 and size==len(raw)-24
                assert 0<len(raw)-32<=16352 and 0<total<=4*1024*1024
                if offset==0:
                    assert self.partial is None
                    self.partial=[identity,total,bytearray()]
                assert self.partial and self.partial[0]==identity and self.partial[1]==total and len(self.partial[2])==offset
                self.partial[2].extend(raw[32:]);assert len(self.partial[2])<=total
                if len(self.partial[2])!=total: continue
                raw=self.partial[2].decode('utf8');self.partial=None
            value=json.loads(raw)
            if value['type']=='network_cancel':
                if self.partial and self.partial[0]==value['transfer_id']: self.partial=None
                continue
            if value['type']=='blueprint': self.blueprint=value
            return value
    async def until(self,kind,predicate=lambda v:True,error=False):
        for _ in range(1000):
            value=await self.next()
            if value['type']=='error' and not error: raise AssertionError(value)
            if value['type']==kind and predicate(value): return value
        raise AssertionError('Missing '+kind)
    async def seek(self,t,timeline='frame'):
        await self.send(type='time_request',timeline=timeline,t=t,mode='paused')
        await self.until('time',lambda v:v['t']==t)
        return await self.until('scene',lambda v:v['t']==t)
    async def control(self,view,epoch,**controls):
        await self.send(type='categorical_view_request',view_id=view,epoch=epoch,controls=controls)
        await self.until('categorical_view_ack',lambda v:v['view_id']==view)
        return await self.until('scene')


def categorical(scene,kind): return next(p for p in parts(scene) if p['kind']==kind)
def data(scene,kind): return categorical(scene,kind)['params']['categorical']
def row_id(value): assert value.startswith('row_') and len(value)==36; int(value[4:],16)

def synthetic(scene,reference):
    original_rows={row["row_id"] for row in reference["source_rows"]}
    states=data(scene,'states');bars=data(scene,'bars');groups=states['groups']
    assert len(groups)==4 and states['total_lanes']==6
    assert len({g['instruction_id'] for g in groups})==4
    assert len({g['entity_idx'] for g in groups})==1 and all(g['entity_path']=='/sensors/points' for g in groups)
    errors=states['mapping_diagnostics'];assert len(errors)==1 and errors[0]['entity_path']=='/sensors/points'
    assert 'FixedSizeList' in errors[0]['message'],errors
    proofs=0
    for group in groups:
        if group.get('selector') in ('.x','.z'):
            primary=group['component_sources']['StateChange:state'];fallback=group['fallback_component_sources']['StateChange:state']
            assert primary['origin']=='recording' and primary['source_component']=='sensor:axes'
            assert fallback['origin']=='view_default' and fallback['source_time'] is None
            for lane in group['lanes']:
                i=lane['source_instance'];phases=lane['phases']
                assert len(phases)==(5 if i==0 else 4)
                by_time={p['source_start']:p for p in phases}
                if i==0: assert by_time[None]['source_static'] and by_time[None]['content']['value']=='900'
                assert by_time[10]['content'] is None
                for t,x,z in [(0,1,10),(5,3,30),(15,5,50)]:
                    p=by_time[t];row_id(p['source_row_id']);assert p['source_row_id'] in original_rows;expected=(x+i if group['selector']=='.x' else z*(i+1))
                    assert float(p['content']['value'])==expected;assert p['content']['rgba']==([220,80,100,255] if group['selector']=='.x' else [60,180,210,255]);proofs+=1
        else:
            lane=group['lanes'][0];assert len(lane['phases'])==2
            p=lane['phases'][0];source=group['component_sources']['StateChange:state']
            assert p['start']==-1 and p['end']==10 and p['source_start'] is None and p['source_static']
            assert p['source_row_id']==source['source_row_id'] and p['source_row_id'] in original_rows and p['content']['value'] in ('800','900')
            assert lane['phases'][1]['content'] is None;proofs+=1
    assert len(bars['charts'])==2 and len({c['instruction_id'] for c in bars['charts']})==2
    for chart in bars['charts']:
        row_id(chart['source_row_id']);assert chart['source_row_id'] in original_rows;source=chart['component_sources']['BarChart:values']
        assert chart['source_row_id']==source['source_row_id'] and chart['source_time']==source['source_time']
        expected=[9,8,7] if source['origin']=='view_default' else ([4,6,8] if scene['t']>=15 else [3,5,7] if scene['t']>=5 else [2,4,6])
        assert [b['value'] for b in chart['reduced']['bars']]==expected
        assert [b['width'] for b in chart['reduced']['bars']]==[.5,1,2]

    return proofs

async def exercise(args,token,reference):
    extensions=['multi_view','entity_attachments','recorded_blueprint','state_timelines','bar_charts','component_mappings','network_budget']
    proofs=0;seeks=0
    async with websockets.connect(args.url,max_size=4*1024*1024+24,max_queue=4,ping_interval=None) as ws:
        c=Client(ws);await c.send(type='hello_request',protocol='rerun-xr/1',token=token,max_minor=1,extensions=extensions,ts_client=time.time(),budgets={'max_bitrate_mbps':120})
        hello=await c.until('hello');assert 'component_mappings' in hello['extensions']
        await c.until('blueprint');scene=await c.until('scene')
        state_part=categorical(scene,'states');view=state_part['view_id'];epoch=state_part['params']['categorical']['epoch']
        if reference.get('synthetic'):
            scene=await c.seek(15);seeks+=1
            scene=await c.control(view,epoch,window=[-1,20],lane_offset=0)
            baseline=data(scene,'states');proofs+=synthetic(scene,reference)
            for t in [0,5,10,15,5,15]:
                scene=await c.seek(t);seeks+=1;proofs+=synthetic(scene,reference)
                if t==15: assert data(scene,'states')==baseline,'Repeat changed source identities/provenance'
            await c.send(type='categorical_view_request',view_id=view,epoch=epoch,controls={'window':[20,-1]})
            await c.until('error',error=True)
            scene=await c.seek(15);seeks+=1;assert data(scene,'states')==baseline,'Failed controls changed valid scene'
        else:
            timeline=reference['timeline'];by_path={}
            for sample in reference['samples'][timeline]: by_path.setdefault(sample['path'],[]).append(sample)
            # Pinned state lanes merge repeated equal labels; choose genuine transitions,
            # retaining original row identities instead of inventing rows for duplicates.
            transitions=[]
            for rows in by_path.values():
                changed=[];previous=None
                for row in rows:
                    bits=row['values'][0]['bits'] if row['values'][0]['value']!=0 else 'zero'
                    if bits!=previous and math.isfinite(row['values'][0]['value']): changed.append(row)
                    previous=bits
                assert changed
                transitions.append(changed)
            cases=[rows[i] for rows in transitions for i in sorted({0,len(rows)//2,len(rows)-1})]
            cases+=list(reversed(cases))[:4]
            for sample in cases:
                t=sample['time'];scene=await c.seek(t,timeline);seeks+=1
                epoch=data(scene,'states')['epoch'];scene=await c.control(view,epoch,window=[t-1,t+1],lane_offset=0)
                panel=data(scene,'states');assert panel['total_lanes']==8 and not panel['mapping_diagnostics']
                groups=[g for g in panel['groups'] if g['entity_path']==sample['path']]
                assert len(groups)==2 and len({g['instruction_id'] for g in groups})==2
                for group in groups:
                    phase=next(p for p in group['lanes'][0]['phases'] if p['source_row_id']==sample['row_id'] and p['content'])
                    actual=struct.pack('<d',float(phase['content']['value'])).hex()
                    expected=int(sample['values'][0]['bits'],16).to_bytes(8,'little').hex()
                    assert (actual==expected or float(phase['content']['value'])==sample['values'][0]['value']==0) and phase['source_start']==t
                    assert group['component_sources']['StateChange:state']['source_store_id']==reference['source_store_id'];proofs+=1
        views=[v['view_id'] for v in c.blueprint['views']]
        await c.send(type='subscribe_request',views=[]);await c.until('subscription')
        hidden=await c.until('scene');assert hidden['entities']==[]
        await c.send(type='subscribe_request',views=views);await c.until('subscription');await c.until('scene')
    async with websockets.connect(args.url,max_size=4*1024*1024+24,max_queue=4,ping_interval=None) as ws:
        c=Client(ws);await c.send(type='hello_request',protocol='rerun-xr/1',token=token,max_minor=1,extensions=[v for v in extensions if v!='component_mappings'],ts_client=time.time())
        hello=await c.until('hello');assert 'component_mappings' not in hello['extensions']
        await c.until('blueprint');scene=await c.until('scene')
        assert any(p['kind']=='panel_diagnostic' for p in parts(scene)), 'Legacy mappings were silently substituted'
        assert all('instruction_id' not in g for p in parts(scene) for g in p['params'].get('categorical',{}).get('groups',[]))
    return dict(proofs=proofs,seeks=seeks,hidden_restore=True,legacy_diagnostics=True,synthetic=bool(reference.get('synthetic')),physical_headset=False,pinned_integer_label_normalization=True)

async def run(args):
    reference=json.loads(args.reference.read_text());args.output.parent.mkdir(parents=True,exist_ok=True)
    token=secrets.token_hex(24);process=None;receipt={}
    with args.output.with_suffix('.server.log').open('w') as log:
        try:
            bind=args.url.split('//',1)[1].split('/',1)[0]
            command=[str(args.server),'--file',str(args.recording),'--bind',bind,'--status-bind','127.0.0.1:0','--no-discovery','--paging-cache',str(args.output.parent/'page-cache'),'--replay-memory-mib','768']
            if args.eager:command+=['--eager-file']
            process=subprocess.Popen(command,env=dict(os.environ,RERUN_XR_TOKEN=token),stdout=log,stderr=subprocess.STDOUT)
            until=time.monotonic()+120
            while True:
                assert process.poll() is None,'Server exited; see log'
                try:
                    with urllib.request.urlopen('http://'+bind+'/health',timeout=1) as response:
                        if response.status==200:break
                except OSError:pass
                assert time.monotonic()<until,'Server startup deadline';await asyncio.sleep(.2)
            result=await exercise(args,token,reference)
            receipt=dict(result='passed',recording_sha256=hashlib.sha256(args.recording.read_bytes()).hexdigest(),eager=args.eager,**result)
            args.output.write_text(json.dumps(receipt,indent=2)+'\n');print('PASS original-source component mappings',receipt)
        finally:
            if process:
                process.terminate()
                try:process.wait(timeout=10)
                except subprocess.TimeoutExpired:process.kill();process.wait()
                args.output.with_suffix('.shutdown.json').write_text(json.dumps({'pid':process.pid,'reaped':True,'exit_code':process.returncode})+'\n')
if __name__=='__main__':
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--server',type=Path,required=True);parser.add_argument('--recording',type=Path,required=True);parser.add_argument('--reference',type=Path,required=True);parser.add_argument('--output',type=Path,required=True);parser.add_argument('--url',default='ws://127.0.0.1:8844/ws');parser.add_argument('--eager',action='store_true');asyncio.run(run(parser.parse_args()))
