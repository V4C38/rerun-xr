#!/usr/bin/env python3
"""Authentic MRI Tensor source/transport oracle. Requires external numpy+websockets15.
Prepared SDK f16 samples retain original NIfTI provenance/precision; no synthetic acceptance.
"""
import argparse,asyncio,hashlib,json,os,struct
from pathlib import Path

def parts(scene):
 for entity in scene['entities']:
  yield entity
  for part in entity.get('attachments',[]):yield dict(entity,**part)

def selected(source,selection):
 import numpy as np
 width=selection.get('width');height=selection.get('height');w=None if width is None else width['dimension'];h=None if height is None else height['dimension'];indices={int(k):v for k,v in selection['indices'].items()}
 # Independent NumPy indexing/transpose; production uses checked row-major strides.
 data=source[tuple(indices.get(d,slice(None)) for d in range(source.ndim))]
 remaining=[d for d in range(source.ndim) if d not in indices]
 if w is not None and h is not None:data=np.transpose(data,[remaining.index(h),remaining.index(w)])
 elif w is None:data=data.reshape(-1,1)
 else:data=data.reshape(1,-1)
 if width and width['invert']:data=np.flip(data,axis=1)
 if height and height['invert']:data=np.flip(data,axis=0)
 return data.astype('<f4')

async def verify(args):
 import numpy as np,websockets
 manifest=json.loads(args.manifest.read_text());assert manifest['authentic'] and not manifest['synthetic'];entries={e['path']:e for e in manifest['entries']};cache={};samples=[];seeks={};blueprint_messages=0
 async with websockets.connect(args.url,max_size=70*1024*1024)as ws:
  async def send(value):await ws.send(json.dumps(value)+'\n')
  async def until(predicate):
   nonlocal blueprint_messages
   while True:
    value=await asyncio.wait_for(ws.recv(),90)
    if isinstance(value,bytes):
     fourcc,minor,flags,blob,entity,n=struct.unpack_from('<4sHHQII',value);assert len(value)==24+n and flags==0;cache[blob]=value;continue
    value=json.loads(value)
    if value['type']=='error':raise AssertionError(value)
    if value['type']=='blueprint':blueprint_messages+=1
    if predicate(value):return value
  await send(dict(type='hello_request',protocol='rerun-xr/1',token=args.token,max_minor=1,ts_client=0.,extensions=['multi_view','recorded_blueprint','tensor_slices','entity_attachments','metadata_chunks']))
  hello=await until(lambda v:v['type']=='hello');assert 'tensor_slices'in hello['extensions'];blueprint=await until(lambda v:v['type']=='blueprint');initial=await until(lambda v:v['type']=='scene')
  assert blueprint['source']=='recording' and len(blueprint['views'])==4
  views={v['name']:v['view_id'] for v in blueprint['views']};assert all(v.get('reason')is None for v in blueprint['views'])
  async def capture(scene,label):
   tensors=[e for e in parts(scene)if e['kind']=='tensor_panel'];assert len(tensors)==4,(label,[(e['kind'],e['params'].get('reason'))for e in parts(scene)])
   missing=list(set(e['blob_ids'][0]for e in tensors)-set(cache))
   assert not missing,'Caller must drain scalar resources before source verification'
   records=[]
   for entity in tensors:
    p=entity['params'];entry=entries[p['entity_path']];frame=entry['frames'][0]if p['static_data']else next(f for f in entry['frames']if f['time_ns']==p['source_sample_time']);file=args.manifest.parent/frame['file'];assert hashlib.sha256(file.read_bytes()).hexdigest()==frame['sha256'];source=np.fromfile(file,dtype='<f2').reshape(entry['tensor_dimensions']);expected=selected(source,p['selection']);blob=entity['blob_ids'][0];raw=cache[blob]
    assert raw[:4]==b'IMG 'and struct.unpack_from('<H',raw,4)[0]==1;w,h,fmt,color,reserved=struct.unpack_from('<HHBBH',raw,24);assert(w,h,fmt,color,reserved)==(expected.shape[1],expected.shape[0],5,0,0);assert raw[32:]==expected.tobytes(),(label,p['entity_path'])
    records.append(dict(view_id=entity['view_id'],entity_idx=entity['entity_idx'],path=p['entity_path'],blob_id=blob,file=str(file),dimensions=entry['tensor_dimensions'],selection=p['selection'],scalar_sha256=hashlib.sha256(expected.tobytes()).hexdigest(),width=w,height=h,value_range=p['value_range'],gamma=p['gamma'],colormap=p['colormap'],filter=p['filter'],source_sample_time=p['source_sample_time']))
   samples.append(dict(label=label,cursor=scene['t'],tensors=records));return tensors
  # Read binary resources without requiring an intervening text control message.
  async def drain_resources(scene):
   missing=set(e['blob_ids'][0]for e in parts(scene)if e['kind']=='tensor_panel')-set(cache)
   if missing:await send(dict(type='blob_request',blob_ids=sorted(missing)))
   while missing-set(cache):
    raw=await asyncio.wait_for(ws.recv(),90)
    if isinstance(raw,bytes):cache[struct.unpack_from('<Q',raw,8)[0]]=raw
    else:
     value=json.loads(raw)
     if value['type']=='error':raise AssertionError(value)
  for i in [0,15,4,8,4,1,0]:
   cursor=entries['/mri/bold']['frames'][i]['time_ns'];await send(dict(type='time_request',timeline='capture',t=cursor,mode='paused'));scene=await until(lambda v:v['type']=='scene'and v['t']==cursor);await drain_resources(scene);tensors=await capture(scene,'seek-'+str(i));identity=sorted((e['view_id'],e['entity_idx'],e['blob_ids'][0])for e in tensors)
   if i in seeks:assert seeks[i]==identity
   seeks[i]=identity
  # Original three views share one T1 source identity but keep independent selections/styles.
  t1=[e for e in tensors if e['params']['entity_path']=='/mri/t1'];assert len(set(e['entity_idx']for e in t1))==1 and len(set(e['blob_ids'][0]for e in t1))==3
  view=views['T1 axial'];target=next(e for e in tensors if e['view_id']==view);p=target['params'];selection=json.loads(json.dumps(p['selection']));selection.pop('source_width');selection.pop('source_height');dimension=next(iter(selection['indices']));selection['indices'][dimension]=selection['indices'][dimension]//2
  controls=dict(selection=selection,colormap='Turbo',gamma=.75,filter='Bicubic',value_range=p['value_range']);await send(dict(type='tensor_slice_request',view_id=view,entity_idx=target['entity_idx'],controls=controls));scene=await until(lambda v:v['type']=='scene');await drain_resources(scene);await capture(scene,'slice-and-style');changed=next(e for e in parts(scene)if e['view_id']==view);assert changed['blob_ids']!=target['blob_ids']and changed['params']['gamma']==.75
  controls['selection']['indices'][dimension]=999999;await send(dict(type='tensor_slice_request',view_id=view,entity_idx=target['entity_idx'],controls=controls))
  error=await until(lambda v:v['type']=='error') if False else json.loads(await asyncio.wait_for(ws.recv(),90));assert error['type']=='error'and error['code']=='request_failed'
  await send(dict(type='time_request',timeline='capture',t=0,mode='paused'));scene=await until(lambda v:v['type']=='scene');await drain_resources(scene);await capture(scene,'rejected-control-retained');assert next(e for e in parts(scene)if e['view_id']==view)['blob_ids']==changed['blob_ids']
  blueprint_before=blueprint_messages
  await send(dict(type='time_request',timeline='capture',t=0,mode='playing',speed=1))
  playback=set()
  while True:
   scene=await until(lambda v:v['type']=='scene')
   for entity in parts(scene):
    if entity['kind']=='tensor_panel'and entity['params']['entity_path']=='/mri/bold':playback.add(entity['params']['source_sample_time'])
   if scene['t']>=10_000_000_000:break
  assert len(playback)>=5,sorted(playback)
  playback_blueprints=blueprint_messages-blueprint_before
  assert playback_blueprints<=2,playback_blueprints
  await send(dict(type='time_request',timeline='capture',t=0,mode='paused'));await until(lambda v:v['type']=='scene'and v['t']==0)
 output=dict(result='passed',authentic=True,synthetic=False,hardware_verified=False,manifest=str(args.manifest),manifest_sha256=hashlib.sha256(args.manifest.read_bytes()).hexdigest(),samples=samples,recorded_views=views,source_scalar_gpu_f32_exact=True,three_orthogonal_views=True,repeated_reverse=True,transactional_controls=True,playback_bold_source_epochs=len(playback),playback_blueprint_messages=playback_blueprints)
 args.output.parent.mkdir(parents=True,exist_ok=True);args.output.write_text(json.dumps(output,indent=2)+'\n');print('AUTHENTIC_TENSOR_TRANSPORT_PASS',len(samples),'states')
if __name__=='__main__':
 p=argparse.ArgumentParser();p.add_argument('--url',default=os.environ.get('RERUN_XR_URL'));p.add_argument('--token',default=os.environ.get('RERUN_XR_TOKEN'));p.add_argument('--manifest',type=Path,required=True);p.add_argument('--output',type=Path,required=True);asyncio.run(verify(p.parse_args()))
