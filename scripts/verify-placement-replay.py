#!/usr/bin/env python3
"""Genuine-source retained-placement public-wire proof; GPU acceptance is separate.
Reference comes from inspect-placement-recording, which compares original pinned re_tf.
"""
import argparse, asyncio, hashlib, json, os
from pathlib import Path
import websockets

def parts(scene):
    for entity in scene['entities']:
        yield entity
        for part in entity.get('attachments',[]):
            yield dict(part, entity_idx=entity['entity_idx'], view_id=entity['view_id'])

def root(part):
    p=part.get('params',{})
    if p.get('root_from_geometry') is not None: return p['root_from_geometry']
    draws=p.get('mesh_draws',[])
    return draws[0].get('source_root_from_geometry') if draws else None

async def main(a):
    reference=json.loads(a.reference.read_text())
    digest_hash=hashlib.sha256()
    with a.recording.open('rb') as source:
        for block in iter(lambda:source.read(1024*1024),b''):digest_hash.update(block)
    digest=digest_hash.hexdigest()
    if digest!=a.sha256: raise RuntimeError('Authentic source checksum differs')
    report={'authentic':True,'recording':str(a.recording),'recording_sha256':digest,'reference':str(a.reference),'gpu_verified':False,'hardware_verified':False,'cases':[]}
    identities={}
    startup=True
    async with websockets.connect(a.endpoint,max_size=64*1024*1024,open_timeout=15) as ws:
        async def send(value): await ws.send(json.dumps(value,separators=(',',':'))+'\n')
        async def until(kind,serial=None,t=None):
            for _ in range(2048):
                frame=await asyncio.wait_for(ws.recv(),180 if startup else 45)
                if isinstance(frame,bytes): continue
                value=json.loads(frame)
                if value['type']=='error': raise RuntimeError(value)
                if value['type']==kind and (serial is None or value.get('request_id')==serial) and (t is None or value.get('t')==t):return value
            raise RuntimeError('Bounded receive limit exhausted')
        await send({'type':'hello_request','protocol':'rerun-xr/1','token':a.token,'max_minor':1,'ts_client':1,'extensions':['paged_replay','retained_placements','selection','instance_poses','entity_attachments','multi_view','typed_depth','capsule_dimensions']})
        hello=await until('hello')
        if 'retained_placements' not in hello['extensions']:raise RuntimeError('Placement extension not negotiated')
        recording=await until('recording')
        if recording['store_id']!=reference['store_id']:raise RuntimeError('Wrong authentic recording')
        await until('scene')
        startup=False
        await send({'type':'budget_request','rates':{'transforms':3,'points':1,'meshes':1,'images':1,'depth':1}})
        await until('scene')
        serial=100
        for sample in reference['samples']:
            t=sample['cursor'];await send({'type':'time_request','timeline':reference['timeline'],'t':t,'mode':'paused'});scene=await until('scene',t=t)
            a.output.parent.mkdir(parents=True,exist_ok=True);(a.output.parent/('wire-scene-'+str(t)+'.json')).write_text(json.dumps(scene))
            candidates=[]
            for part in parts(scene):
                # A frustum is deliberately in camera RDF, not the source's
                # image-plane frame returned by the general transform forest.
                if part.get('params',{}).get('role')=='pinhole_frustum':continue
                path=part.get('params',{}).get('entity_path')
                expected=next((p.get('root_from_geometry') for p in sample['reduced_placements'] if p['path']==path),None)
                matrix=root(part)
                if expected is None or matrix is None or part['kind']=='unsupported':continue
                if len(matrix)!=12 or max(abs(x-y) for x,y in zip(matrix,expected))>1e-5:raise RuntimeError(f'Actual source placement mismatch {path}')
                sources=part['params'].get('transform_sources',[])
                if not sources:continue
                candidates.append(part)
            dynamic=[part for part in candidates if any(p['path']==part['params']['entity_path'] and p.get('root_from_geometry')!=q.get('root_from_geometry') for p,q in zip(sample['full_placements'],sample['reduced_placements']))]
            if not dynamic:raise RuntimeError('No genuine moving source was verified; static identity is insufficient')
            part=dynamic[0];path=part['params']['entity_path'];key=(part['view_id'],path,part['kind']);ids=tuple(part['blob_ids'])
            if key in identities and identities[key]!=ids:raise RuntimeError('Slower immutable source geometry changed during held transform interval')
            identities[key]=ids
            owner=next((source for source in part['params']['transform_sources'] if not source['static_data'] and source['source_hz']>3),None)
            if owner is None:raise RuntimeError('No independently capped direct transform owner')
            serial+=1;await send({'type':'select_request','request_id':serial,'view_id':part['view_id'],'entity_idx':owner['entity_idx'],'entity_path':owner['path'],'sample_time':t,'rate_class':'transforms','hit':None})
            selected=await until('selection',serial)
            if selected['t']!=t or selected['component_query_time']!=owner['sample_time']:raise RuntimeError('Inspection substituted current cursor for delivered source query')
            serial+=1;await send({'type':'rate_request','request_id':serial,'entity_idx':owner['entity_idx'],'rate_class':'transforms','hz':1});ack=await until('rate',serial);await until('scene')
            if ack['entity_idx']!=owner['entity_idx'] or ack['effective_hz']!=1:raise RuntimeError('Owner rate ACK differs')
            serial+=1;await send({'type':'rate_request','request_id':serial,'entity_idx':owner['entity_idx'],'rate_class':'transforms','hz':None});await until('rate',serial);await until('scene')
            report['cases'].append({'cursor':t,'path':path,'kind':part['kind'],'verified_placements':len(candidates),'direct_source':owner['path'],'source_query_time':owner['sample_time'],'blob_ids':list(ids)})
    report['result']='passed';a.output.parent.mkdir(parents=True,exist_ok=True);a.output.write_text(json.dumps(report,indent=2)+'\n');print(json.dumps({'result':'passed','cases':len(report['cases']),'gpu_verified':False}))

if __name__=='__main__':
    p=argparse.ArgumentParser();p.add_argument('--endpoint',required=True);p.add_argument('--token',default=os.getenv('RERUN_XR_TOKEN'));p.add_argument('--recording',type=Path,required=True);p.add_argument('--sha256',required=True);p.add_argument('--reference',type=Path,required=True);p.add_argument('--output',type=Path,required=True);asyncio.run(main(p.parse_args()))
