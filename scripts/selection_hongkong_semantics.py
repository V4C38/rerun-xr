#!/usr/bin/env python3
"""Build actual source-bound Hong Kong semantic knowledge outside Unity.

Decoded SQLite pose evidence is NOT mislabeled as a native frame-resolved
trajectory. Native pose-trajectory support and '/'-root adaptation remain absent.
"""
from pathlib import Path
import argparse
import hashlib
import json
import math
import sys
sys.path.insert(0,str(Path(__file__).resolve().parents[1]))
from assistant.semantic.package import canonical,digest,VerifiedPackage
from assistant.semantic.bundle import prepare_semantics,SemanticStore,_ref,_text,_coverage
from assistant.semantic.preparation_specialists import SpecialistRegistry
from assistant.semantic.mobile import export_recording


def motion_evidence(rows):
    """Preserve actual sample clocks; never synthesize an initial origin pose."""
    rows=sorted(rows,key=lambda row:row['timestamp_ns'])
    if len(rows)<2:raise ValueError('At least two recorded poses required')
    samples=[];previous=None
    for row in rows:
        if row['frame_id']!='world' or len(row['translation'])!=3 or len(row['quaternion_xyzw'])!=4:raise ValueError('Unknown pose frame/shape')
        if any(not math.isfinite(v) for v in row['translation']+row['quaternion_xyzw']):raise ValueError('Nonfinite pose')
        t=int(row['timestamp_ns']);x,y,z,w=row['quaternion_xyzw'];norm=math.sqrt(x*x+y*y+z*z+w*w)
        if norm<1e-12:raise ValueError('Invalid quaternion')
        x,y,z,w=[v/norm for v in (x,y,z,w)];yaw=math.atan2(2*(w*z+x*y),1-2*(y*y+z*z))
        if previous:
            dt=(t-previous['time'])/1e9
            if dt<=0:raise ValueError('Nonincreasing pose clocks')
            if dt<=.25:
                speed=math.dist(row['translation'],previous['xyz'])/dt
                delta=(yaw-previous['yaw']+math.pi)%(2*math.pi)-math.pi
                samples.append(dict(time=str(t),previous_time=str(previous['time']),speed_m_s=speed,yaw_rate_rad_s=delta/dt,source_row_ids=[previous['row_id'],row['row_id']]))
        previous=dict(time=t,xyz=row['translation'],yaw=yaw,row_id=row['row_id'])
    def intervals(field,predicate,duration):
        events=[];run=[]
        def finish():
            if run and (int(run[-1]['time'])-int(run[0]['previous_time']))/1e9>=duration:
                events.append(dict(start=run[0]['previous_time'],end=run[-1]['time'],source_row_ids=sorted({v for s in run for v in s['source_row_ids']}),sample_count=len(run)))
            run.clear()
        for row in samples:
            if run and row['previous_time']!=run[-1]['time']:finish()
            if predicate(row[field]):run.append(row)
            else:finish()
        finish();return events
    return dict(first_pose_time=str(rows[0]['timestamp_ns']),last_pose_time=str(rows[-1]['timestamp_ns']),samples=samples,low_speed_intervals=intervals('speed_m_s',lambda v:v<.1,.5),turn_intervals=intervals('yaw_rate_rad_s',lambda v:abs(v)>.35,.3),rules={'max_gap_seconds':.25,'low_speed_m_s':.1,'minimum_low_speed_seconds':.5,'turn_rate_rad_s':.35,'minimum_turn_seconds':.3},meaning='Thresholds on finite differences of recorded poses; no commanded velocity, collision, intent or stuck-cause evidence')


def prepare(source,package_path,provenance_path,gate_path,output):
    source,package_path,provenance_path,gate_path,output=map(Path,(source,package_path,provenance_path,gate_path,output))
    package=VerifiedPackage(package_path);provenance=json.loads(provenance_path.read_bytes());gate=json.loads(gate_path.read_bytes())
    actual=digest(source)
    if actual!=package.source_sha or actual!=provenance['output_sha256'] or actual!=gate.get('rrd_sha256') or gate.get('source_sha256')!=provenance['source_sha256'] or gate.get('result')!='passed' or gate.get('all_pose_components_float32_exact') is not True or gate.get('trajectory_has_no_future_rows') is not True:raise ValueError('Source/conversion/independent gate binding differs')
    rows=[r for r in provenance['row_evidence'] if r['stream']=='odom'];motion=motion_evidence(rows)
    timeline=next(t for t in package.timelines if t['name']=='recording');lo,hi=map(int,timeline['range'])
    if not lo<=int(motion['first_pose_time'])<=int(motion['last_pose_time'])<=hi:raise ValueError('Recorded pose interval escapes replay')
    identity=dict(source_sha256=actual,replay_manifest_sha256=package.identity,store_id=package.store_id)
    artifact=dict(format='rerun-xr-decoded-source-pose-evidence/1',binding=identity,original_sqlite_sha256=provenance['source_sha256'],source_provenance_sha256=digest(provenance_path),independent_gate_sha256=digest(gate_path),timeline='recording',source_frame='world',view_origin='world',native_trajectory_compatible=False,first_valid_pose_time=motion['first_pose_time'],poses=rows,motion=motion)
    class HongKong:
        name='hongkong_source_evidence'
        def prepare(self,context,input_artifact):
            db=context.database;refs=context.entity_refs
            robot=refs['/world/go2/body_axes'];prior=refs['/world/prior_map']
            for ref,names in [(robot,['Unitree Go2','Go2 robot','宇树 Go2','机器狗']), (prior,['Accumulated LiDAR map','prior-only map','累计激光雷达地图','先前扫描地图'])]:
                for name in names:
                    db.execute('INSERT OR IGNORE INTO aliases VALUES(?,?)',(ref,name));db.execute('INSERT INTO search_index VALUES(?,?)',(ref,name))
            target=context.staging/'assets/hongkong-source-poses.json';target.parent.mkdir(parents=True,exist_ok=True);target.write_bytes(canonical(artifact))
            evidence=_ref('sqlite_pose_evidence',actual,digest(target));db.execute('INSERT INTO evidence VALUES(?,?,?,?)',(evidence,'decoded_original_sqlite_pose_history',_text({'asset':'assets/hongkong-source-poses.json'}),_text(artifact)))
            for kind,english,chinese in [('low_speed_intervals','Low derived speed','低推导速度'),('turn_intervals','Turning from recorded poses','记录姿态中的转弯')]:
                for i,interval in enumerate(motion[kind]):
                    ref=_ref('motion_interval',actual,kind,interval['start'],interval['end'])
                    props=dict(interval,kind=kind,timeline='recording',provenance='deterministic_derivation',method=motion['rules'],source_evidence=evidence,causality_available=False)
                    db.execute('INSERT INTO evidence VALUES(?,?,?,?)',(ref,'derived_motion_interval',_text({'source_evidence':evidence}),_text(props)))
                    kr=_ref('knowledge',ref);db.execute('INSERT INTO knowledge VALUES(?,?,?,?,?,?)',(kr,kind+' '+str(i),english+' '+interval['start']+'..'+interval['end']+'; sampled pose threshold, not proof of being stuck.',chinese+' '+interval['start']+'..'+interval['end']+'；不是受困原因的证据。','https://github.com/dimensionalOS/dimos','deterministic_motion_interval'))
                    db.execute('INSERT INTO relations VALUES(?,?,?,?)',(robot,'has_motion_interval',ref,evidence))
            ref=_ref('knowledge',actual,'motion_scope')
            db.execute('INSERT INTO knowledge VALUES(?,?,?,?,?,?)',(ref,'hongkong_motion_scope','Speed is derived from recorded odometry. No cmd_vel is recorded; low speed alone cannot establish a stuck cause. The map uses only scans preceding the cursor.','速度由记录的里程计推导。没有 cmd_vel，低速无法证明受困原因。地图只使用游标之前的扫描。','https://github.com/dimensionalOS/dimos','source_limitations'))
            _coverage(db,'decoded_source_pose_history','available','Verified original SQLite LCM pose rows, exact original sample clocks; separate from native renderer frame resolver',[evidence])
            _coverage(db,'derived_motion_events','available','Threshold intervals with original source-row references; not physical cause classification')
            _coverage(db,'trajectory','unavailable','Configured native preparer has no pose-trajectory command and source view origin is world, not supported /; no shared validator weakened')
            _coverage(db,'motion_commands','unavailable','No recorded cmd_vel channel')
            _coverage(db,'camera_lidar_registration','unavailable','Recording-specific camera calibration unverified')
    registry=SpecialistRegistry((HongKong(),),revision='hongkong-original-sqlite-evidence/1')
    prepare_semantics(package.root,output,profile='generic',source_path=source,allow_preview=True,specialist_registry=registry,specialist_inputs={'hongkong_source_evidence':provenance_path})
    portable=output.with_name(output.name+'.local.json');mobile=export_recording(output,package.root,portable)
    with SemanticStore(output,package.root) as store:
        refs={r['path']:r['ref'] for r in store.db.execute('SELECT path,ref FROM objects')}
        checks={q:len(store.search(q)['matches']) for q in ['Go2','机器狗','Accumulated LiDAR map','累计激光雷达地图']}
        if not all(checks.values()):raise ValueError('Bilingual target search failed')
        evidence=[r['ref'] for r in store.db.execute("SELECT ref FROM evidence WHERE kind IN ('derived_motion_interval','decoded_original_sqlite_pose_history')")]
        for ref in evidence:store.inspect(ref)
        labels=[dict(names={'en':'Unitree Go2','zh':'宇树 Go2'},reference=refs['/world/go2/body_axes'],anchor={'space':'recording_root','source_view_origin':'world','frame':'world','target_entity':'/world/go2/body_axes','pose_entity':'/world/go2','mode':'original_transform_origin'},validity={'timeline':'recording','start':motion['first_pose_time'],'end':motion['last_pose_time']},review='source_identity_and_time_binding_verified',presentation_status='requires_runtime_anchor_binding'),dict(names={'en':'Accumulated LiDAR map','zh':'累计激光雷达地图'},reference=refs['/world/prior_map'],anchor={'space':'recording_root','source_view_origin':'world','frame':'world','target_entity':'/world/prior_map','mode':'source_geometry_bounds'},validity={'timeline':'recording','start':str(lo),'end':str(hi)},review='source_identity_and_time_binding_verified',presentation_status='requires_runtime_anchor_binding')]
        coverage=store.coverage()
    receipt=dict(binding=identity,semantic_revision=digest(output/'manifest.json'),portable=mobile,first_valid_robot_label_time=motion['first_pose_time'],pose_samples=len(rows),low_speed_intervals=len(motion['low_speed_intervals']),turn_intervals=len(motion['turn_intervals']),bilingual_search=checks,labels=labels,coverage=coverage,native_trajectory_compatible=False,distribution_cleared=False,application_modified=False)
    output.with_name(output.name+'.verification.json').write_bytes(canonical(receipt));return receipt


def main():
    p=argparse.ArgumentParser(description=__doc__)
    for name in ['source','package','provenance','gate','output']:p.add_argument('--'+name,required=True,type=Path)
    a=p.parse_args();print(json.dumps(prepare(a.source,a.package,a.provenance,a.gate,a.output),indent=2))
if __name__=='__main__':main()
