#!/usr/bin/env python3
"""Write a hash-bound, held nuScenes export recipe; run only via the separate verb.

`plan` writes the external profile/receipt without launching a native process.
`run` is for the parent's serialized export queue after its storage hold ends.
"""
from __future__ import annotations
import argparse
from collections import Counter
import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import time

ROOT=Path(__file__).resolve().parents[1]
BUILDS=Path('/Volumes/M2_EXT_1/Development/Builds/recording-corrections')
SOURCE_SHA='92603b3a6507141af3e9de1bbf8779efcb574ae07f849d1eec37888adc49b4e5'
START=1532402927647951000
END=1532402946797517000
STORE_ID='Recording:rerun_xr_nuscenes_scene-0061:a7505fb4c4ee44e192f4c9a4874680bc'
HISTORY_FILES=('server/crates/rerun-xr-server/src/recorded_history.rs','server/crates/rerun_xr_ingest/src/blueprint/history.rs')
CAMERAS=('CAM_FRONT_LEFT','CAM_FRONT','CAM_FRONT_RIGHT','CAM_BACK_RIGHT','CAM_BACK','CAM_BACK_LEFT')

def sha(path):
    with Path(path).open('rb') as stream: return hashlib.file_digest(stream,'sha256').hexdigest()

def read(path): return json.loads(Path(path).read_text())

def write(path,value):
    path=Path(path); path.parent.mkdir(parents=True,exist_ok=True)
    pending=path.with_name(path.name+'.part'); pending.write_text(json.dumps(value,indent=2,allow_nan=False)+'\n'); pending.replace(path)

def command_sha(command): return hashlib.sha256(json.dumps(command,separators=(',',':')).encode()).hexdigest()

def profile():
    value=read(ROOT/'profiles/pico-replay-v1.json')
    value['name']='nuscenes-0061-full-span-causal-lidar-and-six-cameras'
    value['rates'].update(points=10,images=10,transforms=30)
    value['budgets'].update(max_points=500000,max_image_px=640*360)
    value['selected_views']=None
    return value

def plan(builds=BUILDS,preparer=None,preparer_qualification=None,verify_reference=False):
    builds=Path(builds); base=builds/'nuscenes'; source=base/'source.rrd'; provenance=base/'source.provenance.json'; fidelity=base/'fidelity.json'
    if (base/'native-invocation.json').is_file() and read(base/'native-invocation.json').get('export_started'):
        raise ValueError('Preserve the started export receipt and profile; do not re-plan an active/completed export')
    metadata=read(provenance); proof=read(fidelity)
    if sha(source)!=SOURCE_SHA or metadata.get('rrd_sha256')!=SOURCE_SHA or proof.get('rrd_sha256')!=SOURCE_SHA or proof.get('result')!='passed': raise ValueError('Qualified original nuScenes source binding differs')
    if metadata['source_start_us']*1000!=START or metadata['source_end_us']*1000!=END or metadata['timeline']!='timestamp': raise ValueError('Original source clock/bounds differ')
    acquisition=base/'acquisition.json'
    if metadata['source_acquisition_sha256']!=sha(acquisition) or proof['source_acquisition_sha256']!=sha(acquisition) or not read(acquisition)['complete']: raise ValueError('Original acquisition qualification differs')
    qualified_path=builds/'hocap/qualified-native-source.json'; qualified=read(qualified_path)
    executable='__PARENT_QUALIFIED_RELEASE_PREPARER_REQUIRED__'; preparer_sha=None; qualification_path=None; qualification_sha=None
    if preparer is not None:
        if preparer_qualification is None: raise ValueError('Parent-qualified helper requires its qualification receipt')
        executable=str(Path(preparer).resolve()); preparer_sha=sha(executable)
        qualification_path=str(Path(preparer_qualification).resolve()); qualification_sha=sha(qualification_path)
    qualified_files={row['path']:row['sha256'] for row in qualified['files']}; backend={}
    for name in HISTORY_FILES:
        actual=sha(ROOT/name)
        if actual!=qualified_files.get(name): raise ValueError('Full-history blob reuse fixes differ from qualified native inputs')
        backend[name]=actual
    profile_path=base/'profile.json'; write(profile_path,profile())
    command=[executable,'export','--file',str(source),'--profile',str(profile_path),'--output',str(base/'prepared'),'--cache',str(base/'cache'),'--scratch',str(base/'scratch'),'--store',STORE_ID,'--timeline','timestamp','--start',str(START),'--end',str(END),'--memory-mib','2048','--chunk-mib','64','--allow-diagnostics']
    if verify_reference: command.extend(['--verify-reference','--random-probes','32','--verification-seed','17'])
    camera_counts=dict(Counter(row['channel'] for row in metadata['cameras'])); radar_counts=dict(Counter(row['channel'] for row in metadata['radars']))
    if set(camera_counts)!=set(CAMERAS) or proof['peak_history_points']>400000: raise ValueError('Source camera/history provider qualification differs')
    value=dict(schema=1,id='nuscenes',status='HOLD: plan only; parent must pin qualified release helper and release serialized storage queue',export_started=False,preparer_pending=preparer is None,command=command,command_sha256=command_sha(command),source_sha256=SOURCE_SHA,source_provenance_sha256=sha(provenance),source_gate=str(fidelity),source_gate_sha256=sha(fidelity),source_acquisition_sha256=sha(acquisition),profile_sha256=sha(profile_path),preparer_sha256=preparer_sha,preparer_qualification=qualification_path,preparer_qualification_sha256=qualification_sha,qualified_native_source_inputs_sha256=qualified['source_inputs_sha256'],backend_inputs=backend,recheckpoint_destination=str(builds/'packages/nuscenes'),minimum_free_bytes=33*1024**3,expected=dict(timeline='timestamp',start=str(START),end=str(END),duration_seconds=(END-START)/1e9,source_observed_frames=dict(lidar=len(metadata['frames']),cameras=camera_counts,radars=radar_counts),source_static_history_peak_points=proof['peak_history_points'],profile_points_budget=500000,history_seconds=1,history_static_path='/world/lidar/static',live_moving_path='/world/lidar/moving',ego_pose_path='/world/ego',camera_frusta=[f'/world/cameras/{name}/image' for name in CAMERAS],camera_resolution=[640,360],camera_image_plane_distance_m=5,default_rgb_panels=list(CAMERAS[:3]),default_view_count=4,point_palette='matplotlib turbo_r, source sensor distance3–75m',additional_providers=['publisher ego Transform3D','publisher object Boxes3D and identities','five radar Points3D and compensated velocity metadata'],delivery_counts='Source counts are actual RRD observations; native delivery remains subject to the frozen class rates and reference verification',required_post_export=['metadata/report.json reference_verified=true','source SHA and exact selected timeline/bounds retained','causal history uses stable source-row blob IDs without full-quota thinning','six calibrated image frusta and three default RGB panels','independent complete-frame static+moving union and <=500k point admission','recheckpoint into final packages/nuscenes before anchor sidecar/materialization']))
    value.update(store_id=STORE_ID,verify_reference=verify_reference,reference_status='requested-in-export' if verify_reference else 'deferred-until-full-integration; use standalone source-reference verifier',minimum_free_bytes=31*1024**3,artifact_budget_bytes=1024**3,incremental_estimate=dict(native_package_bytes=[200_000_000,300_000_000],scratch_and_cache_bytes=[500_000_000,700_000_000],status='estimate only; one GiB hard incremental monitor controls this slot'))
    value['expected']['required_post_export'][0]='deferred external source-reference receipt bound to immutable source/package/profile/tool; generation report remains reference_verified=false'
    path=base/'native-invocation.json'; write(path,value); return value

def artifact_bytes(paths):
    total=0
    expanded=list(paths)
    if paths:
        expanded.extend(paths[0].parent.glob('.replay-export-*'))
    for root in expanded:
        if not root.exists(): continue
        for path in root.rglob('*'):
            try:
                if path.is_file(): total+=path.stat().st_size
            except FileNotFoundError:
                pass  # The owned exporter atomically renames spool files.
    return total

def owned_unlinked_bytes(pid):
    """Observe only this owned helper's unlinked regular files, once per inode."""
    try:
        result=subprocess.run(['lsof','-nP','-a','-p',str(pid),'+L1','-FfDits'],capture_output=True,text=True,timeout=5)
    except (OSError,subprocess.TimeoutExpired):
        return None
    if result.returncode not in (0,1) or result.stderr.strip(): return None
    records={}; current={}
    def append():
        if current.get('t')=='REG' and current.get('s','').isdigit() and 'i' in current:
            records[(current.get('D'),current['i'])]=int(current['s'])
    for line in result.stdout.splitlines():
        if not line: continue
        if line[0]=='f': append(); current={}
        elif line[0] in ('D','i','t','s'): current[line[0]]=line[1:]
    append()
    return sum(records.values())

def run(receipt):
    receipt=Path(receipt); value=read(receipt); command=value['command']
    if value.get('preparer_pending'): raise ValueError('Parent-qualified release helper is still pending; re-plan with --preparer and --preparer-qualification')
    if value.get('export_started') or command_sha(command)!=value['command_sha256']: raise ValueError('Queued export was already started or command changed')
    for flag,key in [('--file','source_sha256'),('--profile','profile_sha256')]:
        if sha(command[command.index(flag)+1])!=value[key]: raise ValueError('Queued source/profile changed')
    source=Path(command[command.index('--file')+1])
    if sha(source.with_suffix('.provenance.json'))!=value['source_provenance_sha256'] or sha(source.parent/'acquisition.json')!=value['source_acquisition_sha256']: raise ValueError('Queued original source evidence changed')
    if sha(command[0])!=value['preparer_sha256'] or sha(value['preparer_qualification'])!=value['preparer_qualification_sha256'] or sha(value['source_gate'])!=value['source_gate_sha256']: raise ValueError('Queued native/source qualification changed')
    for name,expected in value['backend_inputs'].items():
        if sha(ROOT/name)!=expected: raise ValueError('Qualified history implementation changed')
    destination=Path(command[command.index('--output')+1])
    if destination.exists(): raise ValueError('Preserve the existing native output; choose an explicitly retired/unused destination')
    if shutil.disk_usage(receipt.parent).free<value['minimum_free_bytes']: raise ValueError('Native export remains held: one GiB slot requires at least31GiB free')
    owned=[Path(command[command.index(flag)+1]) for flag in ('--output','--cache','--scratch')]
    baseline=artifact_bytes(owned)
    free_before=shutil.disk_usage(receipt.parent).free
    observations=dict(free_before_bytes=free_before,minimum_free_bytes=free_before,peak_visible_growth_bytes=0,peak_owned_unlinked_bytes=None,peak_visible_plus_unlinked_bytes=None,accounting='Filesystem changes may include other builds; owned unlinked sizes are lsof observations, not inferred from directory totals')
    value.update(status='running',export_started=True); write(receipt,value)
    limit_error=None
    with (receipt.parent/'native-prepare.log').open('wb') as log:
        process=subprocess.Popen(command,stdout=log,stderr=subprocess.STDOUT)
        value['process_id']=process.pid; write(receipt,value)
        next_observation=0.
        while process.poll() is None:
            growth=artifact_bytes(owned)-baseline
            free=shutil.disk_usage(receipt.parent).free
            observations['minimum_free_bytes']=min(observations['minimum_free_bytes'],free)
            observations['peak_visible_growth_bytes']=max(observations['peak_visible_growth_bytes'],growth)
            if time.monotonic()>=next_observation:
                unlinked=owned_unlinked_bytes(process.pid); next_observation=time.monotonic()+10
                if unlinked is not None:
                    observations['peak_owned_unlinked_bytes']=max(observations['peak_owned_unlinked_bytes'] or 0,unlinked)
                    observations['peak_visible_plus_unlinked_bytes']=max(observations['peak_visible_plus_unlinked_bytes'] or 0,growth+unlinked)
                write(receipt.parent/'native-space-live.json',dict(observations,process_id=process.pid,current_visible_growth_bytes=growth,current_owned_unlinked_bytes=unlinked,current_free_bytes=free))
            if growth>value['artifact_budget_bytes'] or free<30*1024**3:
                limit_error='Native export exceeded its one GiB incremental slot or30GiB reserve'; process.terminate()
                try: process.wait(timeout=20)
                except subprocess.TimeoutExpired: process.kill(); process.wait()
                break
            time.sleep(2)
        returncode=process.wait()
    observations.update(free_after_bytes=shutil.disk_usage(receipt.parent).free,maximum_observed_filesystem_decline_bytes=max(0,free_before-observations['minimum_free_bytes']))
    value.update(status='native-generation-complete' if returncode==0 else 'native-export-failed',returncode=returncode,artifact_growth_bytes=artifact_bytes(owned)-baseline,storage_observations=observations)
    if limit_error: value['storage_stop_reason']=limit_error
    write(receipt,value)
    if returncode: raise RuntimeError('Native export failed; preserve native-prepare.log and partial output')
    report=read(destination/'metadata/report.json')
    if value['verify_reference'] and report.get('reference_verified') is not True:
        value['status']='native-reference-qualification-missing'; write(receipt,value)
        raise ValueError('Native export did not establish source-reference qualification')
    value.update(status='native-reference-qualified' if report.get('reference_verified') is True else 'native-generation-complete-reference-deferred',native_manifest_sha256=sha(destination/'manifest.json'),native_report_sha256=sha(destination/'metadata/report.json'))
    write(receipt,value)
    return value

def main():
    parser=argparse.ArgumentParser(description=__doc__); sub=parser.add_subparsers(dest='command',required=True)
    p=sub.add_parser('plan'); p.add_argument('--builds',type=Path,default=BUILDS); p.add_argument('--preparer',type=Path); p.add_argument('--preparer-qualification',type=Path); p.add_argument('--verify-reference',action='store_true')
    p=sub.add_parser('run'); p.add_argument('--receipt',type=Path,default=BUILDS/'nuscenes/native-invocation.json')
    args=parser.parse_args(); value=plan(args.builds,args.preparer,args.preparer_qualification,args.verify_reference) if args.command=='plan' else run(args.receipt)
    print(json.dumps({key:value[key] for key in ('status','command_sha256','profile_sha256','source_sha256')},indent=2))

if __name__=='__main__': main()
