#!/usr/bin/env python3
"""Independent observed-network topology + public wire replay checks; owns/stops its server."""
import argparse,asyncio,hashlib,json,os,secrets,subprocess,time,urllib.request
from pathlib import Path
import websockets

class Client:
    def __init__(self,ws):self.ws=ws;self.blueprint=None;self.scenes=[]
    async def send(self,**value):await self.ws.send(json.dumps(value)+"\n")
    async def until(self,kind,predicate=lambda v:True,timeout=20):
        deadline=time.monotonic()+timeout
        while time.monotonic()<deadline:
            raw=await asyncio.wait_for(self.ws.recv(),deadline-time.monotonic())
            assert isinstance(raw,str),'Graph must not fabricate binary geometry resources'
            value=json.loads(raw);assert value['type']!='error',value
            if value['type']=='blueprint':self.blueprint=value
            if value['type']=='scene':self.scenes.append((time.monotonic(),value))
            if value['type']==kind and predicate(value):return value
        raise AssertionError('Missing '+kind)
    async def seek(self,t):
        await self.send(type='time_request',timeline='recording',t=t,mode='paused')
        await self.until('time',lambda v:v['t']==t)
        return await self.until('scene',lambda v:v['t']==t)

def parts(scene):
    result=[]
    for entity in scene['entities']:
        result.append(entity)
        result.extend(dict(part,view_id=entity['view_id'],entity_idx=entity['entity_idx']) for part in entity.get('attachments',[]))
    return result

def verify(scene,views,reference,cleared=False):
    graph={p['view_id']:p for p in parts(scene) if p['kind']=='graph'}
    assert set(graph)==set(views.values()),(set(graph),views,[(p['kind'],p['view_id'],p.get('params',{}).get('reason')) for p in parts(scene)])
    first=graph[views['empirical']]['params']['graph'];second=graph[views['alternate']]['params']['graph'];synthetic=graph[views['synthetic']]['params']['graph']
    assert len(first['nodes'])==34 and len(first['edges'])==78
    by_id={n['id']:n for n in first['nodes']}
    assert set(by_id)=={n['id'] for n in reference['nodes']}
    for row in reference['nodes']:assert by_id[row['id']]['rgba']==row['rgba']
    actual={tuple(sorted((first['nodes'][e['source']]['id'],first['nodes'][e['target']]['id']),key=int)) for e in first['edges']}
    assert actual=={(e['source'],e['target']) for e in reference['edges']}
    assert all(not e['directed'] for e in first['edges'])
    assert second['background']==[18,22,30,255] and second['visual_bounds']==[-400,400,-400,400],second
    assert all(n['label'] is None and n['radius']==8 and n['rgba']==[20,200,80,255] for n in second['nodes']),second
    assert {n['id']:n['entity_idx'] for n in second['nodes']}=={n['id']:n['entity_idx'] for n in first['nodes']}
    assert len(synthetic['nodes'])==(0 if cleared else 3)
    assert len(synthetic['edges'])==(0 if cleared else 5)
    if not cleared:
        assert all(n['fixed'] for n in synthetic['nodes'])
        assert all(e['directed'] for e in synthetic['edges'])
        assert sum(e['source']==e['target'] for e in synthetic['edges'])==1
    assert all(not p.get('blob_ids') for p in graph.values())
    return first

async def exercise(args,token,reference):
    async with websockets.connect(args.url,max_size=4*1024*1024,ping_interval=None) as ws:
        c=Client(ws);await c.send(type='hello_request',protocol='rerun-xr/1',token=token,max_minor=1,extensions=['multi_view','entity_attachments','recorded_blueprint','graph_panels','rich_series'],ts_client=time.time())
        hello=await c.until('hello');assert 'graph_panels' in hello['extensions']
        await c.until('blueprint');args.output.with_name('wire-blueprint.json').write_text(json.dumps(c.blueprint,indent=2)+'\n');assert c.blueprint['source']=='recording'
        views={}
        for v in c.blueprint['views']:
            if v['name'].startswith('Observed Zachary'):views['empirical']=v['view_id']
            elif v['name'].startswith('Same original'):views['alternate']=v['view_id']
            elif v['name'].startswith('Synthetic directed'):views['synthetic']=v['view_id']
        assert len(views)==3,c.blueprint
        scene=await c.until('scene');verify(scene,views,reference)
        first_revision=next(p['params']['graph']['revision'] for p in parts(scene) if p['kind']=='graph' and p['view_id']==views['empirical'])
        while not all(p['params']['graph']['settled'] for p in parts(scene) if p['kind']=='graph'):
            scene=await c.until('scene',timeout=15);verify(scene,views,reference)
        assert next(p['params']['graph']['revision'] for p in parts(scene) if p['kind']=='graph' and p['view_id']==views['empirical'])>first_revision,'Paused layout never progressed'
        progressive=[at for at,s in c.scenes if s['t']==scene['t']]
        assert len(progressive)>=10,'No bounded progressive snapshots'
        assert all(b-a>=.12 for a,b in zip(progressive,progressive[1:])),progressive
        for cursor in [1_000_000_000,2_000_000_000,3_000_000_000,2_000_000_000,0]:verify(await c.seek(cursor),views,reference,cleared=cursor==2_000_000_000)
        await c.send(type='budget_request',rates={'graphs':0})
        # The generic receiver rejects errors; invalid-budget reply is inspected directly.
        while True:
            value=json.loads(await asyncio.wait_for(ws.recv(),10))
            if value['type']=='error':assert value['code']=='request_failed';break
        verify(await c.seek(0),views,reference)
        await c.send(type='subscribe_request',views=[]);await c.until('subscription');empty=await c.until('scene');assert not empty['entities'],'Hidden graphs retained extraction'
        try:
            raw=await asyncio.wait_for(ws.recv(),.65)
            value=json.loads(raw);assert value['type']!='scene','Hidden graph layout kept extracting'
        except asyncio.TimeoutError:pass
        await c.send(type='subscribe_request',views=list(views.values()));await c.until('subscription');verify(await c.until('scene'),views,reference)
        return {'source_nodes':34,'source_edges':78,'progressive_scenes':len(progressive),'clear_reverse_repeat':True,'authored_view_overrides':True,'shared_source_ids':True,'hidden_extraction':True,'invalid_budget_atomic':True}

async def run(args):
    reference=json.loads(args.reference.read_text());assert hashlib.sha256((args.reference.parent/'networkx-social-3.4.2.py').read_bytes()).hexdigest()==reference['source_sha256'];token=secrets.token_hex(24);process=None
    args.output.parent.mkdir(parents=True,exist_ok=True)
    log=args.output.with_suffix('.server.log').open('w')
    try:
        if args.server:
            bind=args.url.split('//')[1].split('/')[0]
            process=subprocess.Popen([str(args.server),'--file',str(args.recording),'--bind',bind],env=dict(os.environ,RERUN_XR_TOKEN=token),stdout=log,stderr=subprocess.STDOUT)
            deadline=time.monotonic()+60
            while True:
                assert process.poll() is None,'Graph server exited; inspect '+str(args.output.with_suffix('.server.log'))
                try:
                    with urllib.request.urlopen('http://'+bind+'/health',timeout=1) as response:
                        if response.status==200:break
                except OSError:pass
                assert time.monotonic()<deadline,'Graph source startup timed out'
                await asyncio.sleep(.2)
        else:token=os.environ['RERUN_XR_TOKEN']
        result=await exercise(args,token,reference)
        args.output.write_text(json.dumps(dict(result='passed',source_sha256=reference['source_sha256'],rrd_sha256=hashlib.sha256(args.recording.read_bytes()).hexdigest(),hardware_verified=False,**result),indent=2)+'\n')
        print('PASS observed empirical Graph source/wire, progressive pinned layout, authored styles, repeated/reverse/clear/hidden/atomic budget')
    finally:
        if process:
            process.terminate()
            try:process.wait(timeout=10)
            except subprocess.TimeoutExpired:process.kill();process.wait()
        log.close()

if __name__=='__main__':
    base=Path(os.environ.get('RERUN_XR_BUILDS','/Volumes/M2_EXT_1/Development/Builds'))/'graph-next'
    p=argparse.ArgumentParser(description=__doc__);p.add_argument('--url',default='ws://127.0.0.1:8896/ws');p.add_argument('--server',type=Path);p.add_argument('--reference',type=Path,default=base/'corpus/source-reference.json');p.add_argument('--recording',type=Path,default=base/'corpus/zachary-observed.rrd');p.add_argument('--output',type=Path,default=base/'transport-verification.json');asyncio.run(run(p.parse_args()))
