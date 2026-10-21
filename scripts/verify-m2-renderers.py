#!/usr/bin/env python3
"""Run complete M2 Unity replay regressions against ordinary SSD recordings.

Run through scripts/dev run after building the server and exporting the explicitly
synthetic image/pose fixtures. The volumes case requires websockets==15.0.1 in
the calling external Python environment. Existing captures/reports are replaced; archive an
accepted delivery before rerunning. Headset performance is not inferred.
"""
import argparse,hashlib,json,os,secrets,socket,subprocess,sys,time,urllib.request
from pathlib import Path
b=Path(os.environ['RERUN_XR_BUILDS']);d=Path(os.environ['RERUN_XR_DATASETS'])
server_binary=Path(os.environ.get('RERUN_XR_SERVER',b/'cargo/debug/rerun-xr-server'))
with server_binary.open('rb')as stream:server_sha256=hashlib.file_digest(stream,'sha256').hexdigest()
if os.environ.get('RERUN_XR_SERVER_SHA256'):assert server_sha256==os.environ['RERUN_XR_SERVER_SHA256'],'Acceptance server checksum differs'
cases=[
 ('volumes',d/'m5/openneuro-ds000114/volumes.rrd','VolumeReplayVerification',{}),
 ('load',d/'m2/go2-ar-nyboesgade-1.rrd','LoadReplayVerification',{}),
 ('panels',b/'panels-next/source/panels.rrd','RecordedPanelsReplayVerification',{'RERUN_XR_PANEL_REFERENCE':str(b/'panels-next/source-reference.json')}),
 ('images',b/'image-formats/source/images.rrd','ImageReplayVerification',{}),
 ('poses',b/'poses/source/pose.rrd','PoseReplayVerification',{}),
 ('go2',d/'m2/go2-ar-nyboesgade-1.rrd','Go2ReplayVerification',{}),
 ('rgbd',d/'m2/tum-fr3-sitting-xyz-rdf.rrd','RgbdReplayVerification',{}),
 ('grids',d/'m2/go2-derived-grids/derived.rrd','GridReplayVerification',{}),
 ('ros-scan',d/'m2/ros2-localization-tutorial/sensor-data-real.mcap','RosReplayVerification',{'RERUN_XR_ROS_MODE':'scan'}),
 ('ros-markers',d/'m2/egoviz-120/77e637de67a572c9a635cdf2273cdf59.mcap','RosReplayVerification',{'RERUN_XR_ROS_MODE':'markers'}),
 ('video',d/'m2/egoviz-120/77e637de67a572c9a635cdf2273cdf59.mcap','VideoReplayVerification',{}),
]
a=argparse.ArgumentParser();a.add_argument('--only',nargs='+',choices=[case[0] for case in cases]);args=a.parse_args()
report=b/'m2/geometry-images-renderer-regressions.json'
results=json.loads(report.read_text()) if report.exists() else []
for name,source,entry,extra in cases:
 if args.only and name not in args.only:continue
 assert source.is_file(),source
 with socket.socket() as listener:listener.bind(('127.0.0.1',0));port=listener.getsockname()[1]
 env=dict(os.environ,RERUN_XR_TOKEN=secrets.token_urlsafe(32),**extra)
 server_log=b/f'm2/{name}-geometry-images-server.log';unity_log=b/f'm2/{name}-geometry-images-unity.log'
 print('START',name,flush=True);started=time.monotonic()
 with server_log.open('w') as log,subprocess.Popen([str(server_binary),'--file',str(source),'--bind',f'127.0.0.1:{port}','--status-bind','127.0.0.1:0','--no-discovery'],env=env,stdout=log,stderr=subprocess.STDOUT) as server:
  try:
   for attempt in range(3000):
    if server.poll() is not None:raise RuntimeError(f'{name} server exited; see {server_log}')
    try:
     with urllib.request.urlopen(f'http://127.0.0.1:{port}/health',timeout=1):break
    except OSError:time.sleep(.1)
   else:raise TimeoutError(name+' source readiness')
   if name=='volumes':
    subprocess.run([sys.executable,'scripts/verify-volume-replay.py','--url',f'ws://127.0.0.1:{port}/ws','--manifest',str(d/'m5/openneuro-ds000114/prepared/manifest.json'),'--output',str(b/'volumes/transport-verification.json')],env=env,check=True,timeout=300)
   result=subprocess.run(['scripts/dev','unity','-batchmode','-buildTarget','Android','-burst-disable-compilation','-executeMethod',f'RerunXR.Spikes.Editor.{entry}.Run','-logFile',str(unity_log),'--rerun-xr-url',f'ws://127.0.0.1:{port}/ws']+(['--rerun-xr-max-video-px','2304000'] if name=='video' else []),env=env,timeout=900)
   with source.open('rb') as original:source_sha256=hashlib.file_digest(original,'sha256').hexdigest()
   row=dict(server_binary=str(server_binary),server_sha256=server_sha256,name=name,source=str(source),source_sha256=source_sha256,synthetic=name in ('images','poses','panels'),injected_pressure=name=='load',hardware_verified=False,exit=result.returncode,seconds=round(time.monotonic()-started,2),unity_log=str(unity_log));results=[prior for prior in results if prior['name']!=name];results.append(row)
   (b/'m2/geometry-images-renderer-regressions.json').write_text(json.dumps(results,indent=2)+'\n')
   print('PASS' if result.returncode==0 else 'FAIL',name,flush=True)
   if result.returncode:raise SystemExit(result.returncode)
  finally:
   server.terminate()
   try:server.wait(timeout=10)
   except subprocess.TimeoutExpired:server.kill();server.wait()
