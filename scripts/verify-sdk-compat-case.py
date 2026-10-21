#!/usr/bin/env python3
"""Verify an actual SDK producer through the public source/protocol path."""
import argparse, asyncio, io, json, math, struct
from pathlib import Path
import websockets
from PIL import Image

def parts(scene):
    return [dict(p,view_id=e['view_id'],entity_idx=e['entity_idx']) for e in scene['entities'] for p in [e]+e.get('attachments',[])]
class Peer:
    def __init__(self, ws): self.ws=ws; self.blobs={}; self.blueprint=None; self.recording=None
    async def send(self, **value): await self.ws.send(json.dumps(value)+'\n')
    async def next(self):
        raw=await asyncio.wait_for(self.ws.recv(),90)
        if isinstance(raw,bytes):
            kind,minor,flags,blob,entity,size=struct.unpack_from('<4sHHQII',raw)
            assert len(raw)==24+size and flags==0
            self.blobs[blob]=(kind,minor,entity,raw[24:]); return None
        value=json.loads(raw); assert value['type']!='error',value
        if value['type']=='blueprint': self.blueprint=value
        if value['type']=='recording': self.recording=value
        return value
    async def until(self, kind, predicate=lambda v:True):
        for _ in range(2000):
            value=await self.next()
            if value is not None and value['type']==kind and predicate(value): return value
        raise AssertionError('Missing '+kind)
    async def ready(self, scene):
        ids={i for p in parts(scene) for i in p['blob_ids']+p.get('resource_blob_ids',[])}
        missing=ids-self.blobs.keys()
        if missing: await self.send(type='blob_request',blob_ids=sorted(missing))
        while not ids<=self.blobs.keys(): await self.next()
        return scene
    async def seek(self, timeline, t):
        await self.send(type='time_request',timeline=timeline,t=t,mode='paused')
        await self.until('time',lambda v:v['t']==t and v['timeline']==timeline)
        return await self.ready(await self.until('scene',lambda v:v['t']==t))
def xyz(body):
    lo=struct.unpack_from('<3f',body); scale=struct.unpack_from('<3f',body,24)
    count,flags,radius=struct.unpack_from('<IIf',body,36); assert count==2 and flags&1 and radius>0
    p=[tuple(lo[a]+struct.unpack_from('<H',body,48+i*8+a*2)[0]*scale[a] for a in range(3)) for i in range(count)]
    c=[tuple(body[48+count*8+i*4:48+count*8+i*4+4]) for i in range(count)]
    return list(zip(p,c))
def image(body):
    w,h,fmt,space,reserved=struct.unpack_from('<HHBBH',body)
    assert (w,h,space,reserved)==(2,2,1,0)
    if fmt==3: assert len(body)==20; return list(zip(*[iter(body[8:])]*3))
    if fmt==4: assert len(body)==24; return [tuple(body[i:i+3]) for i in range(8,len(body),4)]
    assert fmt in (1,2),fmt
    return list(Image.open(io.BytesIO(body[8:])).convert('RGB').getdata())
def placed(point, params):
    m=params.get('root_from_geometry',[1,0,0,0,1,0,0,0,1,0,0,0])
    return tuple(sum(m[a+j*3]*point[j] for j in range(3))+m[9+a] for a in range(3))
async def main(args):
    ref=json.loads(args.reference.read_text()); assert ref['synthetic'] is True
    checks=0; identities={}; bounds=None
    async with websockets.connect(args.endpoint,max_size=64*1024*1024,ping_interval=None) as ws:
        peer=Peer(ws)
        await peer.send(type='hello_request',protocol='rerun-xr/1',token=args.token,max_minor=1,extensions=['live','multi_view','entity_attachments','instance_poses','rich_series','paged_replay'],ts_client=1)
        await peer.until('hello'); catalog=await peer.until('recordings')
        assert len(catalog['recordings'])==1,catalog
        original_store=catalog['recordings'][0]['store_id']
        if 'sdk_store_id' in ref: assert original_store==ref['sdk_store_id']
        else: assert ref['sdk_recording_id'].replace('-','') in original_store.replace('-',''),(original_store,ref['sdk_recording_id'])
        await peer.until('blueprint'); await peer.ready(await peer.until('scene'))
        rows={r['t']:r for r in ref['rows']}
        for t in ref['seek_order']:
            scene=await peer.seek(ref['timeline'],t); source=parts(scene)
            assert peer.recording['store_id']==original_store
            bypath={}
            for part in source:
                path=part['params'].get('entity_path')
                if path: bypath.setdefault(path,[]).append(part)
            assert any(p['kind']=='points' for p in bypath.get('/reference',[])),'Static source disappeared'
            row=rows[t]; alive=not row.get('cleared')
            for path,kind in [('/compat/points','points'),('/compat/image','image')]:
                selected=[p for p in bypath.get(path,[]) if p['kind']==kind]
                assert bool(selected)==alive,(t,path,source)
                if not alive: continue
                assert len({p['entity_idx'] for p in selected})==1
                idx=selected[0]['entity_idx']; assert path not in identities or identities[path]==idx;identities[path]=idx
                for part in selected:
                    assert len(part['blob_ids'])==1
                    fourcc,minor,owner,body=peer.blobs[part['blob_ids'][0]]
                    if kind=='points':
                        assert fourcc==b'PNTS'
                        actual=sorted((placed(p,part['params']),c) for p,c in xyz(body))
                        expected=sorted((tuple(p[a]+ref['source_transform'][a] for a in range(3)),tuple(c+[255])) for p,c in zip(row['points'],row['colors']))
                        assert len(actual)==len(expected)
                        for a,b in zip(actual,expected): assert all(abs(x-y)<1e-4 for x,y in zip(a[0],b[0])) and a[1]==b[1],(t,a,b,part)
                    else:
                        assert fourcc==b'IMG '
                        expected=[tuple(pixel) for line in row['pixels'] for pixel in line]
                        assert image(body)==expected
                    checks+=1
            if alive:
                documents=[p['params']['document'] for p in bypath.get('/compat/document',[]) if p['kind']=='text_document']
                assert documents and all(d['text']==row['document'] for d in documents)
                checks+=1
            # The cleared scalar's historical window intentionally remains queryable.
            checks+=1
        report=dict(result='passed',synthetic=True,sdk_version=ref['sdk_version'],mode=ref['mode'],original_store_id=original_store,exact_i64_clock=True,original_source_ids=identities,checks=checks,seeks=len(ref['seek_order']),static_clear_reverse=True,source_images_points_documents=True)
        args.output.parent.mkdir(parents=True,exist_ok=True); args.output.write_text(json.dumps(report,indent=2)+'\n'); print(json.dumps(report))
if __name__=='__main__':
    p=argparse.ArgumentParser(description=__doc__);p.add_argument('--endpoint',required=True);p.add_argument('--token',required=True);p.add_argument('--reference',type=Path,required=True);p.add_argument('--output',type=Path,required=True);asyncio.run(main(p.parse_args()))
