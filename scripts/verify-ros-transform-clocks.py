#!/usr/bin/env python3
"""Independent original SQLite/CDR oracle for delivered ROS transform clocks."""
import argparse,asyncio,bisect,importlib.util,json,math,os,secrets,socket,sqlite3,subprocess,time
from pathlib import Path
import numpy as np
import websockets
R=Path(__file__).resolve().parents[1]
p=argparse.ArgumentParser(description=__doc__)
p.add_argument('--server',type=Path)
p.add_argument('--output-dir',type=Path)
p.add_argument('--export-only',action='store_true')
args=p.parse_args()
builds=Path(os.environ['RERUN_XR_BUILDS'])
O=builds/'m2/ros-source-oracle'
OUT=args.output_dir or builds/'ros-transform-oracle'
OUT.mkdir(parents=True,exist_ok=True)
SOURCE=Path(os.environ['RERUN_XR_DATASETS'])/'m2/ros2-localization-tutorial'
DB=SOURCE/'slam_tutorial/bag/sensor_data/rosbag2_2024_04_20-16_40_03_0.db3'
MCAP=SOURCE/'sensor-data-real.mcap'
HOST=args.server or builds/'cargo/debug/rerun-xr-server'
spec=importlib.util.spec_from_file_location('original',R/'scripts/verify-ros-replay.py'); original=importlib.util.module_from_spec(spec);spec.loader.exec_module(original)
assert original.sha(DB)=='c93d6abffeab4c92e3bb999c32bcadf85ea6db2a5f5a41f720b343c5e4d6c529'
assert original.sha(MCAP)=='a68faf0125fdfda087bc2eb28fac35e056c0f04b3cdcef1fcb74c44f5f6a926f'
ref=json.loads((O/'registered-reference.json').read_text());cal=json.loads(MCAP.with_suffix('.author-calibration.json').read_text())
laser=original.rigid(cal['transforms'][0]['translation_m'],[0,0,math.sin(3.14/2),math.cos(3.14/2)])
rows=[];size=0
with sqlite3.connect(DB.as_uri()+'?mode=ro',uri=True) as db:
 for message_id,t,data in db.execute('SELECT id,timestamp,data FROM messages WHERE topic_id=1 ORDER BY timestamp,id'):
  size+=len(data);assert len(rows)<100000 and size<=64*1024*1024 and len(data)<=1024*1024
  reader=original.Cdr(data)
  for _ in range(reader.count()):
   header=reader.header();child=reader.string();translation=reader.vec();quaternion=reader.unpack('dddd',8)
   assert header['frame'].lstrip('/')=='odom' and child.lstrip('/')=='base_link'
   rows.append(dict(message_id=message_id,log_time=t,header_stamp=header['stamp'],translation=translation,quaternion=quaternion,matrix=original.rigid(translation,quaternion).tolist(),cdr_sha256=__import__('hashlib').sha256(data).hexdigest()))
  reader.done()
times=[r['log_time'] for r in rows]
def expected(sample,query):
 i=bisect.bisect_right(times,query)-1;assert i>=0
 return rows[i],original.points(np.asarray(rows[i]['matrix'])@laser,[r['point'] for r in sample['rays']])
for s in ref['samples']:
 _,v=expected(s,s['log_time']);assert np.max(np.abs(v-np.asarray([r['point'] for r in s['registered_rays_at_cursor']])))<1e-10
export=dict(schema='original-ros-tf-clock-oracle/1',source=str(DB),source_sha256=original.sha(DB),recording_sha256=original.sha(MCAP),reader_source_sha256=original.sha(R/'scripts/verify-ros-replay.py'),clock='message_log_time',owner_path='/tf',parent='odom',child='base_link',rows=rows,laser_from_source=laser.tolist(),calibration=cal,query_rule='latest original recorder row <= delivered transform_sources[/tf].sample_time; source row timestamp remains separate from grid query time')
encoded=json.dumps(export,separators=(',',':'))+'\n'
assert len(encoded.encode())<=4*1024*1024,'Bounded TF oracle exceeded'
(OUT/'tf-reference.json').write_text(encoded)
if args.export_only:
 print('PASS original bounded TF oracle export '+original.sha(OUT/'tf-reference.json'))
 raise SystemExit(0)
async def run(port,token):
 cases=[]
 async with websockets.connect(f'ws://127.0.0.1:{port}/ws',max_size=64*1024*1024) as ws:
  peer=original.Peer(ws)
  await peer.send(type='hello_request',protocol='rerun-xr/1',token=token,max_minor=1,extensions=['entity_attachments','multi_view','retained_placements','instance_poses'],ts_client=time.time())
  await peer.until('blueprint');views=[v['view_id'] for v in peer.blueprint['views'] if v['class'] in ('Spatial3D','EntityTree')]
  await peer.send(type='subscribe_request',views=views);await peer.until('subscription');await peer.until('scene')
  await peer.send(type='budget_request',rates={'points':10,'transforms':30});await peer.until('scene')
  for index in [0,1,2,3,2,0,3]:
   sample=ref['samples'][index];scene=await peer.seek(sample['log_time'])
   scan=next(e for e in original.parts(scene) if e['kind']=='points' and e['params'].get('entity_path','').startswith('/ros_scans/'))
   (OUT/f'scene-{index}.json').write_text(json.dumps(scene))
   await peer.fetch([scan]);p=scan['params'];clock=next(c for c in p['transform_sources'] if c['path']=='/tf')
   row,exp=expected(sample,clock['sample_time']);raw=[]
   for blob in scan['blob_ids']:
    fourcc,_,payload=peer.blobs[blob];assert fourcc==b'PNTS';xyz,_,_,_=original.pnts(payload);raw.extend(xyz)
   raw=np.asarray(raw);assert len(raw)==sample['valid_points']
   matrix=np.asarray(p['root_from_geometry']).reshape((3,4),order='F')
   actual=raw@matrix[:,:3].T+matrix[:,3]
   error=float(np.max(np.max(np.abs(exp[:,None,:]-actual[None,:,:]),axis=2).min(axis=1)))
   old=np.asarray([r['point'] for r in sample['registered_rays_at_cursor']]);old_error=float(np.max(np.max(np.abs(old[:,None,:]-actual[None,:,:]),axis=2).min(axis=1)))
   case=dict(index=index,cursor=sample['log_time'],owner=clock,original_tf_row_time=row['log_time'],original_tf_message_id=row['message_id'],points=len(raw),rays=len(exp),max_error=error,old_cursor_oracle_error=old_error,expected=exp.tolist());cases.append(case)
   assert error<=.0005,case
 return cases
sock=socket.socket();sock.bind(('127.0.0.1',0));port=sock.getsockname()[1];sock.close();token=secrets.token_hex(24)
with (OUT/'host.log').open('w') as log:
 process=subprocess.Popen([str(HOST),'--file',str(MCAP),'--bind',f'127.0.0.1:{port}','--status-bind','127.0.0.1:0','--no-discovery'],env=dict(os.environ,RERUN_XR_TOKEN=token),stdout=log,stderr=subprocess.STDOUT)
 try:
  for _ in range(1200):
   if process.poll() is not None:raise RuntimeError('owned host exited')
   try:
    s=socket.create_connection(('127.0.0.1',port),.1);s.close();break
   except OSError:time.sleep(.1)
  cases=asyncio.run(run(port,token))
  report=dict(result='passed',source_sha256=original.sha(DB),recording_sha256=original.sha(MCAP),server_sha256=original.sha(HOST),oracle_sha256=original.sha(OUT/'tf-reference.json'),raw_tf_rows=len(rows),raw_tf_bytes=size,unchanged_original_cursor_oracle_reproduced=True,tolerance=.0005,cases=cases)
  (OUT/'verification.json').write_text(json.dumps(report,indent=2)+'\n');print(json.dumps(report))
 finally:
  process.terminate()
  try:process.wait(10)
  except subprocess.TimeoutExpired:process.kill();process.wait()
