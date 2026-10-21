#!/usr/bin/env python3
"""Run serialized production mixed-archetype replay after public-wire verification. Owns/reaps its host."""
import argparse, hashlib, json, os, secrets, socket, subprocess, time, urllib.request
from pathlib import Path
p=argparse.ArgumentParser(description=__doc__)
p.add_argument('--server',type=Path,required=True)
p.add_argument('--recording',type=Path,required=True)
p.add_argument('--reference',type=Path,required=True)
p.add_argument('--output',type=Path,required=True)
a=p.parse_args();a.output.mkdir(parents=True,exist_ok=True)
reference=json.loads(a.reference.read_text());synthetic=bool(reference.get('synthetic'))
assert synthetic,'This regression source is explicitly synthetic'
assert hashlib.sha256(a.recording.read_bytes()).hexdigest()==reference['rrd_sha256'],'Original source checksum differs'
method='RerunXR.Spikes.Editor.MixedArchetypeReplayVerification.Run'
with socket.socket() as listener:
    listener.bind(('127.0.0.1',0));port=listener.getsockname()[1]
env=dict(os.environ,RERUN_XR_TOKEN=secrets.token_urlsafe(32),RERUN_XR_URL=f'ws://127.0.0.1:{port}/ws',RERUN_XR_MIXED_REFERENCE=str(a.reference.resolve()),RERUN_XR_MIXED_SOURCE=str(a.recording.resolve()))
process=None;started=time.monotonic();started_utc=time.time()
with (a.output/'server.log').open('w') as log:
    try:
        process=subprocess.Popen([str(a.server.resolve()),'--file',str(a.recording.resolve()),'--bind',f'127.0.0.1:{port}','--status-bind','127.0.0.1:0','--no-discovery','--replay-memory-mib','768','--paging-cache',str(a.output/'page-cache')],env=env,stdout=log,stderr=subprocess.STDOUT)
        deadline=time.monotonic()+180
        while True:
            assert process.poll() is None,'Host exited; see server.log'
            try:
                with urllib.request.urlopen(f'http://127.0.0.1:{port}/health',timeout=1):break
            except OSError:pass
            assert time.monotonic()<deadline,'Host startup deadline'
            time.sleep(.2)
        result=subprocess.run(['scripts/dev','unity','-batchmode','-buildTarget','Android','-burst-disable-compilation','-executeMethod',method,'-logFile',str(a.output/'unity.log'),'--rerun-xr-url',env['RERUN_XR_URL']],env=env,timeout=900)
        if result.returncode==0:
            artifact=Path(env['RERUN_XR_BUILDS'])/'mixed-archetypes/verification.json';assert artifact.stat().st_mtime>=started_utc,'Stale Unity evidence';verified=json.loads(artifact.read_text());assert verified['result']=='passed'and verified['rrd_sha256']==reference['rrd_sha256']and verified['seeks']==10 and verified['independent_views']==4 and verified['gpu_pixel_checks']>0,verified
            import shutil
            for path in artifact.parent.glob('*'):
                if path.is_file():shutil.copyfile(path,a.output/path.name)
        report=dict(result='passed' if result.returncode==0 else 'failed',exit_code=result.returncode,synthetic=synthetic,authentic_source_rows=False,authored_sdk_blueprint=True,original_recorded_layout=True,physical_headset=False,seconds=round(time.monotonic()-started,2))
        for key,path in [('server',a.server),('recording',a.recording),('reference',a.reference)]:
            report[key]=str(path.resolve())
            with path.open('rb') as stream:report[key+'_sha256']=hashlib.file_digest(stream,'sha256').hexdigest()
        (a.output/'acceptance.json').write_text(json.dumps(report,indent=2)+'\n')
        if result.returncode:raise SystemExit(result.returncode)
    finally:
        if process:
            process.terminate()
            try:process.wait(timeout=10)
            except subprocess.TimeoutExpired:process.kill();process.wait()
            (a.output/'shutdown.json').write_text(json.dumps(dict(pid=process.pid,reaped=True,exit_code=process.returncode))+'\n')
