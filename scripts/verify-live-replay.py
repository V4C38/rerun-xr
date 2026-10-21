#!/usr/bin/env python3
"""Own an actual SDK→gRPC→WS→Unity synthetic live replay regression on SSD.

Run through scripts/dev after building the server and stream-live-fixture example.
All child processes are owned and terminated; this is not authentic Go2 evidence.
"""
import os,secrets,socket,subprocess,time,urllib.request
from pathlib import Path

def port():
    with socket.socket() as listener:
        listener.bind(('127.0.0.1',0))
        return listener.getsockname()[1]

def stop(process):
    if process is None or process.poll() is not None:return
    process.terminate()
    try:process.wait(timeout=10)
    except subprocess.TimeoutExpired:process.kill();process.wait()

def main():
    builds=Path(os.environ['RERUN_XR_BUILDS']);root=builds/'m4-next/live-replay';root.mkdir(parents=True,exist_ok=True)
    for name in ('command','published','complete','verification.json'):(root/name).unlink(missing_ok=True)
    ws_port,grpc_port=port(),port()
    env=dict(os.environ,RERUN_XR_TOKEN=secrets.token_urlsafe(32))
    server=producer=None
    with (root/'server.log').open('w') as serverlog,(root/'producer.log').open('w') as producerlog:
        try:
            server=subprocess.Popen([str(Path(os.environ.get('RERUN_XR_SERVER',builds/'cargo/debug/rerun-xr-server'))),'--serve',f'127.0.0.1:{grpc_port}','--bind',f'127.0.0.1:{ws_port}'],env=env,stdout=serverlog,stderr=subprocess.STDOUT)
            for attempt in range(600):
                if server.poll() is not None:raise RuntimeError('Live server exited; inspect owned server.log')
                try:
                    with urllib.request.urlopen(f'http://127.0.0.1:{ws_port}/health',timeout=1):break
                except OSError:time.sleep(.1)
            else:raise TimeoutError('Live server readiness')
            producer=subprocess.Popen([str(builds/'cargo/debug/examples/stream-live-fixture'),f'rerun+http://127.0.0.1:{grpc_port}/proxy',str(root)],env=env,stdout=producerlog,stderr=subprocess.STDOUT)
            result=subprocess.run(['scripts/dev','unity','-batchmode','-buildTarget','Android','-burst-disable-compilation','-executeMethod','RerunXR.Spikes.Editor.LiveReplayVerification.Run','-logFile',str(root/'unity.log'),'--rerun-xr-url',f'ws://127.0.0.1:{ws_port}/ws'],env=env,timeout=600)
            if result.returncode:raise SystemExit(result.returncode)
            producer.wait(timeout=15)
            if producer.returncode:raise RuntimeError('SDK producer failed')
            print('PASS synthetic SDK→gRPC→WebSocket→Unity follow/pause/seek/source growth/clears',flush=True)
        finally:stop(producer);stop(server)
if __name__=='__main__':main()
