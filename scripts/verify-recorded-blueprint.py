#!/usr/bin/env python3
"""Actual public-wire acceptance of the SDK-authored recorded layout fixture.
This fixture is synthetic regression evidence; it is never robot-recording evidence.
"""
import argparse, asyncio, json, os, secrets, struct, subprocess, time
from pathlib import Path

async def verify(endpoint, token):
    import websockets
    async with websockets.connect(endpoint,max_size=64*1024*1024+24) as ws:
        async def send(value): await ws.send(json.dumps(value)+'\n')
        async def receive(kind):
            for _ in range(200):
                raw=await asyncio.wait_for(ws.recv(),30)
                if isinstance(raw,bytes):continue
                value=json.loads(raw)
                if value['type']=='error':raise AssertionError(value)
                if value['type']==kind:return value
            raise AssertionError('Missing '+kind)
        def parts(scene):
            for entity in scene['entities']:
                yield entity
                for part in entity.get('attachments',[]):yield dict(entity,**part)
        await send(dict(type='hello_request',protocol='rerun-xr/1',max_minor=1,token=token,ts_client=time.time(),extensions=['multi_view','entity_attachments','typed_depth','instance_poses','recorded_blueprint','rich_series','metadata_chunks']))
        hello=await receive('hello');assert 'recorded_blueprint' in hello['extensions']
        await receive('recording');blueprint=await receive('blueprint');await receive('scene')
        assert blueprint['source']=='recording'
        ids={view['name']:view['view_id'] for view in blueprint['views']}
        world,rotated,camera=map(ids.get,['World view','Rotated view','Camera'])
        tabs=next(container['container_id'] for container in blueprint['containers'] if container['kind']=='Tabs')
        scenes={};proof=[]
        for cursor in [15,6,15]:
            await send(dict(type='time_request',timeline='frame',t=cursor,mode='paused'))
            scene=await receive('scene');items=list(parts(scene))
            a=next(e for e in items if e['view_id']==world and e['kind']=='points' and e['params']['entity_path']=='/world/shared')
            b=next(e for e in items if e['view_id']==rotated and e['kind']=='points' and e['params']['entity_path']=='/world/shared')
            assert a['entity_idx']==b['entity_idx'] and set(b['blob_ids'])<=set(a['blob_ids'])
            assert a['params']['view_from_root']!=b['params']['view_from_root']
            assert any(s['sample_time']<cursor for s in a['params']['history_samples'])
            depth=next(e for e in items if e['view_id']==world and e['kind']=='depth')
            samples=depth['params']['depth_samples'];assert len(samples)>=2
            wanted=set(depth['blob_ids'])|{s['projection']['color_blob_id'] for s in samples}
            await send(dict(type='blob_request',blob_ids=sorted(wanted)))
            frames={}
            while len(frames)<len(wanted):
                raw=await asyncio.wait_for(ws.recv(),30)
                if isinstance(raw,str):
                    value=json.loads(raw)
                    if value['type']=='error':raise AssertionError(value)
                    continue
                fourcc,minor,flags,blob,entity,size=struct.unpack_from('<4sHHQII',raw)
                assert len(raw)==24+size and minor in (0,1)
                frames[blob]=raw
            for sample in samples:
                raw=frames[sample['blob_id']];assert raw[:4]==b'DPTH'
                w,h,fmt,dtype,flags,meter=struct.unpack_from('<HHBBHd',raw,24)
                assert (w,h,fmt,dtype,meter)==(2,2,2,8,1000.)
                assert struct.unpack_from('<4H',raw,40)==(1000+10*sample['sample_time'],2000,3000,4000)
                assert sample['projection']['color_sample_time']==sample['sample_time']
            identity=sorted((e['view_id'],e['entity_idx'],e['kind'],tuple(e.get('blob_ids',[]))) for e in items)
            if cursor in scenes:assert scenes[cursor]==identity
            scenes[cursor]=identity
            proof.append(dict(cursor=cursor,point_samples=len(a['params']['history_samples']),depth_samples=len(samples),shared_entity=a['entity_idx']))
        visible=[view['view_id'] for view in blueprint['views'] if view.get('subscribed',view['visible'])]
        plot=ids['Speed'];logs=ids['Recorded logs'];docs=ids['Source documents'];future=ids['Later map']
        for index,replacement,expected in [(1,logs,'text_log'),(3,docs,'text_document'),(2,future,'view_card')]:
            selected=[id for id in visible if id not in [plot,logs,docs,future]]+[replacement]
            await send(dict(type='subscribe_request',views=selected,active_tabs={str(tabs):index}))
            update=await receive('blueprint');scene=await receive('scene');items=list(parts(scene))
            assert any(e['view_id']==replacement and e['kind']==expected for e in items)
            assert all(e['kind']!='series' for e in items)
            assert next(v for v in update['views'] if v['view_id']==plot)['visible']
        await send(dict(type='subscribe_request',views=[world,camera,future],active_tabs={str(tabs):2},visibility={str(rotated):False}))
        await receive('blueprint');hidden=await receive('scene')
        assert all(e['view_id']!=rotated for e in parts(hidden))
        return dict(passed=True,synthetic_fixture=True,authentic_robot_evidence=False,states=proof,layout_views=len(ids),hidden_view=True,tabs=True)

def main():
    p=argparse.ArgumentParser();p.add_argument('--server',required=True);p.add_argument('--fixture',required=True);p.add_argument('--out',required=True);p.add_argument('--port',type=int,default=8894);a=p.parse_args()
    token=secrets.token_hex(24);out=Path(a.out);out.parent.mkdir(parents=True,exist_ok=True)
    with out.with_suffix('.server.log').open('w') as log:
        process=subprocess.Popen([a.server,'--file',a.fixture,'--bind',f'127.0.0.1:{a.port}'],env=dict(os.environ,RERUN_XR_TOKEN=token),stdout=log,stderr=log)
        try:
            import socket
            for _ in range(1800):
                if process.poll() is not None:raise RuntimeError('Server failed; see '+str(out.with_suffix('.server.log')))
                try:
                    with socket.create_connection(('127.0.0.1',a.port),.1):break
                except OSError:time.sleep(.1)
            else:raise RuntimeError("Server startup exceeded180seconds")
            result=asyncio.run(verify(f'ws://127.0.0.1:{a.port}/ws',token));out.write_text(json.dumps(result,indent=2)+'\n');print(json.dumps(result))
        finally:
            process.terminate()
            try:process.wait(10)
            except subprocess.TimeoutExpired:process.kill();process.wait()
if __name__=='__main__':main()
