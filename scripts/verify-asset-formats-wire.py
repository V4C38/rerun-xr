#!/usr/bin/env python3
"""Original licensed upstream asset bytes; replay clocks/RowIds/placements are derived.
Connect to an ordinary --file assets.rrd host. No remote publication or renderer inference.
"""
import argparse,asyncio,hashlib,json,math,struct,time
from pathlib import Path
IDENTITY=[1,0,0,0,1,0,0,0,1,0,0,0]
def compose(a,b):
    return [sum(a[k*3+r]*b[c*3+k] for k in range(3)) for c in range(3) for r in range(3)]+[a[9+r]+sum(a[k*3+r]*b[9+k] for k in range(3)) for r in range(3)]
def transform(a,p):return [a[9+r]+sum(a[k*3+r]*p[k] for k in range(3)) for r in range(3)]
def close(a,b):return len(a)==len(b) and all(abs(x-y)<2e-5 for x,y in zip(a,b))
def match(actual,expected):
    assert len(actual)==len(expected),(len(actual),len(expected))
    for p in expected:
        index=next((i for i,x in enumerate(actual) if close(x,p)),None);assert index is not None,('missing original source point',p);actual.pop(index)
def mesh(frame):
    four,minor,flags,blob,entity,size=struct.unpack_from('<4sHHQII',frame);assert four==b'MESH' and minor==1 and flags==0 and len(frame)==size+24
    n,ni=struct.unpack_from('<II',frame,24);at=32
    positions=[struct.unpack_from('<fff',frame,at+i*12) for i in range(n)];at+=n*12
    colors=[list(frame[at+i*4:at+i*4+4]) for i in range(n)];at+=n*4
    indices=struct.unpack_from('<'+'I'*ni,frame,at);at+=ni*4
    optional,texture=struct.unpack_from('<IQ',frame,at);factor=list(frame[at+12:at+16]);assert not texture;at+=20
    uv=[struct.unpack_from('<ff',frame,at+i*8) for i in range(n)] if optional&1 else [];at+=len(uv)*8
    normals=[struct.unpack_from('<fff',frame,at+i*12) for i in range(n)] if optional&2 else [];at+=len(normals)*12
    assert at==len(frame)
    return dict(positions=positions,colors=colors,indices=indices,factor=factor,uv=uv,normals=normals)
def poses(frame):
    count,tag=struct.unpack_from('<II',frame,24);assert count&0x80000000 and tag==1
    return [list(struct.unpack_from('<12f',frame,32+i*48)) for i in range(count&0x7fffffff)] or [IDENTITY]
def parts(scene):
    for entity in scene['entities']:
        yield entity
        for part in entity.get('attachments',[]):yield dict(entity,**part)
async def probe(a):
    import websockets
    oracle=json.loads(Path(a.reference).read_text());seen={};samples=[];source_ids={};local_checks=0
    async with websockets.connect(a.endpoint,max_size=64*1024*1024+24,open_timeout=30) as ws:
        async def send(value):
            print('SEND',value['type'],value.get('t',value.get('views','')),flush=True);await ws.send(json.dumps(value)+"\n")
        async def recv(kind,predicate=lambda _:True):
            while True:
                msg=await asyncio.wait_for(ws.recv(),120)
                if isinstance(msg,bytes):continue
                obj=json.loads(msg)
                print('RECV',obj['type'],obj.get('t',obj.get('views','')),flush=True)
                if obj['type'] in ('error','request_failed'):raise AssertionError(obj)
                if obj['type']==kind and predicate(obj):return obj
        await send(dict(type='hello_request',protocol='rerun-xr/1',max_minor=1,token=a.token,extensions=['entity_attachments','multi_view','instance_poses','capsule_dimensions'],ts_client=time.time()))
        await recv('hello');recording=await recv('recording');await recv('scene')
        assert any(t['name']=='asset_time' for t in recording['timelines'])
        async def seek(frame):
            target=oracle['frames'][frame]['t'];await send(dict(type='time_request',timeline='asset_time',t=target,mode='paused'))
            fact=await recv('time',lambda f:f['t']==target);assert fact['t']==target
            return await recv('scene',lambda s:s.get('t',target)==target)
        for frame in [0,1,2,3,4,2,0,3,1,0]:
            scene=await seek(frame);entities=[e for e in parts(scene) if e['kind']=='mesh' and e['params'].get('entity_path','').startswith('/assets/')]
            ids=set(i for e in entities for i in e['blob_ids']+e.get('resource_blob_ids',[]));frames={}
            if ids:
                await send(dict(type='blob_request',blob_ids=sorted(ids)))
                while set(frames)!=ids:
                    msg=await asyncio.wait_for(ws.recv(),120)
                    if isinstance(msg,bytes):frames[struct.unpack_from('<Q',msg,8)[0]]=msg
                    else:
                        value=json.loads(msg);assert value['type']!='error',value
            expected=oracle['frames'][frame]['entities'];assert len(entities)==len(expected),(frame,entities)
            for original in expected:
                path=original['path'];entity=next(e for e in entities if e['params']['entity_path']==path);source_ids.setdefault(path,entity['entity_idx']);assert source_ids[path]==entity['entity_idx'];actual=[]
                for draw in entity['params']['mesh_draws']:
                    tile=mesh(frames[draw['blob_id']]);candidates=oracle['sources'][path]['meshes'];source=next(m for m in candidates if m['factor']==tile['factor'] and len(m['positions'])==len(tile['positions']))
                    for name in ('positions','normals','uv'):
                        assert len(tile[name])==len(source[name]),(path,name)
                        assert all(close(x,y) for x,y in zip(tile[name],source[name])),(path,name)
                    assert tile['colors']==source['colors'] and list(tile['indices'])==source['indices'];local_checks+=len(tile['positions'])
                    affines=[draw['root_from_mesh']]
                    if 'pose_blob_id' in draw:affines=[compose(compose(draw['root_from_geometry'],p),draw['geometry_from_mesh']) for p in poses(frames[draw['pose_blob_id']])]
                    for affine in affines:actual.extend(transform(affine,tile['positions'][i]) for i in tile['indices'])
                match(actual,[p for t in original['triangles'] for p in t['points']])
            signature=sorted(ids)
            if frame in seen:assert signature==seen[frame],('unstable reverse/repeat identities',frame)
            seen[frame]=signature;samples.append(dict(frame=frame,t=oracle['frames'][frame]['t'],source_entities=len(entities),blob_ids=signature))
        # Retire original view membership then restore, demanding full source delivery.
        await send(dict(type='subscribe_request',views=[],active_tabs={},visibility={}))
        hidden=await recv('subscription');assert hidden['views']==[]
        await send(dict(type='subscribe_request',views=[0],active_tabs={},visibility={'0':True}))
        await recv('subscription',lambda f:f['views']==[0]);restored=await recv('scene');assert {e['params'].get('entity_path') for e in parts(restored) if e['kind']=='mesh'}==set(source_ids)
    return dict(result='passed',source_local_vertex_checks=local_checks,samples=samples,reverse_repeat_identity=True,clear=True,hide_reopen=True,original_assets=True,derived_clocks_rowids_placements=True,physical_recording=False,hardware_verified=False,reference_sha256=hashlib.sha256(Path(a.reference).read_bytes()).hexdigest())
def main():
    p=argparse.ArgumentParser();p.add_argument('--endpoint',required=True);p.add_argument('--token',required=True);p.add_argument('--reference',required=True);p.add_argument('--output',required=True);a=p.parse_args()
    try:result=asyncio.run(probe(a))
    except Exception as error:
        Path(a.output).write_text(json.dumps(dict(result='failed',error=repr(error)),indent=2));raise
    Path(a.output).write_text(json.dumps(result,indent=2)+'\n')
if __name__=='__main__':main()
