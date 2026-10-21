#!/usr/bin/env python3
"""Serialized whole-feature source/wire/Unity acceptance; sources and outputs stay external.
Requires external Python with numpy and websockets15. Archive accepted evidence before reruns.
"""
import argparse,hashlib,json,os,secrets,socket,subprocess,sys,time,urllib.request
from pathlib import Path
p=argparse.ArgumentParser();p.add_argument('--only',nargs='+',choices=['tensors','blueprint','blueprint-video','splats','splat-lifecycle','graph','table']);args=p.parse_args();builds=Path(os.environ['RERUN_XR_BUILDS']);datasets=Path(os.environ['RERUN_XR_DATASETS']);output=builds/'m5';output.mkdir(exist_ok=True)
server_binary=Path(os.environ.get('RERUN_XR_SERVER',builds/'cargo/debug/rerun-xr-server'))
with server_binary.open('rb')as stream:server_sha256=hashlib.file_digest(stream,'sha256').hexdigest()
if os.environ.get('RERUN_XR_SERVER_SHA256'):assert server_sha256==os.environ['RERUN_XR_SERVER_SHA256'],'Acceptance server checksum differs'
cases=[('tensors',datasets/'m5/openneuro-ds000114/tensors.rrd','TensorReplayVerification',True),('blueprint',builds/'blueprint-next/sdk-blueprint-depth.rrd','RecordedBlueprintReplayVerification',False),('blueprint-video',builds/'blueprint-next/video-acceptance/egoviz-original-video-synthetic-canvas.rrd','VideoCanvasReplayVerification',False),('splats',datasets/'m5/steam-studio-cactus/cactus-2m.rrd','SplatReplayVerification',True),('splat-lifecycle',builds/'splats-next/lifecycle/source.rrd','RerunXR.Presentation.Editor.SplatTemporalReplayVerification',False),('graph',builds/'graph-next/corpus/zachary-observed.rrd','GraphReplayVerification',True),('table',builds/'table-next/go2-source-tables.rrd','TableReplayVerification',True)]
for name,source,entry,authentic in cases:
 if args.only and name not in args.only:continue
 assert source.is_file(),source
 with socket.socket()as listener:listener.bind(('127.0.0.1',0));port=listener.getsockname()[1]
 env=dict(os.environ,RERUN_XR_TOKEN=secrets.token_urlsafe(32),RERUN_XR_URL=f'ws://127.0.0.1:{port}/ws');log=builds/f'{name}-next/replay-server.log';log.parent.mkdir(exist_ok=True)
 print('START',name,flush=True);started=time.monotonic()
 with log.open('w')as stdout,subprocess.Popen([str(server_binary),'--file',str(source),'--bind',f'127.0.0.1:{port}','--status-bind','127.0.0.1:0','--no-discovery']+(['--replay-memory-mib','4096','--replay-chunk-mib','512']if name=='splats'else[]),env=env,stdout=stdout,stderr=subprocess.STDOUT)as server:
  try:
   for _ in range(3000):
    if server.poll()is not None:raise RuntimeError(f'{name} source failed; see external log')
    try:
     with urllib.request.urlopen(f'http://127.0.0.1:{port}/health',timeout=1):break
    except OSError:time.sleep(.1)
   else:raise TimeoutError(name+' source readiness')
   if name=='tensors':subprocess.run([sys.executable,'scripts/verify-tensor-replay.py','--manifest',str(datasets/'m5/openneuro-ds000114/prepared/manifest.json'),'--output',str(builds/'tensors/transport-verification.json')],env=env,check=True,timeout=300)
   if name=='splats':
    destination=builds/'splats';destination.mkdir(exist_ok=True);proof=builds/'splats-next/authentic-source-proof.json';(destination/'authentic-source-proof.json').write_bytes(proof.read_bytes())
    subprocess.run([sys.executable,'scripts/verify-splat-replay.py','--require-paged','--oracle',str(proof),'--output',str(destination/'transport-verification.json')],env=env,check=True,timeout=300)
   if name=='splat-lifecycle':
    destination=builds/'splats/lifecycle';destination.mkdir(parents=True,exist_ok=True);manifest=builds/'splats-next/lifecycle/source.json';(destination/'source.json').write_bytes(manifest.read_bytes())
    subprocess.run([sys.executable,'scripts/verify-splat-lifecycle.py','--manifest',str(manifest),'--output',str(destination/'transport-verification.json')],env=env,check=True,timeout=300)
   method=entry if '.'in entry else f'RerunXR.Spikes.Editor.{entry}'
   result=subprocess.run(['scripts/dev','unity','-batchmode','-buildTarget','Android','-burst-disable-compilation','-executeMethod',method+'.Run','-logFile',str(builds/f'{name}-next/replay-unity.log'),'--rerun-xr-url',env['RERUN_XR_URL']]+(['--rerun-xr-max-video-px','2304000']if name=='blueprint-video'else[]),env=env,timeout=900)
   with source.open('rb')as original:source_sha256=hashlib.file_digest(original,'sha256').hexdigest()
   report=dict(server_binary=str(server_binary),server_sha256=server_sha256,name=name,source=str(source),source_sha256=source_sha256,authentic=authentic,synthetic=not authentic,hardware_verified=False,exit=result.returncode,seconds=round(time.monotonic()-started,2))
   if name=='splats':report.update(source_mode='paged',replay_memory_mib=4096,replay_chunk_mib=512)
   if name=='graph':report.update(authentic_topology=True,synthetic_supplement=True,layout_derived=True)
   if name=='table':report.update(authentic_source_rows=True,authored_sdk_blueprint=True,original_recorded_table_layout=False)
   (output/f'{name}-renderer.json').write_text(json.dumps(report,indent=2)+'\n');print('PASS'if result.returncode==0 else'FAIL',name,flush=True)
   if result.returncode:raise SystemExit(result.returncode)
  finally:
   server.terminate()
   try:server.wait(timeout=10)
   except subprocess.TimeoutExpired:server.kill();server.wait()
