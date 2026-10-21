#!/usr/bin/env python3
"""Actual public WS source-selection/rate control proof. GPU hits are separately
verified by PickReplayVerification; this script never calls a fabricated hit real.
Pass an independently documented original RRD hash and expected recording ID.
"""
import argparse, asyncio, hashlib, json, os
from pathlib import Path
import websockets

async def main(a):
    imported=a.store_id=="importer-generated"
    if imported and a.recording.suffix.lower()!=".mcap": raise RuntimeError("Importer-generated identity is valid only for original MCAP inputs")
    digest=hashlib.sha256()
    with a.recording.open('rb') as stream:
        while block:=stream.read(4*1024*1024): digest.update(block)
    if digest.hexdigest()!=a.sha256: raise RuntimeError('Original recording checksum differs from supplied provenance')
    report={'result':'running','authentic':True,'recording':str(a.recording.resolve()),'recording_sha256':a.sha256,'store_id':a.store_id,'origin':a.origin,'license':a.license,'gpu_hit_verified':False,'cases':[]}
    async with websockets.connect(a.endpoint,max_size=64*1024*1024,open_timeout=10) as ws:
        async def send(value): await ws.send(json.dumps(value,separators=(',',':'))+'\n')
        async def read(timeout):
            value=await asyncio.wait_for(ws.recv(),timeout)
            if isinstance(value,bytes): return {'type':'binary','bytes':len(value)}
            return json.loads(value)
        async def until(kind,request=None):
            deadline=asyncio.get_running_loop().time()+(180 if kind=='recording' else 60)
            for _ in range(512):
                remaining=deadline-asyncio.get_running_loop().time()
                if remaining<=0: raise TimeoutError('Missing '+kind)
                value=await read(min(60,remaining))
                if value['type']=='error': raise RuntimeError(value)
                if value['type']==kind and (request is None or value.get('request_id')==request): return value
            raise RuntimeError('Bounded receive limit exhausted')
        await send({'type':'hello_request','protocol':'rerun-xr/1','token':a.token,'max_minor':1,'ts_client':1,'extensions':['paged_replay','selection','entity_attachments','multi_view','typed_depth','instance_poses','capsule_dimensions','recorded_blueprint']})
        hello=await until('hello')
        if 'selection' not in hello['extensions']: raise RuntimeError('Selection not negotiated')
        recording=await until('recording')
        if not imported and recording['store_id']!=a.store_id: raise RuntimeError('Endpoint serves a different recording')
        report['store_id']=recording['store_id']
        report['identity_kind']='SDK-generated import session; original MCAP has no Rerun store ID' if imported else 'Original recorded Rerun store ID'
        if imported: report['identity_scope']='Owned acceptance server fixed to the independently checksummed original MCAP; not a cross-import source UUID'
        scene=await until('scene');timeline=a.timeline or scene['timeline'];report['timeline']=timeline;bounds=next(t['range'] for t in recording['timelines'] if t['name']==timeline)
        serial=0
        def parts(scene):
            for entity in scene['entities']:
                yield entity
                for part in entity.get('attachments',[]): yield dict(part,entity_idx=entity['entity_idx'],view_id=entity['view_id'])
        cursors=[bounds[0],bounds[0]+(bounds[1]-bounds[0])//2,bounds[1],bounds[0],bounds[0]]
        if a.cursor is not None: cursors=[a.cursor,min(bounds[1],a.cursor+1000000000),a.cursor,a.cursor]
        for t in cursors:
            await send({'type':'time_request','timeline':timeline,'t':t});scene=await until('scene')
            candidates=[p for p in parts(scene) if p['kind']==a.kind and p.get('params',{}).get('entity_path') and (not a.path_prefix or p['params']['entity_path'].replace('\\','').startswith(a.path_prefix))]
            if not candidates: continue
            entity=candidates[0];serial+=1
            await send({'type':'select_request','request_id':serial,'view_id':entity['view_id'],'entity_idx':entity['entity_idx'],'entity_path':entity['params']['entity_path'],'sample_time':t,'hit':None})
            # Inspection is an out-of-band source query; it need not replace the
            # committed scene or disturb its video/presentation epoch.
            selected=await until('selection',serial)
            if len(selected['components'])>64 or len(json.dumps(selected['components'],separators=(',',':')).encode())>65536: raise RuntimeError('Component bounds violated')
            for row in selected['components']:
                if len(json.dumps(row,separators=(',',':')).encode())>8192: raise RuntimeError('Component row bounds violated')
                if row.get('source_instances',0)>1 and row.get('instance_index') is not None: raise RuntimeError('Delivered geometry was misrepresented as original source instance')
            case={'t':t,'entity_path':selected['entity_path'],'view_id':selected['view_id'],'components':len(selected['components']),'component_digest':hashlib.sha256(json.dumps(selected['components'],sort_keys=True).encode()).hexdigest(),'kind':a.kind}
            if selected.get('rate'):
                serial+=1;cls=selected['rate']['rate_class'];await send({'type':'rate_request','request_id':serial,'entity_idx':entity['entity_idx'],'rate_class':cls,'hz':1})
                ack=await until('rate',serial);scene=await until('scene')
                if ack['hz']!=1 or ack['effective_hz']!=1: raise RuntimeError('Entity rate acknowledgement differs')
                serial+=1;await send({'type':'rate_request','request_id':serial,'entity_idx':entity['entity_idx'],'rate_class':cls,'hz':None});await until('rate',serial);scene=await until('scene');case['rate_transaction']=True
            report['cases'].append(case)
        if not report['cases']: raise RuntimeError('No requested actual source representation')
        repeated=[c for c in report['cases'] if c['t']==bounds[0]]
        if len(repeated)>=2 and len({c['component_digest'] for c in repeated})!=1: raise RuntimeError('Repeated/reverse source inspection changed immutable values')
        report['result']='passed';a.output.parent.mkdir(parents=True,exist_ok=True);a.output.write_text(json.dumps(report,indent=2)+'\n')
        print(json.dumps({'result':'passed','cases':len(report['cases']),'recording_sha256':a.sha256,'gpu_hit_verified':False}))

if __name__=='__main__':
    p=argparse.ArgumentParser();p.add_argument('--endpoint',required=True);p.add_argument('--token',default=os.getenv('RERUN_XR_TOKEN'),required=not bool(os.getenv('RERUN_XR_TOKEN')));p.add_argument('--recording',type=Path,required=True);p.add_argument('--sha256',required=True);p.add_argument('--store-id',required=True);p.add_argument('--origin',required=True);p.add_argument('--license',required=True);p.add_argument('--path-prefix');p.add_argument('--cursor',type=int);p.add_argument('--timeline');p.add_argument('--kind',choices=['points','depth','lines','mesh','voxel_grid','graph'],required=True);p.add_argument('--output',type=Path,required=True);asyncio.run(main(p.parse_args()))
