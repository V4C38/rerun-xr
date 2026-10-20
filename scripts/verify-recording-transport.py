#!/usr/bin/env python3
"""Probe authentic recordings through the server; this is not demo acceptance.

Uses the adjacent DimOS Python env (websockets, numpy, Pillow). Run via scripts/dev.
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
                if value['type']=='error':
                    raise RuntimeError(value)
                if value['type']==kind:
                    return value
            raise RuntimeError('Reply did not arrive: '+kind)
        await send(dict(type='hello_request',protocol='rerun-xr/1',token=token,ts_client=time.time()))
        recording = await receive('recording')
        await receive('scene')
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
            ids=sorted(blob for e in scene['entities'] for blob in e['blob_ids'])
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
                    assert minor==flags==0 and len(frame)==24+size
                    frames[blob]=frame
            missing=[]
            if mode=='rgbd':
                depth=next((e for e in scene['entities'] if e['kind']=='depth'),None)
                image=next((e for e in scene['entities'] if e['kind']=='image'),None)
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
                for path,kind in [('/world/color_image','image'),('/world/global_map','points'),('/world/global_costmap','mesh'),('/plots/cmd_vel/linear_x','series'),('/plots/cmd_vel/angular_z','series'),('/plots/odom/x','series'),('/plots/odom/y','series')]:
                    if not any(e['params'].get('entity_path')==path and e['kind']==kind for e in scene['entities']):
                        missing.append(path+' requires '+kind)
            samples.append(dict(cursor=cursor, kinds={kind:sum(e['kind']==kind for e in scene['entities']) for kind in {e['kind'] for e in scene['entities']}},
                                missing=missing,diagnostics=[dict(path=e['params'].get('entity_path'),reason=e['params']['reason']) for e in scene['entities'] if e['params'].get('reason')]))
        await send(dict(type='subscribe_request',views=[]));await receive('subscription')
        await send(dict(type='time_request',timeline=timeline['name'],t=start));await receive('time', forbidden=('scene','blueprint'))
        # A following subscription reply proves the hidden request emitted no scene.
        await send(dict(type='subscribe_request',views=[]));await receive('subscription', forbidden=('scene','blueprint'))
        await send(dict(type='subscribe_request',views=[0]));await receive('subscription')
        await receive('scene')
        return dict(scope='server transport only; Unity/demo acceptance remains open',timeline=timeline,samples=samples,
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
    binary=Path(os.environ['CARGO_TARGET_DIR'])/'debug/rerun-xr-server'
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
            result.update(result='failed',error=type(error).__name__+': '+str(error))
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
