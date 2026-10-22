#!/usr/bin/env python3
"""Own a normal authenticated source-import host and one serial Unity acceptance run.
No robot endpoint, persistent token, global install or alternate runtime path is created.
"""
import argparse,hashlib,json,os,secrets,signal,socket,subprocess,threading,time,urllib.request
from pathlib import Path
MAX_LOG_BYTES=32*1024*1024

def digest(path):
    with Path(path).open('rb')as stream:return hashlib.file_digest(stream,'sha256').hexdigest()
def write(path,value):Path(path).write_text(json.dumps(value,indent=2)+'\n')
def port():
    with socket.socket()as listener:listener.bind(('127.0.0.1',0));return listener.getsockname()[1]
def stop(child):
    if child is None:return
    try:os.killpg(child.pid,signal.SIGTERM)
    except ProcessLookupError:pass
    try:child.wait(timeout=15)
    except subprocess.TimeoutExpired:
        try:os.killpg(child.pid,signal.SIGKILL)
        except ProcessLookupError:pass
        child.wait(timeout=5)

def launch(command,env,path,token,max_bytes,children,threads,failed,stats,cwd):
    child=subprocess.Popen(command,cwd=cwd,env=env,stdout=subprocess.PIPE,stderr=subprocess.STDOUT,start_new_session=True);children.append(child)
    stat={'path':str(path),'limit_bytes':max_bytes,'bytes':0,'complete':False};stats.append(stat)
    def drain():
        try:
            with Path(path).open('wb')as output:
                pending=bytearray()
                while True:
                    data=child.stdout.readline(65536)
                    if data:pending.extend(data)
                    if len(pending)>131072:failed.set();return
                    if data and not data.endswith(b'\n'):continue
                    safe=bytes(pending).replace(token.encode(),b'<redacted-ephemeral-token>');pending.clear()
                    if len(safe)>max_bytes-stat['bytes']:failed.set();return
                    output.write(safe);output.flush();stat['bytes']+=len(safe)
                    if not data:stat['complete']=True;return
        except BaseException:failed.set()
        finally:child.stdout.close()
    thread=threading.Thread(target=drain,daemon=True);thread.start();threads.append(thread);return child

def source_inventory(root):
    files=[root]if root.is_file()else sorted(p for p in root.rglob('*')if p.is_file())
    assert 0<len(files)<=4096,'Source file inventory admission exceeded'
    assert not any(p.is_symlink()for p in files),'No source symlink substitution'
    assert sum(p.stat().st_size for p in files)<=512*1024*1024,'Qualification source inventory exceeds512MiB'
    return {str(p.relative_to(root))if root.is_dir()else root.name:{'sha256':digest(p),'bytes':p.stat().st_size}for p in files}

def main():
    parser=argparse.ArgumentParser(description=__doc__)
    for name in ['server','source','reference','repo','output']:parser.add_argument('--'+name,type=Path,required=True)
    parser.add_argument('--kind',choices=['parquet','lerobot'],required=True)
    parser.add_argument('--version',choices=['v21_apple_storage','v30_apple_storage'],default='v21_apple_storage')
    a=parser.parse_args();a.server=a.server.resolve();a.source=a.source.resolve();a.reference=a.reference.resolve();a.repo=a.repo.resolve();a.output=a.output.absolute()
    assert a.server.is_file()and a.source.exists()and a.reference.is_file()and(a.repo/'scripts/dev').is_file(),'Missing executable/source/reference/repo'
    assert not a.output.exists(),'Fresh output directory required'
    reference=json.loads(a.reference.read_text());assert reference['authentic_robot_source']and reference['upstream_video_transcodes']and not reference['unmodified_camera_bitstream']
    raw=Path(reference['parquet']['path']).resolve();corpus=raw.parents[3];provenance=Path(reference['corpus_provenance']).resolve();assert digest(provenance)==reference['provenance_sha256'],'Original corpus provenance changed'
    if a.kind=='parquet':assert a.source==raw and digest(a.source)==reference['parquet']['sha256'],'Use the exact original PyArrow reference Parquet source'
    else:
        assert a.source==(corpus/a.version).resolve()and a.source.is_dir(),'Use the exact selected fixture directory'
        video=reference['videos'][a.version];assert Path(video['path']).resolve().is_relative_to(a.source)and digest(video['path'])==video['sha256'],'Original referenced corpus video changed'
    inventory=source_inventory(a.source);a.output.mkdir(parents=True);write(a.output/'source-inventory.json',inventory)
    helper=a.repo/'clients/unity/Assets/RerunXRUnityClient/Editor/SourceImportReplayVerification.cs';assert helper.is_file(),'Integrate the frozen Editor helper first'
    token=secrets.token_hex(32);hostport=port();url=f'ws://127.0.0.1:{hostport}/ws';started=time.monotonic();deadline=started+660;children=[];threads=[];logs=[];log_failed=threading.Event();result='failed';failure=None;host=None;unity=None
    method='RerunXR.Spikes.Editor.SourceImportReplayVerification.'+('RunParquet'if a.kind=='parquet'else'RunLeRobot')
    env=dict(os.environ,RERUN_XR_TOKEN=token,RERUN_XR_URL=url,RERUN_XR_SOURCE_IMPORT_OUTPUT=str(a.output/'presentation'),RERUN_XR_SOURCE_IMPORT_REFERENCE=str(a.reference),RERUN_XR_LEROBOT_VERSION=a.version,RERUN_XR_RESOURCE_CACHE_DIR=str(a.output/'cold-resource-cache'),RERUN_XR_BUILDS=os.environ.get('RERUN_XR_BUILDS',str(a.repo.parent.parent/'Builds')),RERUN_ANALYTICS_ENABLED='false')
    admission={'kind':a.kind,'version':a.version,'server':str(a.server),'server_sha256':digest(a.server),'source':str(a.source),'source_inventory_sha256':digest(a.output/'source-inventory.json'),'reference':str(a.reference),'reference_sha256':digest(a.reference),'provenance_sha256':digest(provenance),'editor_helper_sha256':digest(helper),'repo_head':subprocess.check_output(['git','-C',str(a.repo),'rev-parse','HEAD'],text=True).strip(),'endpoint':url,'method':method,'hard_deadline_seconds':720,'execution_deadline_seconds':660,'reserved_cleanup_seconds':60,'maximum_raw_log_bytes':MAX_LOG_BYTES,'replay_memory_mib':1024,'actual_original_robot_data':True,'upstream_fixture_video_transcodes':True,'unmodified_camera_bitstream':False,'credentials_persisted':False,'physical_headset_verified':False};write(a.output/'admission.json',admission)
    def interrupted(*_):raise InterruptedError('Owned source-import launcher interrupted')
    previous={sig:signal.signal(sig,interrupted)for sig in [signal.SIGTERM,signal.SIGINT]}
    try:
        command=[str(a.server),'open',str(a.source),'--bind',f'127.0.0.1:{hostport}','--status-bind','127.0.0.1:0','--no-discovery','--no-map-tiles','--replay-memory-mib','1024','--paging-cache',str(a.output/'paging-cache')]
        host=launch(command,env,a.output/'host.log',token,8*1024*1024,children,threads,log_failed,logs,a.repo)
        ready_deadline=min(deadline,time.monotonic()+120)
        while True:
            assert host.poll()is None,'Owned host exited during source open'
            assert not log_failed.is_set(),'Owned log bound exceeded'
            try:
                with urllib.request.urlopen(f'http://127.0.0.1:{hostport}/health',timeout=1)as response:
                    if response.status==200:break
            except OSError:pass
            if time.monotonic()>=ready_deadline:raise TimeoutError('Normal source host readiness exceeded120s')
            time.sleep(.1)
        # Token exists only in environment. Endpoint has neither token nor credentials.
        unity=launch([str(a.repo/'scripts/dev'),'unity','-batchmode','-buildTarget','Android','-burst-disable-compilation','-executeMethod',method,'-logFile','-','--rerun-xr-url',url],env,a.output/'unity.log',token,24*1024*1024,children,threads,log_failed,logs,a.repo)
        while unity.poll()is None:
            if time.monotonic()>=deadline:raise TimeoutError('Source-import execution exceeded660s (60s cleanup reserved)')
            if log_failed.is_set():raise RuntimeError('Owned log admission exceeded')
            assert host.poll()is None,'Source host exited during actual Unity proof'
            time.sleep(.1)
        assert unity.returncode==0,'Actual Unity helper failed; inspect bounded unity.log and presentation/verification.json'
        report=json.loads((a.output/'presentation/verification.json').read_text());assert report['result']=='passed'and report['kind']==a.kind,'Actual helper success receipt missing/mismatched'
        assert report['production_gpu_checks']>0 and report['production_pointer_checks']>=2 and report['reverse_repeated_seek']and report['production_hide_reopen'],'Actual GPU/input/reverse/restore proof incomplete'
        if a.kind=='parquet':assert report['exact_scalar_values']>0 and report['source_rowids_repeated']and report['bounded_table_cells']==60
        else:assert report['independent_native_video_frames']>=6 and report['selected_source_store'].split(':')[-1]=='episode_0'
        assert source_inventory(a.source)==inventory,'Original corpus changed during proof'
        assert digest(a.reference)==admission['reference_sha256']and digest(a.server)==admission['server_sha256'],'Admitted immutable source inputs changed'
        result='passed';write(a.output/'verification.json',{'result':result,**admission,'actual_helper_report_sha256':digest(a.output/'presentation/verification.json'),'seconds':time.monotonic()-started,'actual_unity_executed':True,'source_bytes_unchanged':True})
    except BaseException as error:
        failure=repr(error).replace(token,'<redacted>');write(a.output/'verification.json',{'result':'failed',**admission,'error':failure,'seconds':time.monotonic()-started});raise
    finally:
        for child in reversed(children):stop(child)
        for thread in threads:thread.join(timeout=3)
        for sig,handler in previous.items():signal.signal(sig,handler)
        shutdown={'result':result,'all_owned_children_reaped':all(c.poll()is not None for c in children),'owned_children':[{'pid':c.pid,'exit_code':c.returncode}for c in children],'pipe_drainers_finished':all(not t.is_alive()for t in threads),'logs':logs,'bounded_logs_failed':log_failed.is_set(),'tokens_persisted':False,'error':failure,'seconds':time.monotonic()-started};write(a.output/'shutdown.json',shutdown)
        assert shutdown['all_owned_children_reaped']and shutdown['pipe_drainers_finished'],'Owned cleanup incomplete'
        assert not log_failed.is_set(),'Bounded log collection failed'
if __name__=='__main__':main()
