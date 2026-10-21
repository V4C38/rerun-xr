#!/usr/bin/env python3
import asyncio,json,os,struct,hashlib,time,argparse,subprocess,socket,urllib.request,resource,sys,secrets
from pathlib import Path
import websockets
async def probe(url,token):
    async with websockets.connect(url,max_size=64*1024*1024+24,open_timeout=30) as ws:
        states=[];backlog=[];notices=[]
        async def send(**kw): await ws.send(json.dumps(kw)+"\n")
        async def take(kind,expected=None):
            deadline=time.monotonic()+180
            for _ in range(2000):
                remaining=deadline-time.monotonic()
                if remaining<=0:raise TimeoutError('Missing control '+kind)
                raw=await asyncio.wait_for(ws.recv(),remaining)
                if isinstance(raw,bytes): raise AssertionError('Unsolicited source bytes')
                value=json.loads(raw)
                if value['type']=='replay_state': states.append(value)
                if value['type']=='prefetch':notices.append(value)
                if value['type']=='error': raise AssertionError(value)
                if value['type']==kind and (expected is None or expected(value)):return value
            raise AssertionError('Missing '+kind)
        await send(type='hello_request',protocol='rerun-xr/1',token=token,ts_client=time.time(),max_minor=1,extensions=['paged_replay','multi_view','entity_attachments','timeline_density']+(['replay_prefetch'] if args.prefetch else []),budgets={'max_points':args.max_points})
        hello=await take('hello');assert 'paged_replay' in hello['extensions']
        recording=await take('recording');initial=await take('scene')
        timeline=next(t for t in recording['timelines'] if t['name']=='recording');lo,hi=timeline['range']
        results=[];seen={}
        def parts(scene):
            for e in scene['entities']:
                yield e
                for p in e.get('attachments',[]):yield dict(e,**p)
        async def scene_at(t):
            await send(type='time_request',timeline='recording',t=t)
            return await take('scene',lambda s:s['t']==t)
        for t in [lo,hi,lo+100000000,(lo+hi)//2,lo,hi]:
            scene=await scene_at(t);entities=list(parts(scene));ids=sorted({b for e in entities for b in e.get('blob_ids',[])+e.get('resource_blob_ids',[])})
            assert any(e['params']['entity_path']=='/world/static' for e in entities),entities
            assert any(e['params']['entity_path']=='/world/points' for e in entities),entities
            hashes={};frame_bytes=0
            for start in range(0,len(ids),256):
                wanted=set(ids[start:start+256]);await send(type='blob_request',blob_ids=list(wanted))
                while wanted:
                    raw=await asyncio.wait_for(ws.recv(),60)
                    if isinstance(raw,str):
                        msg=json.loads(raw)
                        if msg['type']=='replay_state':states.append(msg);continue
                        if msg['type']=='error':raise AssertionError(msg)
                        continue
                    fourcc,minor,flags,blob,entity,size=struct.unpack_from('<4sHHQII',raw)
                    assert len(raw)==size+24 and blob in wanted
                    frame_bytes+=len(raw);wanted.remove(blob);hashes[blob]=hashlib.sha256(raw).hexdigest()
            if t in seen: assert hashes==seen[t],'Repeated/reverse seek changed immutable content'
            seen[t]=hashes;results.append({'t':t,'blobs':len(ids),'bytes':frame_bytes,'point_slots':scene.get('point_slots')})
        await send(type='subscribe_request',views=[]);await take('subscription');await take('time')
        await send(type='subscribe_request',views=[0]);restored=await take('scene');assert restored['entities']
        for t in [lo,hi,lo+100000000,hi-100000000,lo]:await send(type='time_request',timeline='recording',t=t)
        latest=await take('scene',lambda s:s['t']==lo);assert latest['entities']
        prefetched=None
        if args.prefetch:
            # Earlier same-cursor notices belong to superseded extraction tickets.
            # Ask one stable authoritative query, then await its fresh hint.
            notices.clear()
            await scene_at(lo)
            notice=await take('prefetch',lambda n:n['t']==lo)
            hints={r['blob_id']:r['bytes'] for r in notice['resources']}
            assert len(hints)<=16 and sum(hints.values())<=8*1024*1024 and hints
            await send(type='blob_request',blob_ids=list(hints));future={}
            while len(future)<len(hints):
                raw=await asyncio.wait_for(ws.recv(),60)
                if isinstance(raw,str):
                    msg=json.loads(raw)
                    if msg['type']=='error':raise AssertionError(msg)
                    continue
                blob=struct.unpack_from('<Q',raw,8)[0];assert blob in hints and len(raw)==hints[blob]
                future[blob]=hashlib.sha256(raw).hexdigest()
            next_scene=await scene_at(lo+100000000)
            next_ids={b for e in parts(next_scene) for b in e.get('blob_ids',[])+e.get('resource_blob_ids',[])}
            reused=next_ids.intersection(future);assert reused,'Speculative source sample differs from authoritative next query'
            await send(type='blob_request',blob_ids=list(reused));verified=set()
            while len(verified)<len(reused):
                raw=await asyncio.wait_for(ws.recv(),60)
                if isinstance(raw,str):continue
                blob=struct.unpack_from('<Q',raw,8)[0];assert hashlib.sha256(raw).hexdigest()==future[blob];verified.add(blob)
            prefetched={'resources':len(hints),'bytes':sum(hints.values()),'identical_next_scene_resources':len(reused)}
        # Exercise normal playing ticks through the ordinary-file actor too.
        # They must publish complete scenes while coalescing queued cursor targets.
        await send(type='time_request',mode='playing',speed=1.0)
        playing_scenes=set();playing_hints=0;playing_seconds=set();started=time.monotonic();deadline=started+args.play_seconds
        while time.monotonic()<deadline:
            try:raw=await asyncio.wait_for(ws.recv(),max(.01,deadline-time.monotonic()))
            except asyncio.TimeoutError:break
            assert isinstance(raw,str),'Unrequested bytes during playback'
            value=json.loads(raw)
            if value['type']=='error':raise AssertionError(value)
            if value['type']=='replay_state':states.append(value)
            if value['type']=='scene':
                playing_scenes.add(value['t']);playing_seconds.add(int(time.monotonic()-started))
            if value['type']=='prefetch':
                playing_hints+=1
                assert len(value['resources'])<=16 and sum(r['bytes'] for r in value['resources'])<=8*1024*1024
        assert len(playing_scenes)>=3,'Playing cursor updates starved complete source scenes'
        assert len(playing_seconds)>=max(2,int(args.play_seconds*.8)), 'Complete playback stalled before the end of the observation window'
        await send(type='time_request',mode='paused')
        await take('time',lambda value:value.get('mode')=='paused')
        playback={'distinct_complete_scenes':len(playing_scenes),'bounded_prefetch_notices':playing_hints,'wall_seconds':args.play_seconds,'seconds_with_complete_scenes':sorted(playing_seconds)}
        assert states and any(s['state']=='ready' and s['mode']=='paged' for s in states),states
        peak=max(s['progress']['peak_bytes'] for s in states)
        assert peak<=args.memory_mib*1024*1024
        return {'passed':True,'synthetic':True,'source_range':[lo,hi],'source_bytes':args.source.stat().st_size,'shared_budget':args.memory_mib*1024*1024,'negotiated_max_points':args.max_points,'charged_peak':peak,'seeks':results,'rapid_seek_latest':latest['t'],'prefetch':prefetched,'playback':playback,'readiness_phases':sorted(set(s['progress']['phase'] for s in states))}
p=argparse.ArgumentParser();p.add_argument('source',type=Path);p.add_argument('--binary',type=Path,required=True);p.add_argument('--output',type=Path,required=True);p.add_argument('--memory-mib',type=int,default=576);p.add_argument('--prefetch',action='store_true');p.add_argument('--max-points',type=int,default=160002);p.add_argument('--play-seconds',type=int,default=3);args=p.parse_args();assert 3<=args.play_seconds<=60;assert args.source.stat().st_size > args.memory_mib*1024*1024
with socket.socket() as listener:listener.bind(('127.0.0.1',0));port=listener.getsockname()[1]
args.output.parent.mkdir(parents=True,exist_ok=True)
binary_sha256=hashlib.file_digest(args.binary.open('rb'),'sha256').hexdigest()
token=secrets.token_urlsafe(32);env=dict(os.environ,RERUN_XR_TOKEN=token,RERUN_XR_PAGING_TRACE='1')
with args.output.with_suffix('.server.log').open('w') as log,subprocess.Popen([str(args.binary),'--file',str(args.source),'--bind',f'127.0.0.1:{port}','--replay-memory-mib',str(args.memory_mib),'--paging-cache',str(args.output.parent/'source-cache')],env=env,stdout=log,stderr=log) as server:
    try:
        for _ in range(600):
            if server.poll() is not None:raise RuntimeError('Server exited')
            try:
                urllib.request.urlopen(f'http://127.0.0.1:{port}/health',timeout=1);break
            except OSError:time.sleep(.1)
        result=asyncio.run(probe(f'ws://127.0.0.1:{port}/ws',token))
    finally:
        server.terminate()
        try:server.wait(timeout=30)
        except subprocess.TimeoutExpired:server.kill();server.wait()

result['binary_sha256']=binary_sha256
result['source_sha256']=hashlib.file_digest(args.source.open('rb'),'sha256').hexdigest()
result['hardware_verified']=False
result['process_peak_rss_bytes']=resource.getrusage(resource.RUSAGE_CHILDREN).ru_maxrss*(1 if sys.platform=='darwin' else 1024)
assert result['process_peak_rss_bytes']<=result['shared_budget']
args.output.write_text(json.dumps(result,indent=2));print(json.dumps(result))
