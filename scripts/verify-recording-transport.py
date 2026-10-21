#!/usr/bin/env python3
"""Probe authentic recordings through the server; this is not demo acceptance.

Requires websockets, numpy and Pillow. Run with scripts/dev and an external uv environment.
Reports actual missing software, exact replay identities and source-depth comparison.
"""
import argparse
import asyncio
from bisect import bisect_right
from decimal import Decimal
from importlib import import_module
import json
import os
from pathlib import Path
import secrets
import socket
import struct
import subprocess
import sys
import time
import traceback
import urllib.request

sys.path.insert(0,str(Path(__file__).parent))
sha256 = import_module('recording-corpus').sha256


async def probe(endpoint, token, mode, source_root):
    import websockets
    async with websockets.connect(endpoint, max_size=64*1024*1024+24) as ws:
        async def send(message):
            await ws.send(json.dumps(message)+'\n')
        async def receive(kind, forbidden=()):
            for _ in range(100):
                message = await asyncio.wait_for(ws.recv(), 60)
                if isinstance(message,bytes):
                    continue
                value = json.loads(message)
                if value['type'] in forbidden:
                    raise AssertionError('Hidden view emitted '+value['type'])
                if value['type']=='error' and kind!='error':
                    raise RuntimeError(value)
                if value['type']==kind:
                    return value
            raise RuntimeError('Reply did not arrive: '+kind)
        await send(dict(type='hello_request',protocol='rerun-xr/1',max_minor=1,extensions=['entity_attachments','multi_view'],budgets={'max_instances':16},token=token,ts_client=time.time()))
        hello=await receive('hello'); assert hello['minor']==1
        recording = await receive('recording')
        initial_scene=await receive('scene')
        def parts(scene):
            for entity in scene['entities']:
                yield entity
                for part in entity.get('attachments',[]):
                    yield dict(entity,**part)
        def blob_ids(scene):
            return sorted(set(blob for e in parts(scene) for blob in e.get('blob_ids',[])+e.get('resource_blob_ids',[])))
        timeline = next((t for t in recording['timelines'] if t['name']==('recording' if mode=='rgbd' else 'log_time')), None)
        if timeline is None:
            raise RuntimeError('Required source timeline missing')
        start,end=timeline['range']
        samples=[]
        seen={}
        base=max(start,end-2_000_000_000)
        for cursor in [base, base+80_000_000, base+1_000_000_000, base]:
            cursor=min(cursor,end)
            await send(dict(type='time_request',timeline=timeline['name'],t=cursor))
            scene=await receive('scene')
            entities=list(parts(scene))
            ids=blob_ids(scene)
            if cursor in seen and seen[cursor]!=ids:
                raise AssertionError('Repeat/reverse seek changed content identities')
            seen[cursor]=ids
            frames={}
            if ids:
                await send(dict(type='blob_request',blob_ids=ids))
                while len(frames)<len(set(ids)):
                    frame=await asyncio.wait_for(ws.recv(),60)
                    if not isinstance(frame,bytes):
                        raise RuntimeError('Unexpected reply while reading blobs: '+str(frame)[:200])
                    fourcc,minor,flags,blob,entity,size=struct.unpack_from('<4sHHQII',frame)
                    assert minor in (0,1) and flags==0 and len(frame)==24+size
                    frames[blob]=frame
            missing=[]
            series_buckets={}
            if mode=='rgbd':
                depth=next((e for e in entities if e['kind']=='depth'),None)
                image=next((e for e in entities if e['kind']=='image'),None)
                if depth is None or image is None:
                    missing.append('depth cloud or color image unavailable')
                else:
                    assert depth['rate']['delivered_hz']==5
                    assert depth['density']['delivered']==76800 and depth['density']['source']==307200
                    assert depth['params']['color_entity_idx']==image['entity_idx']
                    assert image['params']['camera_path']=='/camera'
                    frame=frames[depth['blob_ids'][0]]
                    assert frame[:4]==b'DPTH'
                    w,h,fmt,meter=struct.unpack_from('<HHI f',frame,24)
                    assert (w,h,fmt,meter)==(320,240,1,5000.)
                    if source_root:
                        import numpy as np
                        from PIL import Image
                        entries=[]
                        for line in (source_root/'depth.txt').read_text().splitlines():
                            if line and not line.startswith('#'):
                                ts,path=line.split();entries.append((int(Decimal(ts)*1_000_000_000),path))
                        at=bisect_right([t for t,_ in entries],depth['params']['sample_time'])-1
                        assert at>=0
                        with Image.open(source_root/entries[at][1]) as im:
                            original=np.asarray(im,dtype=np.uint32)
                        blocks=original.reshape(240,2,320,2).transpose(0,2,1,3).reshape(240,320,4)
                        count=(blocks>0).sum(axis=2)
                        sorted_blocks=np.sort(np.where(blocks>0,blocks,65536),axis=2)
                        indices=np.maximum(count-1,0)//2
                        expected=np.take_along_axis(sorted_blocks,indices[:,:,None],axis=2)[:,:,0]
                        expected=np.where(count>0,expected,0)
                        delivered=np.frombuffer(frame,dtype='<u2',count=76800,offset=36).reshape(240,320)
                        assert np.array_equal(expected,delivered), 'Delivered depth differs from independent source median'
            else:
                for path,kind in [('/world/color_image','image'),('/world/global_map','points'),('/world/global_costmap','mesh')]:
                    if not any(e['params'].get('entity_path')==path and e['kind']==kind for e in entities): missing.append(path+' requires '+kind)
                actual_series={entry['name'] for e in entities if e['kind']=='series' for entry in e['params'].get('series',[])}
                required_series={'/plots/cmd_vel/linear_x','/plots/cmd_vel/angular_z','/plots/odom/x','/plots/odom/y'}
                missing += ['Missing recorded scalar '+path for path in sorted(required_series-actual_series)]
                if not any(e['params'].get('role')=='pinhole_frustum' for e in entities): missing.append('calibrated camera frustum')
                if not any(frame[:4]==b'INST' for frame in frames.values()): missing.append('solid primitive INST payload')
                costmap=next((e for e in entities if e['params'].get('entity_path')=='/world/global_costmap' and e['kind']=='mesh'),None)
                if costmap is not None and not costmap.get('resource_blob_ids'): missing.append('textured costmap resource')
                for e in entities:
                    if e['kind']=='series':
                        frame=frames[e['blob_ids'][0]];assert frame[:4]==b'SERS'
                        view,count=struct.unpack_from('<II',frame,24);assert view==e['view_id'] and count==len(e['params']['series'])
                        offset=32
                        for _ in range(count):
                            identity,n,flags=struct.unpack_from('<III',frame,offset);offset+=12
                            assert flags<=3 and n<=4096
                            series_buckets[str(identity)]=n
                            if mode=='go2': assert n>0, 'Go2 default visible source plot is empty'
                            times=struct.unpack_from('<'+'q'*n,frame,offset);assert all(a<=b for a,b in zip(times,times[1:]))
                            offset+=n*((24 if flags&1 else 16)+(1 if flags&2 else 0))
                        assert offset==len(frame)
            samples.append(dict(cursor=cursor, series_buckets=series_buckets, kinds={kind:sum(e['kind']==kind for e in entities) for kind in {e['kind'] for e in entities}},
                                missing=missing,diagnostics=[dict(path=e['params'].get('entity_path'),reason=e['params']['reason']) for e in entities if e['params'].get('reason')]))
        # Exercise the entire sparse recording, allowing legitimately absent data.
        matrix=sorted(set(start+(end-start)*index//23 for index in range(24))|{start,min(start+1,end),max(start,end-1),end})
        full_range=[];range_ids={}
        for cursor in matrix:
            await send(dict(type='time_request',timeline=timeline['name'],t=cursor,mode='paused'))
            fact=await receive('time');assert fact['t']==cursor and fact['mode']=='paused'
            snapshot=await receive('scene');range_ids[cursor]=blob_ids(snapshot)
            full_range.append(dict(cursor=cursor,presentations=len(list(parts(snapshot))),blobs=len(range_ids[cursor])))
        for cursor in [matrix[-1],matrix[len(matrix)//2],matrix[0],matrix[-1]]:
            await send(dict(type='time_request',timeline=timeline['name'],t=cursor,mode='paused'))
            assert (await receive('time'))['t']==cursor
            assert blob_ids(await receive('scene'))==range_ids[cursor],'Full-range reverse/repeat identity changed'
        sparse_steps=[]
        for cursor in [start,start+(end-start)//2]:
            await send(dict(type='time_request',timeline=timeline['name'],t=cursor,mode='paused'));await receive('time');await receive('scene')
            await send(dict(type='step_request',direction=1));next_fact=await receive('time');await receive('scene')
            assert next_fact['t']>cursor and next_fact['mode']=='paused'
            await send(dict(type='step_request',direction=-1));previous_fact=await receive('time');await receive('scene')
            assert previous_fact['t']<next_fact['t']
            await send(dict(type='step_request',direction=1));again=await receive('time');await receive('scene')
            assert again['t']==next_fact['t'],'Recorded update stepping is not reversible'
            sparse_steps.append(dict(from_cursor=cursor,next_recorded=next_fact['t'],previous_recorded=previous_fact['t']))
        await send(dict(type='subscribe_request',views=[]));await receive('subscription')
        await send(dict(type='time_request',timeline=timeline['name'],t=start));await receive('time', forbidden=('scene','blueprint'))
        # A following subscription reply proves the hidden request emitted no scene.
        await send(dict(type='subscribe_request',views=[]));await receive('subscription', forbidden=('scene','blueprint'))
        views=sorted({e.get('view_id',0) for e in entities}) or [0]
        await send(dict(type='subscribe_request',views=views));await receive('subscription')
        await receive('scene')
        # A rejected mixed budget must leave all negotiated limits and content intact.
        await send(dict(type='time_request',timeline=timeline['name'],t=base,mode='paused'))
        before=await receive('scene')
        await send(dict(type='budget_request',rates={'points':1},budgets={'max_points':0}))
        error=await receive('error');assert error['type']=='error'
        await send(dict(type='time_request',timeline=timeline['name'],t=base,mode='paused'))
        after=await receive('scene');assert blob_ids(before)==blob_ids(after),'Rejected budget mutated content'
        instance_budget_verified=False
        if mode=='go2':
            await send(dict(type='budget_request',budgets={'max_instances':16}))
            limited=await receive('scene')
            instances=[e for e in parts(limited) if e['kind']=='instances']
            expected_instances={e['entity_idx'] for e in parts(before) if e['kind']=='instances'}
            assert {e['entity_idx'] for e in instances}==expected_instances, 'Instance budget removed a source entity'
            assert 0<sum(e['density']['delivered'] for e in instances)<=16, 'Negotiated instance cap exceeded'
            await send(dict(type='budget_request',budgets={'max_instances':1}))
            await receive('error')
            await send(dict(type='time_request',timeline=timeline['name'],t=base,mode='paused'))
            unchanged=await receive('scene')
            assert blob_ids(unchanged)==blob_ids(limited), 'Rejected instance budget mutated content'
            await send(dict(type='budget_request',budgets={'max_instances':32768}));await receive('scene')
            instance_budget_verified=True
        per_view=True
        for hidden in views:
            remaining=[v for v in views if v!=hidden]
            await send(dict(type='subscribe_request',views=remaining));await receive('subscription')
            if remaining:
                filtered=await receive('scene');assert all(e.get('view_id',0)!=hidden for e in parts(filtered))
            await send(dict(type='subscribe_request',views=views));await receive('subscription');await receive('scene')
        playback=[]
        for speed in [.5,1.,2.]:
            await send(dict(type='time_request',timeline=timeline['name'],t=base,mode='playing',speed=speed))
            fact=await receive('time');assert fact['mode']=='playing' and fact['speed']==speed
            while fact['t']<=base: fact=await receive('time')
            assert fact['t']<=end
            await send(dict(type='time_request',mode='paused'));fact=await receive('time')
            while fact['mode']!='paused':fact=await receive('time')
            await receive('scene');playback.append(speed)
        await send(dict(type='step_request',direction=-1));fact=await receive('time');assert fact['mode']=='paused'
        await receive('scene')
        return dict(instance_budget_verified=instance_budget_verified,full_range_samples=full_range,sparse_recorded_steps=sparse_steps,playback_speeds=playback,per_view_hide=per_view,invalid_budget_transaction=True,scope='server transport only; Unity/demo acceptance remains open',timeline=timeline,samples=samples,
                    reverse_seek_identity=True, hidden_cursor_updates=True, reopened=True,
                    source_depth_median_verified=mode=='rgbd' and source_root is not None)


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('source',type=Path)
    parser.add_argument('--mode',choices=['go2','rgbd'],required=True)
    parser.add_argument('--source-root',type=Path)
    parser.add_argument('--report',type=Path,required=True)
    args=parser.parse_args()
    report=args.report.resolve()
    if not report.is_relative_to(Path(os.environ['RERUN_XR_BUILDS']).resolve()):
        parser.error('Reports must be under RERUN_XR_BUILDS')
    with socket.socket() as listener:
        listener.bind(('127.0.0.1',0));port=listener.getsockname()[1]
    token=secrets.token_urlsafe(24)
    binary=Path(os.environ.get('RERUN_XR_SERVER',str(Path(os.environ['CARGO_TARGET_DIR'])/'debug/rerun-xr-server')))
    env=dict(os.environ,RERUN_XR_TOKEN=token)
    result=dict(source=str(args.source.resolve()),source_sha256=sha256(args.source),demo_acceptance='pending')
    with subprocess.Popen([str(binary),'--file',str(args.source),'--bind',f'127.0.0.1:{port}'],env=env,stdout=subprocess.DEVNULL) as server:
        try:
            for _ in range(600):
                if server.poll() is not None: raise RuntimeError('Source server exited')
                try:
                    with urllib.request.urlopen(f'http://127.0.0.1:{port}/health',timeout=1):break
                except OSError:time.sleep(.1)
            else:raise TimeoutError('Server readiness')
            result.update(asyncio.run(probe(f'ws://127.0.0.1:{port}/ws',token,args.mode,args.source_root)))
            result['result']='missing_software' if any(s['missing'] for s in result['samples']) else 'transport_passed'
        except Exception as error:
            result.update(result='failed',error=type(error).__name__+': '+str(error),traceback=traceback.format_exc())
        finally:
            server.terminate()
            try:server.wait(timeout=10)
            except subprocess.TimeoutExpired:server.kill();server.wait()
    report.parent.mkdir(parents=True,exist_ok=True)
    report.write_text(json.dumps(result,indent=2)+'\n')
    print(json.dumps(result,indent=2))
    return 0 if result['result']=='transport_passed' else 1


if __name__=='__main__':
    sys.exit(main())
