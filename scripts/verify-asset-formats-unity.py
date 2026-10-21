#!/usr/bin/env python3
"""Verify DAE/PLY replay through the production Unity mesh renderer."""
import argparse, hashlib, json, os, secrets, socket, subprocess, time, urllib.request
from pathlib import Path
p=argparse.ArgumentParser(description=__doc__)
p.add_argument('--server',type=Path,required=True)
p.add_argument('--recording',type=Path,required=True)
p.add_argument('--reference',type=Path,required=True)
p.add_argument('--output',type=Path,required=True)
a=p.parse_args();a.output=a.output.absolute();a.output.mkdir(parents=True,exist_ok=False)
method='RerunXR.Spikes.Editor.AssetFormatsReplayVerification.Run'
with socket.socket() as listener:
    listener.bind(('127.0.0.1',0));port=listener.getsockname()[1]
env=dict(os.environ,RERUN_XR_TOKEN=secrets.token_urlsafe(32),RERUN_XR_URL=f'ws://127.0.0.1:{port}/ws',RERUN_XR_ASSET_REFERENCE=str(a.reference.resolve()),RERUN_XR_ASSET_OUTPUT=str(a.output/"presentation"))
process=None;started=time.monotonic()
with (a.output/'server.log').open('w') as log:
    try:
        process=subprocess.Popen([str(a.server.resolve()),'--file',str(a.recording.resolve()),'--bind',f'127.0.0.1:{port}','--status-bind','127.0.0.1:0','--no-discovery','--replay-memory-mib','1024','--paging-cache',str(a.output/'page-cache')],env=env,stdout=log,stderr=subprocess.STDOUT)
        deadline=time.monotonic()+180
        while True:
            assert process.poll() is None,'Host exited; see server.log'
            try:
                with urllib.request.urlopen(f'http://127.0.0.1:{port}/health',timeout=1):break
            except OSError:pass
            assert time.monotonic()<deadline,'Host startup deadline'
            time.sleep(.2)
        result=subprocess.run(['scripts/dev','unity','-batchmode','-buildTarget','Android','-burst-disable-compilation','-executeMethod',method,'-logFile',str(a.output/'unity.log'),'--rerun-xr-url',env['RERUN_XR_URL']],env=env,timeout=900)
        proof=a.output/'presentation'/'verification.json'
        verified=result.returncode==0 and proof.is_file() and json.loads(proof.read_text()).get('result')=='passed'
        report=dict(result='passed' if verified else 'failed',exit_code=result.returncode,synthetic=True,authored_sdk_recordings=True,physical_headset=False,seconds=round(time.monotonic()-started,2))
        for key,path in [('server',a.server),('recording',a.recording),('reference',a.reference)]:
            report[key]=str(path.resolve())
            with path.open('rb') as stream:report[key+'_sha256']=hashlib.file_digest(stream,'sha256').hexdigest()
        (a.output/'acceptance.json').write_text(json.dumps(report,indent=2)+'\n')
        if not verified:raise SystemExit(result.returncode or 1)
    finally:
        if process:
            process.terminate()
            try:process.wait(timeout=10)
            except subprocess.TimeoutExpired:process.kill();process.wait()
            (a.output/'shutdown.json').write_text(json.dumps(dict(pid=process.pid,reaped=True,exit_code=process.returncode))+'\n')
