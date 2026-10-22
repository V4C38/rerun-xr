#!/usr/bin/env python3
"""Compare original-file canonical resources across negotiated transport profiles.
Decoding uses original libzstd C ABI, independent of Rust writer and managed reader.
"""
import argparse,asyncio,ctypes,ctypes.util,hashlib,json,struct,time
from pathlib import Path
class NativeZstd:
 def __init__(self):
  path=ctypes.util.find_library('zstd');assert path,'Original libzstd unavailable';self.library=path;self.z=ctypes.CDLL(path)
  self.z.ZSTD_getFrameContentSize.argtypes=[ctypes.c_void_p,ctypes.c_size_t];self.z.ZSTD_getFrameContentSize.restype=ctypes.c_ulonglong
  self.z.ZSTD_decompress.argtypes=[ctypes.c_void_p,ctypes.c_size_t,ctypes.c_void_p,ctypes.c_size_t];self.z.ZSTD_decompress.restype=ctypes.c_size_t
  self.z.ZSTD_isError.argtypes=[ctypes.c_size_t];self.z.ZSTD_isError.restype=ctypes.c_uint
 def decode(self,body):
  src=ctypes.create_string_buffer(body);count=self.z.ZSTD_getFrameContentSize(src,len(body));assert count<=64*1024*1024,'Decoded size exceeds protocol bound'
  output=ctypes.create_string_buffer(count);actual=self.z.ZSTD_decompress(output,count,src,len(body));assert not self.z.ZSTD_isError(actual)and actual==count,'Independent C decoder rejected source frame';return output.raw
class Peer:
 def __init__(self,socket,codec,compressed,network):self.socket=socket;self.codec=codec;self.compressed=compressed;self.network=network;self.pending={};self.frames=0;self.wire_bytes=0;self.canonical_bytes=0;self.segments=0;self.minors=set()
 async def send(self,value):await self.socket.send(json.dumps(value)+'\n')
 async def read(self):
  while True:
   message=await asyncio.wait_for(self.socket.recv(),120)
   if isinstance(message,str):
    value=json.loads(message);assert value['type']not in('error','request_failed'),value;return value
   if message[:4]==b'NSEG':
    assert self.network and len(message)<=16384
    _,minor,flags,identity,kind,size=struct.unpack_from('<4sHHQII',message);assert minor==1 and flags==0 and kind in(0,1)and size+24==len(message)
    total,offset=struct.unpack_from('<II',message,24);assert total<=64*1024*1024+24
    old=self.pending.get(kind)
    if old is None:assert offset==0;old=(identity,total,bytearray());self.pending[kind]=old
    assert old[0]==identity and old[1]==total and len(old[2])==offset and offset+len(message)-32<=total
    old[2].extend(message[32:]);self.segments+=1
    if len(old[2])!=total:continue
    message=bytes(self.pending.pop(kind)[2])
    if kind==1:
     value=json.loads(message);assert value['type']not in('error','request_failed'),value;return value
   four,minor,flags,identity,entity,size=struct.unpack_from('<4sHHQII',message);assert minor in(0,1)and flags in(0,1)and len(message)==size+24
   if flags:
    assert self.compressed,'Unnegotiated zstd frame';body=self.codec.decode(message[24:]);self.frames+=1;self.wire_bytes+=len(message);self.canonical_bytes+=24+len(body);self.minors.add(minor);message=struct.pack('<4sHHQII',four,minor,0,identity,entity,len(body))+body
   return message
 async def control(self,kind,predicate=lambda _:True):
  while True:
   value=await self.read()
   if isinstance(value,dict)and value['type']==kind and predicate(value):return value

def parts(scene):
 for entity in scene['entities']:
  yield entity
  for child in entity.get('attachments',[]):yield dict(entity,**child)
async def run(args):
 import websockets
 codec=NativeZstd();baselines={};profiles=[]
 for minor,compressed,network in [(0,False,False),(0,True,False),(1,False,False),(1,True,False),(1,True,True)]:
  negotiated=minor==1 and compressed
  async with websockets.connect(args.endpoint,max_size=64*1024*1024+24)as socket:
   peer=Peer(socket,codec,negotiated,network)
   extensions=['entity_attachments','multi_view','typed_depth','instance_poses','capsule_dimensions','line_radii','arrow_radii']
   if compressed:extensions+=['zstd']
   if network:extensions+=['network_budget']
   budgets=dict(max_points=8192,max_depth_px=32768,max_image_px=57600,max_texture_px=230400)
   if network:budgets['max_bitrate_mbps']=1024
   await peer.send(dict(type='hello_request',protocol='rerun-xr/1',max_minor=minor,extensions=extensions,budgets=budgets,token=args.token,ts_client=time.time()))
   hello=await peer.control('hello');assert ('zstd'in hello['extensions'])==negotiated
   recording=await peer.control('recording');await peer.control('scene')
   timeline=next(t for t in recording['timelines']if t['name']==args.timeline);start,end=timeline['range'];target=max(start,end-2_000_000_000)
   snapshots=[]
   for t in [target,min(end,target+1_000_000_000),target]:
    await peer.send(dict(type='time_request',timeline=args.timeline,t=t,mode='paused'))
    scene=await peer.control('scene',lambda s:s.get('timeline')==args.timeline and s.get('t')==t)
    ids={i for part in parts(scene)for i in part.get('blob_ids',[])+part.get('resource_blob_ids',[])};assert ids,'Original source missing'
    await peer.send(dict(type='blob_request',blob_ids=sorted(ids)));resources={}
    while set(resources)!=ids:
     message=await peer.read()
     if isinstance(message,bytes):
      identity=struct.unpack_from('<Q',message,8)[0];assert identity in ids;assert struct.unpack_from('<H',message,6)[0]==0;resources[identity]=hashlib.sha256(message).hexdigest()
    signature=sorted(resources.items())
    if minor==1:
     if t in baselines:assert signature==baselines[t],('Canonical content changed with transport',minor,compressed,network,t)
     else:assert not compressed;baselines[t]=signature
    snapshots.append(dict(t=str(t),resources=len(ids),canonical_hashes={str(i):h for i,h in signature},kinds=sorted({part['kind']for part in parts(scene)})))
   assert peer.frames>0 if negotiated else peer.frames==0
   if network:assert peer.segments>0,'Negotiated writer did not use bounded segments'
   profiles.append(dict(minor=minor,offered_zstd=compressed,negotiated_zstd=negotiated,network=network,compressed_frames=peer.frames,wire_bytes=peer.wire_bytes,canonical_bytes=peer.canonical_bytes,compressed_original_minors=sorted(peer.minors),segments=peer.segments,snapshots=snapshots))
  await asyncio.sleep(.1)
 return dict(result='passed',source_mode=args.mode,unchanged_original_file=True,independent_decoder=codec.library,canonical_resources_identical=True,legacy_minor0=True,reverse_repeat=True,profiles=profiles,physical_device=False)
def main():
 p=argparse.ArgumentParser(description=__doc__);p.add_argument('--endpoint',required=True);p.add_argument('--token',required=True);p.add_argument('--timeline',required=True);p.add_argument('--mode',required=True,choices=['go2','rgbd']);p.add_argument('--output',required=True,type=Path);a=p.parse_args()
 try:result=asyncio.run(run(a))
 except Exception as error:a.output.write_text(json.dumps(dict(result='failed',error=repr(error)),indent=2)+'\n');raise
 a.output.write_text(json.dumps(result,indent=2)+'\n');print(json.dumps({k:v for k,v in result.items()if k!='profiles'}))
if __name__=='__main__':main()
