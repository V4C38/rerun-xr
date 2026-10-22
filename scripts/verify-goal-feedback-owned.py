#!/usr/bin/env python3
"""Own/reap a source-bound host and unmodified loopback DimOS dispatcher; optionally launch parent-owned Unity.
No robot module, persistent credential, global install or remote control endpoint is created.
"""
import argparse,asyncio,hashlib,importlib.util,json,os,secrets,signal,socket,subprocess,sys,threading,time
from pathlib import Path
from dimos.core.global_config import global_config
from dimos.visualization.rerun.websocket_server import RerunWebSocketServer

REPLAY_MEMORY_MIB = 1024

def digest(path):
    with path.open('rb') as f:return hashlib.file_digest(f,'sha256').hexdigest()
def port():
    with socket.socket() as s:s.bind(('127.0.0.1',0));return s.getsockname()[1]
def stop(child):
    if child is None:return
    try:os.killpg(child.pid,signal.SIGTERM)
    except ProcessLookupError:pass
    if child.poll()is None:
        try:child.wait(timeout=15)
        except subprocess.TimeoutExpired:os.killpg(child.pid,signal.SIGKILL);child.wait(timeout=5)

def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--server',type=Path,required=True);parser.add_argument('--source',type=Path,required=True);parser.add_argument('--navigation',type=Path,required=True)
    parser.add_argument('--source-sha256',required=True);parser.add_argument('--navigation-sha256',required=True)
    parser.add_argument('--repo',type=Path,required=True);parser.add_argument('--output',type=Path,required=True);parser.add_argument('--eager',action='store_true')
    parser.add_argument('--trace-unity-controls',action='store_true');parser.add_argument('--unity',type=Path);parser.add_argument('--project',type=Path);a=parser.parse_args()
    assert not a.output.exists(),'Use a fresh proof output directory';a.output.mkdir(parents=True)
    assert digest(a.source)==a.source_sha256 and digest(a.navigation)==a.navigation_sha256,'Source/config bytes differ from declared receipt'
    config=json.loads(a.navigation.read_text());assert config['feedback']['pose_path']=='/robot'and config['feedback']['timeline']=='frame'
    assert config['frame_id']=='world'and config['space_origin']=='/'and config['feedback']['seconds_per_tick']==1/30
    if a.unity:assert a.project and a.project.resolve()==(a.repo/'clients/unity').resolve() and a.unity.is_file()
    token=secrets.token_hex(32);children=[];threads=[];log_failed=threading.Event();points=[];twists=[];lock=threading.Lock();module=None;unsub=[]
    def launch(command,env,log,max_bytes):
        child=subprocess.Popen(command,env=env,stdout=subprocess.PIPE,stderr=subprocess.STDOUT,start_new_session=True);children.append(child)
        def reader():
            total=0;pending=bytearray()
            with log.open('wb')as output:
                while True:
                    data=child.stdout.readline(65536)
                    if data:pending.extend(data)
                    if len(pending)>131072:log_failed.set();break
                    if data and not data.endswith(b'\n'):continue
                    safe=bytes(pending).replace(token.encode(),b'<redacted-ephemeral-token>');pending.clear();total+=len(safe)
                    if total>max_bytes:log_failed.set();break
                    output.write(safe);output.flush()
                    if not data:break
        thread=threading.Thread(target=reader,daemon=True);thread.start();threads.append(thread);return child
    signal.signal(signal.SIGTERM,lambda *_:(_ for _ in ()).throw(InterruptedError('Owned wrapper stopped')))
    result='failed';failure=None;control_trace=None
    try:
        global_config.update(rerun_host='127.0.0.1',rerun_websocket_server_port=0)
        module=RerunWebSocketServer()
        def collect(destination,value):
            with lock:
                if len(destination)>=256:raise RuntimeError('Bounded DimOS proof observation queue full')
                destination.append(value)
        unsub=[module.clicked_point.subscribe(lambda value:collect(points,value)),module.tele_cmd_vel.subscribe(lambda value:collect(twists,value))]
        module.start();hostport=port()
        env=dict(os.environ,RERUN_XR_TOKEN=token,RERUN_XR_BUILDS=os.environ.get('RERUN_XR_BUILDS',str(a.repo.resolve().parent.parent/'Builds')))
        command=[str(a.server.resolve()),'--file',str(a.source.resolve()),'--bind',f'127.0.0.1:{hostport}','--status-bind','127.0.0.1:0','--no-discovery','--replay-memory-mib',str(REPLAY_MEMORY_MIB),'--paging-cache',str(a.output/'paging-cache'),'--dimos',f'ws://127.0.0.1:{module.bound_port}/ws','--dimos-navigation',str(a.navigation.resolve())]
        if a.eager:command+=['--eager-file']
        host=launch(command,env,a.output/'host.log',8*1024*1024)
        deadline=time.monotonic()+60
        while True:
            if host.poll()is not None or log_failed.is_set():raise RuntimeError('Owned host exited/log bound exceeded')
            try:
                with socket.create_connection(('127.0.0.1',hostport),timeout=.1):break
            except OSError:
                if time.monotonic()>deadline:raise TimeoutError('Host readiness')
                time.sleep(.05)
        url=f'ws://127.0.0.1:{hostport}/rerun-xr'
        spec=importlib.util.spec_from_file_location('goal_feedback_wire',a.repo/'scripts/verify-goal-feedback.py');wire=importlib.util.module_from_spec(spec);spec.loader.exec_module(wire)
        args=argparse.Namespace(url=url,token=token,source=a.source,navigation=a.navigation,output=a.output/'wire.json')
        asyncio.run(wire.run(args))
        with lock:assert not points,'Read-only pose requests emitted a navigation command'
        if a.unity:
            unity_url=url
            if a.trace_unity_controls:
                from goal_control_trace import GoalControlTrace
                control_trace=GoalControlTrace(url,a.output/'unity-control-trace.json',token);unity_url=f'ws://127.0.0.1:{control_trace.port}/rerun-xr'
            env.update(RERUN_XR_GOAL_URL=unity_url,RERUN_XR_GOAL_TOKEN=token,RERUN_XR_GOAL_EVIDENCE=str(a.output/'unity'),RERUN_XR_RESOURCE_CACHE_DIR=str(a.output/'cold-resource-cache'))
            unity=launch([str(a.repo/'scripts/dev'),'unity','-batchmode','-buildTarget','Android','-executeMethod','RerunXR.Spikes.Editor.GoalFeedbackVerification.Run','-logFile','-','-burst-disable-compilation'],env,a.output/'unity.log',32*1024*1024)
            deadline=time.monotonic()+240
            while unity.poll()is None:
                if time.monotonic()>deadline:raise TimeoutError('Production Unity goal helper')
                if log_failed.is_set():raise RuntimeError('Owned proof log bound exceeded')
                if host.poll()is not None:raise RuntimeError('Host exited during Unity proof')
                time.sleep(.1)
            if control_trace and control_trace.error:raise RuntimeError(control_trace.error)
            assert unity.returncode==0,'Actual Unity helper failed; inspect unity.log'
            report=json.loads((a.output/'unity/verification.json').read_text());assert report['result']=='passed'and report['original_store_id']==config['store_id']
            with lock:
                assert len(points)==1,'Expected exactly one goal through actual DimOS dispatcher'
                point=points[0];actual=[point.x,point.y,point.z]
                hit=report.get('original_hit_position');assert isinstance(hit,list)and len(hit)==3,'Validated original hit receipt missing'
                assert report.get('original_hit_space_origin')==config['space_origin'],'Original view origin differs from configured calibration'
                distance=lambda x,y:sum((a-b)**2 for a,b in zip(x,y))**.5
                assert distance(hit,[2,0,0])<=1e-5,'Validated original hit differs from independent authored target'
                matrix=config['planner_from_origin'];mapped=[sum(matrix[4*r+c]*hit[c]for c in range(3))+matrix[4*r+3]for r in range(3)]
                assert distance(actual,mapped)<=1e-5 and point.frame_id=='world','Original goal/calibration changed in actual dispatcher'
                goal_mapping={'selected_original_hit':hit,'configured_space_origin':config['space_origin'],'mapped_original_hit':mapped,'actual_point_stamped':actual,'strict_euclidean_error_metres':distance(actual,mapped),'maximum_error_metres':1e-5}
        source=Path(sys.modules[RerunWebSocketServer.__module__].__file__)
        report={'result':'passed','replay_memory_mib':REPLAY_MEMORY_MIB,'server_sha256':digest(a.server),'source_sha256':a.source_sha256,'navigation_sha256':a.navigation_sha256,'original_store_id':config['store_id'],'eager':a.eager,'actual_unmodified_dimos_dispatcher':True,'dimos_dispatcher_source_sha256':digest(source),'read_only_pose_query_did_not_send_goal':True,'unity_executed':bool(a.unity),'actual_dimos_goal_count':len(points),'goal_mapping':goal_mapping if a.unity else None,'synthetic_sdk_fixture':True,'physical_robot_connected':False,'physical_arrival_verified':False,'ephemeral_tokens_persisted':False}
        (a.output/'verification.json').write_text(json.dumps(report,indent=2)+'\n');result='passed'
    except BaseException as error:
        failure=repr(error).replace(token,'<redacted>');raise
    finally:
        for child in reversed(children):stop(child)
        trace_cleanup_error=None
        if control_trace:
            try:control_trace.close()
            except BaseException as error:trace_cleanup_error=repr(error).replace(token,'<redacted>');failure=trace_cleanup_error;result='failed'
        for thread in threads:thread.join(timeout=2)
        for unsubscribe in unsub:unsubscribe()
        if module is not None:module.stop()
        receipt={'result':result,'replay_memory_mib':REPLAY_MEMORY_MIB,'all_owned_children_reaped':all(c.poll()is not None for c in children),'owned_children':[{'pid':c.pid,'exit_code':c.returncode}for c in children],'control_trace_reaped':control_trace is None or not control_trace.thread.is_alive(),'dimos_stopped':module is not None,'no_robot_modules_started':True,'ephemeral_credentials_persisted':False,'error':failure}
        (a.output/'shutdown.json').write_text(json.dumps(receipt,indent=2)+'\n')
        if trace_cleanup_error:raise RuntimeError(trace_cleanup_error)
if __name__=='__main__':main()
