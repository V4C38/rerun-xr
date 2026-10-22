#!/usr/bin/env python3
"""Compare installed routes using unchanged checksum-pinned public DNA source bytes.
The upstream DNA recording is an educational synthetic example, not robot evidence.
Only verification reports are emitted; no private recording is fetched or uploaded.
"""
from __future__ import annotations
import argparse,asyncio,hashlib,json,math,os,re,secrets,socket,struct,subprocess,time,urllib.request
from pathlib import Path

MAX_SOURCE_BYTES=1024*1024
MAX_FRAME_BYTES=32*1024*1024
TIMES=(0,1_000_000_000,2_000_000_000,1_000_000_000,0)
POINT_PATHS=('/helix/structure/left','/helix/structure/right','/helix/structure/scaffolding/beads')

def digest(path):
 with path.open('rb')as f:return hashlib.file_digest(f,'sha256').hexdigest()
def provenance():
 p=Path(__file__).resolve().parents[1]/'packaging/host-public-source.json'
 value=json.loads(p.read_text());assert value['bytes']<=MAX_SOURCE_BYTES and value['source_url'].startswith('https://app.rerun.io/version/0.39.0/')
 assert value['official_rerun_synthetic_example']and not value['authentic_robot_recording'];return value
def verify_source(path,reference):
 assert path.stat().st_size==reference['bytes'],'Public source byte count differs'
 assert digest(path)==reference['sha256'],'Public source checksum differs; no replacement/generated source is accepted'
def acquire_source(cache,reference,existing=None):
 cache.mkdir(parents=True,exist_ok=True)
 if existing is not None:
  path=existing.resolve();verify_source(path,reference);return path
 path=cache/'dna-0.39.0.rrd'
 if path.exists():verify_source(path,reference);return path
 with urllib.request.urlopen(reference['source_url'],timeout=60)as response:raw=response.read(MAX_SOURCE_BYTES+1)
 assert len(raw)==reference['bytes']and len(raw)<=MAX_SOURCE_BYTES,'Public source download exceeds pinned size'
 assert hashlib.sha256(raw).hexdigest()==reference['sha256'],'Public source download checksum differs'
 temporary=cache/'dna-0.39.0.rrd.partial'
 try:temporary.write_bytes(raw);temporary.replace(path)
 finally:temporary.unlink(missing_ok=True)
 return path

def available_port():
 with socket.socket()as listener:listener.bind(('127.0.0.1',0));return listener.getsockname()[1]
def source_points(frame):
 assert len(frame)>=72
 four,minor,flags,identity,entity,size=struct.unpack_from('<4sHHQII',frame)
 assert four==b'PNTS'and minor in(0,1)and flags==0 and size+24==len(frame)
 body=memoryview(frame)[24:];minimum=struct.unpack_from('<3f',body);scale=struct.unpack_from('<3f',body,24);count,style=struct.unpack_from('<II',body,36)
 assert 0<count<=1000 and style in(1,3,5)
 stride=12 if style==5 else 8
 assert len(body)==48+count*(stride+4)
 points=[]
 for i in range(count):
  if style==5:xyz=struct.unpack_from('<3f',body,48+i*stride)
  else:
   quantized=struct.unpack_from('<3H',body,48+i*stride);xyz=tuple(minimum[j]+quantized[j]*scale[j]for j in range(3))
  assert all(math.isfinite(v)for v in xyz);points.append(xyz)
 return points

def source_lines(frame):
 assert len(frame)>=44
 four,minor,flags,identity,entity,size=struct.unpack_from('<4sHHQII',frame)
 assert four==b'LINE'and minor in(0,1)and flags==0 and size+24==len(frame)
 body=memoryview(frame)[24:];strips,count,style=struct.unpack_from('<III',body)
 assert strips==100 and count==200 and style in(0,4)
 offset=20+strips*4;assert len(body)==offset+count*12+strips*4
 assert struct.unpack_from('<101I',body,16)==tuple(range(0,201,2))
 assert bytes(body[offset+count*12:])==bytes([128,128,128,255])*100
 return [struct.unpack_from('<3f',body,offset+i*12)for i in range(count)]

def transformed(points,matrix):
 if matrix is None:return points
 assert len(matrix)==12 and all(math.isfinite(v)for v in matrix)
 return [tuple(matrix[axis]*p[0]+matrix[3+axis]*p[1]+matrix[6+axis]*p[2]+matrix[9+axis]for axis in range(3))for p in points]
def assert_original_helix(points,path,cursor):
 # Independent equations from pinned examples/python/dna + utilities/_data.py.
 # Source float32 storage and axis-angle storage precede the rotation.
 f32=lambda x:struct.unpack('<f',struct.pack('<f',x))[0]
 angle=f32(cursor/1e9*math.tau/4);co,si=math.cos(angle),math.sin(angle)
 offset=0 if path.endswith('/left')else math.pi
 expected=[]
 for i in range(100):
  x,y,z=f32(2*math.cos(i*math.tau*.02+offset)),f32(2*math.sin(i*math.tau*.02+offset)),f32(i*.1)
  expected.append((co*x-si*y,si*x+co*y,z))
 assert len(points)==100,'Original static helix source cardinality changed'
 # <= half the source tile quantization step per axis, plus f32 rounding.
 remaining=list(points)
 for wanted in expected:
  closest=min(range(len(remaining)),key=lambda j:sum((remaining[j][a]-wanted[a])**2 for a in range(3)))
  actual=remaining.pop(closest)
  assert max(abs(actual[a]-wanted[a])for a in range(3))<=.0004,('Original helix coordinate differs',path,cursor,wanted,actual)
 return len(expected)

async def verify_route(name,binary,source,cache,output,reference):
 assert binary.is_file()and binary.with_name('rerun-xr-audio-worker').is_file()
 token=secrets.token_urlsafe(32);port=available_port();status=available_port()
 command=[str(binary),'--file',str(source),'--paging-cache',str(cache),'--replay-memory-mib','1024','--bind',f'127.0.0.1:{port}','--status-bind',f'127.0.0.1:{status}','--no-discovery','--no-map-tiles']
 env=dict(os.environ,RERUN_XR_TOKEN=token,RERUN_ANALYTICS_ENABLED='false');log=output/(name+'.server.log');samples=[];coordinate_checks=0
 with log.open('w')as stream:
  process=subprocess.Popen(command,env=env,stdout=stream,stderr=subprocess.STDOUT)
  try:
   deadline=time.monotonic()+300
   while True:
    assert process.poll()is None,'Installed public-source host exited; see '+str(log)
    try:
     with socket.create_connection(('127.0.0.1',port),timeout=.1):break
    except OSError:pass
    assert time.monotonic()<deadline,'Public-source readiness exceeded300s';await asyncio.sleep(.05)
   import websockets
   async with websockets.connect(f'ws://127.0.0.1:{port}/rerun-xr',max_size=MAX_FRAME_BYTES)as socket_:
    async def send(**value):await socket_.send(json.dumps(value,separators=(',',':'))+'\n')
    async def receive(timeout=120):
     value=await asyncio.wait_for(socket_.recv(),timeout)
     if isinstance(value,bytes):assert len(value)<=MAX_FRAME_BYTES;return value
     control=json.loads(value);assert control['type']not in('error','request_failed'),control
     assert log.stat().st_size<=4*1024*1024,'Host output exceeds bounded qualification log';return control
    async def control(kind,predicate=lambda _:True):
     deadline=time.monotonic()+120
     for _ in range(8192):
      value=await receive(max(.01,deadline-time.monotonic()))
      if isinstance(value,dict)and value['type']==kind and predicate(value):return value
     raise AssertionError('Public-source bounded control admission exhausted')
    await send(type='hello_request',protocol='rerun-xr/1',max_minor=1,token=token,ts_client=1,extensions=['entity_attachments','paged_replay'],budgets={'max_points':1000,'max_depth_px':1000,'max_image_px':10000,'max_texture_px':10000,'max_triangles':1000})
    hello=await control('hello');assert hello['server']['rerun_version']=='0.39.0'
    recording=await control('recording');assert recording['store_id']==reference['store_id'];assert any(t['name']=='stable_time'for t in recording['timelines'])
    await control('scene')
    for cursor in TIMES:
     await send(type='time_request',timeline='stable_time',t=cursor,mode='paused')
     scene=await control('scene',lambda v:v.get('timeline')=='stable_time'and v.get('t')==cursor)
     parts=[]
     for entity in scene['entities']:
      parts.append(entity);parts.extend(dict(entity,**part)for part in entity.get('attachments',[]))
     selected={p['params']['entity_path']:p for p in parts if p['kind']=='points'and p.get('blob_ids')and p.get('params',{}).get('entity_path')in POINT_PATHS}
     assert set(selected)==set(POINT_PATHS),'Original public source paths missing'
     lines=[p for p in parts if p['kind']=='lines'and p.get('blob_ids')and p.get('params',{}).get('entity_path')=='/helix/structure/scaffolding'];assert len(lines)==1,'Original source scaffolding lines missing'
     ids={identity for part in list(selected.values())+lines for identity in part['blob_ids']}
     await send(type='blob_request',blob_ids=sorted(ids));frames={};blob_deadline=time.monotonic()+120
     for _ in range(8192):
      frame=await receive(max(.01,blob_deadline-time.monotonic()))
      if isinstance(frame,bytes):
       assert len(frame)>=24;identity=struct.unpack_from('<Q',frame,8)[0]
       if identity in ids:frames[identity]=frame
      if len(frames)==len(ids):break
     assert set(frames)==ids,'Original public source resource unavailable'
     snapshot={}
     for path,part in sorted(selected.items()):
      points=[point for identity in part['blob_ids']for point in source_points(frames[identity])]
      assert len(points)==100,'Original source Points3D cardinality differs'
      if path.endswith(('/left','/right')):coordinate_checks+=assert_original_helix(transformed(points,part.get('params',{}).get('root_from_geometry')),path,cursor)
      snapshot[path]={'entity_idx':part['entity_idx'],'points':len(points),'resources':{str(identity):hashlib.sha256(frames[identity]).hexdigest()for identity in sorted(part['blob_ids'])}}
     line_points=[point for identity in lines[0]['blob_ids']for point in source_lines(frames[identity])]
     line_points=transformed(line_points,lines[0].get('params',{}).get('root_from_geometry'))
     coordinate_checks+=assert_original_helix(line_points[::2],'/helix/structure/left',cursor)
     coordinate_checks+=assert_original_helix(line_points[1::2],'/helix/structure/right',cursor)
     line_snapshot={'entity_idx':lines[0]['entity_idx'],'strips':100,'points':200,'resources':{str(identity):hashlib.sha256(frames[identity]).hexdigest()for identity in sorted(lines[0]['blob_ids'])}}
     samples.append({'cursor':str(cursor),'points':snapshot,'lines':line_snapshot})
    assert samples[0]['points']==samples[-1]['points']and samples[1]['points']==samples[3]['points']and samples[0]['lines']==samples[-1]['lines']and samples[1]['lines']==samples[3]['lines'],'Repeated/reverse original-source seek differs'
    assert samples[0]['points']!=samples[2]['points'],'Public source transform/dynamic data did not change'
   result={'result':'passed','route':name,'binary':str(binary),'binary_sha256':digest(binary),'worker_sha256':digest(binary.with_name('rerun-xr-audio-worker')),'source_sha256':reference['sha256'],'store_id':reference['store_id'],'independent_helix_coordinate_checks':coordinate_checks,'samples':samples,'educational_synthetic_source':True,'physical_robot':False,'hardware_verified':False}
  finally:
   process.terminate()
   try:process.wait(timeout=10)
   except subprocess.TimeoutExpired:process.kill();process.wait()
  result['host_exit_code']=process.returncode;assert process.returncode==0,'Owned public-source host failed clean bounded shutdown'
 (output/(name+'.json')).write_text(json.dumps(result,indent=2)+'\n');return result

async def qualify(args):
 reference=provenance();args.output.mkdir(parents=True,exist_ok=True)
 names=[];binaries=[]
 for raw in args.binary:
  name,separator,path=raw.partition('=');assert separator and re.fullmatch(r'[a-z][a-z0-9_-]{0,31}',name)
  assert name not in names;names.append(name);binaries.append(Path(path).absolute())
 assert len(names)<=5 and set(names)==set(args.expect_routes),'Missing/extra installation route; silent subset qualification forbidden'
 source=acquire_source(args.cache,reference,args.source)
 results=[]
 for name,binary in zip(names,binaries):results.append(await verify_route(name,binary,source,args.cache/'source-pages',args.output,reference))
 assert all(value['samples']==results[0]['samples']for value in results),'Installed routes differ on original public-source bytes'
 report={'result':'passed','source':reference,'routes':names,'snapshots_per_route':len(TIMES),'independent_helix_coordinate_checks':sum(v['independent_helix_coordinate_checks']for v in results),'corresponding_canonical_resources_byte_identical':True,'private_recording_required':False,'private_recording_uploaded':False,'educational_synthetic_source':True,'authentic_robot_recording':False,'hardware_verified':False,'installs':results}
 (args.output/'verification.json').write_text(json.dumps(report,indent=2)+'\n');print(json.dumps({k:v for k,v in report.items()if k!='installs'}))
def main():
 parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--binary',action='append',required=True,metavar='ROUTE=/absolute/rerun-xr-server');parser.add_argument('--expect-routes',nargs='+',required=True);parser.add_argument('--cache',type=Path,required=True);parser.add_argument('--output',type=Path,required=True);parser.add_argument('--source',type=Path,help='Optional existing unchanged pinned DNA RRD; otherwise download only the exact public URL')
 args=parser.parse_args();asyncio.run(qualify(args))
if __name__=='__main__':main()
