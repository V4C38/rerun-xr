#!/usr/bin/env python3
"""Serialized whole-feature source/wire/Unity acceptance; sources and outputs stay external.
Requires external Python with numpy and websockets15. Archive accepted evidence before reruns.
"""
import argparse,hashlib,json,os,secrets,socket,subprocess,sys,time,urllib.request
from pathlib import Path
p=argparse.ArgumentParser();p.add_argument('--only',nargs='+',choices=['tensors','blueprint','blueprint-video']);args=p.parse_args();builds=Path(os.environ['RERUN_XR_BUILDS']);datasets=Path(os.environ['RERUN_XR_DATASETS']);output=builds/'m5';output.mkdir(exist_ok=True)
cases=[('tensors',datasets/'m5/openneuro-ds000114/tensors.rrd','TensorReplayVerification',True),('blueprint',builds/'blueprint-next/sdk-blueprint-depth.rrd','RecordedBlueprintReplayVerification',False),('blueprint-video',builds/'blueprint-next/video-acceptance/egoviz-original-video-synthetic-canvas.rrd','VideoCanvasReplayVerification',False)]
for name,source,entry,authentic in cases:
 if args.only and name not in args.only:continue
 assert source.is_file(),source
 with socket.socket()as listener:listener.bind(('127.0.0.1',0));port=listener.getsockname()[1]
 env=dict(os.environ,RERUN_XR_TOKEN=secrets.token_urlsafe(32),RERUN_XR_URL=f'ws://127.0.0.1:{port}/ws');log=builds/f'{name}-next/replay-server.log';log.parent.mkdir(exist_ok=True)
 print('START',name,flush=True);started=time.monotonic()
 with log.open('w')as stdout,subprocess.Popen([str(builds/'cargo/debug/rerun-xr-server'),'--file',str(source),'--bind',f'127.0.0.1:{port}'],env=env,stdout=stdout,stderr=subprocess.STDOUT)as server:
  try:
   for _ in range(3000):
    if server.poll()is not None:raise RuntimeError(f'{name} source failed; see external log')
    try:
     with urllib.request.urlopen(f'http://127.0.0.1:{port}/health',timeout=1):break
    except OSError:time.sleep(.1)
   else:raise TimeoutError(name+' source readiness')
   if name=='tensors':subprocess.run([sys.executable,'scripts/verify-tensor-replay.py','--manifest',str(datasets/'m5/openneuro-ds000114/prepared/manifest.json'),'--output',str(builds/'tensors/transport-verification.json')],env=env,check=True,timeout=300)
   result=subprocess.run(['scripts/dev','unity','-batchmode','-buildTarget','Android','-burst-disable-compilation','-executeMethod',f'RerunXR.Spikes.Editor.{entry}.Run','-logFile',str(builds/f'{name}-next/replay-unity.log'),'--rerun-xr-url',env['RERUN_XR_URL']]+(['--rerun-xr-max-video-px','2304000']if name=='blueprint-video'else[]),env=env,timeout=900)
   report=dict(name=name,source=str(source),source_sha256=hashlib.sha256(source.read_bytes()).hexdigest(),authentic=authentic,synthetic=not authentic,hardware_verified=False,exit=result.returncode,seconds=round(time.monotonic()-started,2))
   (output/f'{name}-renderer.json').write_text(json.dumps(report,indent=2)+'\n');print('PASS'if result.returncode==0 else'FAIL',name,flush=True)
   if result.returncode:raise SystemExit(result.returncode)
  finally:
   server.terminate()
   try:server.wait(timeout=10)
   except subprocess.TimeoutExpired:server.kill();server.wait()
