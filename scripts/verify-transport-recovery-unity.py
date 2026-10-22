#!/usr/bin/env python3
"""Owned original-Go2 transport interruption qualification. Private data remains local; every child is reaped."""
import argparse, hashlib, json, os, secrets, socket, subprocess, time, urllib.request
from pathlib import Path

def digest(path):
    with path.open('rb') as stream:return hashlib.file_digest(stream,'sha256').hexdigest()
def port():
    with socket.socket() as sock:sock.bind(('127.0.0.1',0));return sock.getsockname()[1]
def terminate(child):
    if child is None or child.poll() is not None:return
    child.terminate()
    try:child.wait(timeout=10)
    except subprocess.TimeoutExpired:child.kill();child.wait(timeout=5)

def main():
    p=argparse.ArgumentParser(description=__doc__);p.add_argument('--server',type=Path,required=True);p.add_argument('--recording',type=Path,required=True);p.add_argument('--output',type=Path,required=True);p.add_argument('--python',type=Path,default=Path('/Users/johannestscharn/Repositories/dimos/.venv/bin/python'));p.add_argument('--time',type=int,default=1792351400732557000);args=p.parse_args()
    args.output=args.output.absolute();args.output.mkdir(parents=True,exist_ok=False)
    original_sha=digest(args.recording)
    if original_sha!='af59ac216a820b432b93da307af4f2dd20c76c39df3d6455ebe8d271b2f00864':raise SystemExit('This gate requires the unchanged original Go2 recording; use a separate source-specific helper for another corpus')
    hostport,proxyport,controlport=port(),port(),port();token,nonce=secrets.token_urlsafe(32),secrets.token_urlsafe(32)
    env=dict(os.environ,RERUN_XR_TOKEN=token,RERUN_XR_RECOVERY_CONTROL_NONCE=nonce,RERUN_XR_RECOVERY_CONTROL_PORT=str(controlport),RERUN_XR_RECOVERY_TIME=str(args.time),RERUN_XR_RECOVERY_OUTPUT=str(args.output/'presentation'),RERUN_XR_RESOURCE_CACHE_DIR=str(args.output/'resource-cache'))
    assert env.get('RERUN_XR_BUILDS'),'run via scripts/dev run or provide RERUN_XR_BUILDS explicitly'
    server=proxy=None;started=time.monotonic()
    with (args.output/'server.log').open('w') as log,(args.output/'proxy.log').open('w') as proxylog:
        try:
            server=subprocess.Popen([str(args.server.resolve()),'--file',str(args.recording.resolve()),'--bind',f'127.0.0.1:{hostport}','--status-bind','127.0.0.1:0','--no-discovery','--replay-memory-mib','1024','--paging-cache',str(args.output/'page-cache')],env=env,stdout=log,stderr=subprocess.STDOUT)
            end=time.monotonic()+180
            while True:
                assert server.poll() is None,'Owned host exited; inspect server.log'
                try:
                    with urllib.request.urlopen(f'http://127.0.0.1:{hostport}/health',timeout=1):break
                except OSError:pass
                assert time.monotonic()<end,'Host startup deadline';time.sleep(.2)
            proxy=subprocess.Popen([str(args.python),str(Path(__file__).with_name('recovery-proxy.py')),'--upstream',f'ws://127.0.0.1:{hostport}/ws','--port',str(proxyport),'--control-port',str(controlport),'--nonce',nonce],env=env,stdout=proxylog,stderr=subprocess.STDOUT)
            end=time.monotonic()+10
            while True:
                assert proxy.poll() is None,'Fault proxy exited'
                try:
                    with socket.create_connection(('127.0.0.1',controlport),timeout=.2):break
                except OSError:pass
                assert time.monotonic()<end,'Proxy startup deadline';time.sleep(.1)
            result=subprocess.run(['scripts/dev','unity','-batchmode','-buildTarget','Android','-burst-disable-compilation','-executeMethod','RerunXR.Spikes.Editor.TransportRecoveryVerification.Run','-logFile',str(args.output/'unity.log'),'--rerun-xr-url',f'ws://127.0.0.1:{proxyport}/ws'],env=env,timeout=600)
            proof=args.output/'presentation/verification.json';passed=result.returncode==0 and proof.is_file() and json.loads(proof.read_text()).get('result')=='passed'
            (args.output/'acceptance.json').write_text(json.dumps(dict(result='passed' if passed else 'failed',recording_sha256=original_sha,server_sha256=digest(args.server),private_source_copied=False,original_source_time=args.time,real_loopback_transport_faults=True,headset_verified=False,seconds=round(time.monotonic()-started,2)),indent=2)+'\n')
            if not passed:raise SystemExit('Transport recovery actual Unity gate failed; inspect preserved logs')
        finally:terminate(proxy);terminate(server)
if __name__=='__main__':main()
