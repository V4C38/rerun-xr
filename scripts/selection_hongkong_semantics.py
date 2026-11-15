#!/usr/bin/env python3
"""Build actual source-bound Hong Kong semantic knowledge outside Unity.

Decoded SQLite pose evidence is NOT mislabeled as a native frame-resolved
trajectory. A native trajectory provider for this '/world' view origin remains
unqualified; the independently decoded pose evidence stays available separately.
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


def camera_display_contract(provenance,gate):
    """Separate the converter's display projection from measured RGB poses."""
    display=provenance.get('camera_display',{})
    if (display.get('projection_source')!='authored display, not measured source calibration'
            or display.get('calibrated_registration') is not False
            or display.get('focal_length_px')!=[931,931]
            or display.get('principal_point_px')!=[640,360]
            or display.get('resolution_px')!=[1280,720]
            or display.get('image_plane_distance')!=1.8
            or gate.get('all_rgb_optical_poses_float32_exact') is not True):
        raise ValueError('Hong Kong authored camera display contract differs')
    return dict(display,projection_provenance='authored_presentation',
                source_camera_intrinsics_available=False,
                measured_camera_lidar_registration_available=False,
                rgb_optical_poses_recorded=True,
                focal_length_is_recorded_calibration=False,
                meaning='931 px focal length and 1.8 m image-plane distance are authored display settings, not recorded calibration. Only the RGB optical poses are verified original measurements.')


def import_camera_display(context,source_sha,contract,source_evidence):
    db=context.database;refs=context.entity_refs
    evidence=_ref('authored_camera_display',source_sha)
    db.execute('INSERT INTO evidence VALUES(?,?,?,?)',(evidence,'authored_presentation_camera_projection',_text({'source_evidence':source_evidence}),_text(contract)))
    for path in ('/world/go2_camera','/world/go2_camera/image'):
        if path not in refs:raise ValueError('Hong Kong recorded optical camera entity missing')
        ref=refs[path];row=db.execute('SELECT properties FROM objects WHERE ref=?',(ref,)).fetchone()
        properties=json.loads(row[0]);properties['camera_projection_provenance']=contract
        db.execute('UPDATE objects SET properties=? WHERE ref=?',(_text(properties),ref))
        db.execute('INSERT INTO relations VALUES(?,?,?,?)',(ref,'has_authored_display_projection',evidence,source_evidence))
        for name in ('Authored camera projection','931 px authored focal length','1.8 m display image plane','作者设定的相机投影','931 像素展示焦距'):
            db.execute('INSERT OR IGNORE INTO aliases VALUES(?,?)',(ref,name));db.execute('INSERT INTO search_index VALUES(?,?)',(ref,name))
    concept=_ref('knowledge',source_sha,'camera_display_calibration')
    db.execute('INSERT INTO knowledge VALUES(?,?,?,?,?,?)',(concept,'hongkong_camera_display_calibration',
        'Is 931 recorded camera calibration? No. The 931 px focal length and 1.8 m image-plane distance are authored presentation settings. Original camera intrinsics and camera–LiDAR registration are unavailable. Original RGB optical poses are recorded and verified; a Pinhole component in this converted RRD does not establish measured calibration.',
        '931 是记录的相机标定吗？不是。931 像素焦距和 1.8 米图像平面距离是作者设定的展示参数。没有原始相机内参或相机与激光雷达的配准。原始 RGB 光学位姿已记录并验证；转换后 RRD 中的 Pinhole 组件不代表实测标定。',
        'https://github.com/dimensionalOS/dimos','authored_presentation_source_limitations'))
    _coverage(db,'authored_camera_projection','available','Authored 931 px / 1.8 m display projection; not a measured sensor capability',[evidence])
    _coverage(db,'recorded_rgb_optical_poses','available','Exact original RGB-row optical poses independently verified',[source_evidence])
    _coverage(db,'camera_intrinsics','unavailable','Source camera intrinsics were not recorded; 931 px is authored display focal length',[evidence])
    _coverage(db,'camera_lidar_registration','unavailable','Measured camera–LiDAR registration is unverified; the authored Pinhole is presentation only',[evidence])
    return evidence


def presentation_facts(provenance,gate,displayed_trajectory):
    """Source-bound display derivations are not original sensor measurements."""
    required=('all_source_timestamps_exact','all_original_xyz_exact','all_pose_components_float32_exact',
              'authored_wire_box_verified','trajectory_excerpt_only','trajectory_floor_coverage_verified','prior_map_grayscale_verified')
    if any(gate.get(key) is not True for key in required):raise ValueError('Hong Kong presentation evidence gate differs')
    proxy=provenance.get('authored_robot_proxy',{});raster=provenance.get('trajectory_coverage',{})
    if proxy.get('entity')!='/world/go2/authored_wire_box' or proxy.get('half_size_m')!=[.35,.16,.14]:raise ValueError('Authored robot proxy contract differs')
    if any(raster.get(k)!=v for k,v in {'cell_m':.1,'floor_z':-.1,'floor_tolerance_m':.075,'max_gap_m':.3}.items()):raise ValueError('Source floor raster contract differs')
    if not isinstance(raster.get('cells_sha256'),str) or len(raster['cells_sha256'])!=64:raise ValueError('Source floor raster identity missing')
    streams={}
    for stream in ('lidar','color_image','odom'):
        rows=sorted((r for r in provenance['row_evidence'] if r['stream']==stream),key=lambda r:r['timestamp_ns'])
        times=[r['timestamp_ns'] for r in rows]
        if not times or any(type(t) is not int for t in times) or any(b<=a for a,b in zip(times,times[1:])):raise ValueError('Original stream clocks must be strictly increasing')
        gaps=[dict(start=str(a),end=str(b),gap_ticks=str(b-a)) for a,b in zip(times,times[1:]) if b-a>250_000_000]
        streams[stream]=dict(sample_count=len(times),first_sample=str(times[0]),last_sample=str(times[-1]),
            largest_gap_ticks=str(max((b-a for a,b in zip(times,times[1:])),default=0)),gaps_over_250ms=gaps,
            provenance='original_recorded_rows',samples_synthesized=False,
            meaning='Observed original clocks; no expected scan cadence or cause of gaps is asserted')
    sizes=displayed_trajectory.get('strip_vertex_counts')
    if not isinstance(sizes,list) or any(type(n) is not int or n<2 for n in sizes) or sum(sizes)>streams['odom']['sample_count']:raise ValueError('Displayed trajectory evidence differs')
    return dict(schema=1,timeline='recording',
        authored_robot_proxy=dict(entity_path=proxy['entity'],provenance='authored_presentation',
            half_sizes_m=proxy['half_size_m'],display_dimensions_m=[.7,.32,.28],measurement_eligible=False,
            physical_robot_dimensions_measured=False,pose_source='original_recorded_odometry',
            valid_from=streams['odom']['first_sample'],valid_until=streams['odom']['last_sample'],
            meaning='Authored wire-box illustration following the original robot pose; dimensions are display parameters, not measured robot dimensions'),
        trajectory_display=dict(provenance='deterministic_display_derivation',source_pose_samples=streams['odom']['sample_count'],
            pre_excerpt_trajectory_displayed=False,strip_vertex_counts=sizes,displayed_vertices=sum(sizes),
            unsupported_floor_segments='omitted; separate strips are never connected across unsupported floor cells',
            floor_coverage=dict(raster,provenance='source_bound_authored_floor_raster',convex_hull_filling=False),
            meaning='The visible trail is clipped to prior-map floor coverage. An absent trail segment does not establish missing LiDAR scans; original odometry remains available separately'),
        recorded_stream_availability=streams,
        authored_display_geometry=dict(provenance='authored_presentation',measurement_eligible=False,
            point_radii_m={'/world/prior_map':.025,'/world/instantaneous_lidar':.03},
            body_axes=dict(entity_path='/world/go2/body_axes',vectors_m=[[.5,0,0],[0,.3,0],[0,0,.3]],radius_m=.025),
            meaning='Point radii and body-axis vectors/radius are authored rendering parameters, not measured robot dimensions or sensor uncertainty. Original point XYZ and recorded poses retain their separate source-measurement provenance'),
        display_colors=dict(prior_map='fixed source-height dark-to-light grayscale',live_lidar='fixed source-height Turbo',camera_rgb_projection=False))


def displayed_trajectory_evidence(source):
    from rerun.chunk import RrdReader
    last_time=None;strips=None
    for chunk in RrdReader(source).stream().filter(content=['/world/recorded_trajectory'],has_timeline='recording'):
        batch=chunk.to_record_batch()
        if 'LineStrips3D:strips' not in batch.schema.names:continue
        times=batch.column('recording').cast('int64').to_pylist()
        for i,time in enumerate(times):
            if last_time is None or time>last_time:last_time=time;strips=batch.column('LineStrips3D:strips')[i].as_py()
    if strips is None:raise ValueError('Displayed excerpt trajectory missing')
    return dict(final_sample=str(last_time),strip_vertex_counts=[len(strip) for strip in strips])


def import_presentation_facts(context,source_sha,facts,source_evidence):
    db=context.database;refs=context.entity_refs
    evidence=_ref('hongkong_presentation',source_sha)
    db.execute('INSERT INTO evidence VALUES(?,?,?,?)',(evidence,'source_bound_authored_presentation',_text({'source_evidence':source_evidence}),_text(facts)))
    entries=[('/world/go2/authored_wire_box','authored_robot_proxy','Authored robot wire-box proxy','作者绘制的机器人线框代理'),
             ('/world/recorded_trajectory','trajectory_display','Floor-coverage clipped display trail','按地面覆盖裁剪的展示轨迹')]
    for path,key,en,zh in entries:
        if path not in refs:raise ValueError('Authored presentation entity missing')
        ref=refs[path];row=db.execute('SELECT properties FROM objects WHERE ref=?',(ref,)).fetchone();properties=json.loads(row[0])
        properties['presentation_provenance']=facts[key]
        if key=='authored_robot_proxy':properties['measurement_eligible']=False
        db.execute('UPDATE objects SET properties=? WHERE ref=?',(_text(properties),ref))
        db.execute('INSERT INTO relations VALUES(?,?,?,?)',(ref,'has_authored_presentation_evidence',evidence,source_evidence))
        for alias in (en,zh):db.execute('INSERT OR IGNORE INTO aliases VALUES(?,?)',(ref,alias));db.execute('INSERT INTO search_index VALUES(?,?)',(ref,alias))
    geometry=facts['authored_display_geometry']
    for path in ('/world/prior_map','/world/instantaneous_lidar','/world/go2/body_axes'):
        if path not in refs:continue
        ref=refs[path];row=db.execute('SELECT properties FROM objects WHERE ref=?',(ref,)).fetchone();properties=json.loads(row[0])
        # Style parameters are authored; do not disqualify original point XYZ or poses.
        properties['authored_display_geometry']=geometry
        db.execute('UPDATE objects SET properties=? WHERE ref=?',(_text(properties),ref))
        db.execute('INSERT INTO relations VALUES(?,?,?,?)',(ref,'has_authored_display_style',evidence,source_evidence))
    ref=_ref('knowledge',source_sha,'display_provenance')
    db.execute('INSERT INTO knowledge VALUES(?,?,?,?,?,?)',(ref,'hongkong_display_provenance',
        'The robot wire box is an authored illustration, not measured robot geometry. Its 0.70 × 0.32 × 0.28 m display dimensions must not be reported as measured robot dimensions. The prior map uses grayscale and authored 0.025 m point radii; live LiDAR uses a source-height Turbo ramp and authored 0.03 m point radii. The authored body axes are [0.5,0,0], [0,0.3,0], [0,0,0.3] m with 0.025 m display radius. These rendering parameters are not measured robot dimensions or sensor uncertainty; original XYZ and recorded poses retain their separate measurement provenance. The visible trail uses excerpt-only original odometry clipped by a 0.10 m source-floor raster (source Z=-0.10 ±0.075 m), closing at most 0.30 m row/column gaps without a convex hull. Unsupported segments are omitted and separate strips remain disconnected. An absent display trail is not evidence of missing scans. Recorded LiDAR, camera and odometry clock availability is a separate source-bound inventory.',
        '机器人线框是作者绘制的示意代理，不是实测机器人几何。0.70 × 0.32 × 0.28 米是展示尺寸，不能称为实测机器人尺寸。先前地图使用灰度及作者设定的 0.025 米点半径；实时激光雷达使用按源高度编码的 Turbo 色带及 0.03 米点半径。作者绘制的机身坐标轴向量为 [0.5,0,0]、[0,0.3,0]、[0,0,0.3] 米，展示半径为 0.025 米。这些是渲染参数，不是实测机器人尺寸或传感器不确定度；原始 XYZ 与记录姿态保留独立的测量来源。可见轨迹仅使用片段内的原始里程计，并按 0.10 米地面栅格裁剪（源 Z=-0.10 ±0.075 米），最多闭合 0.30 米行列间隙，不填充凸包。不支持的片段被省略，各段不相连。缺少展示轨迹不代表缺少扫描。激光雷达、相机与里程计的记录时钟可用性是独立的源绑定清单。',
        'https://github.com/dimensionalOS/dimos','authored_presentation_source_limitations'))
    _coverage(db,'authored_robot_proxy','available','Authored display dimensions only; not measured robot dimensions',[evidence])
    _coverage(db,'display_trajectory_floor_coverage','available','Source-bound floor raster and separate excerpt-only strips; not a complete motion trace',[evidence])
    _coverage(db,'recorded_stream_availability','available','Exact original row counts and clocks, independent of display floor coverage and profiles',[evidence])
    return evidence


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
    rows=[r for r in provenance['row_evidence'] if r['stream']=='odom'];motion=motion_evidence(rows);camera_contract=camera_display_contract(provenance,gate)
    facts=presentation_facts(provenance,gate,displayed_trajectory_evidence(source))
    timeline=next(t for t in package.timelines if t['name']=='recording');lo,hi=map(int,timeline['range'])
    if not lo<=int(motion['first_pose_time'])<=int(motion['last_pose_time'])<=hi:raise ValueError('Recorded pose interval escapes replay')
    identity=dict(source_sha256=actual,replay_manifest_sha256=package.identity,store_id=package.store_id)
    artifact=dict(format='rerun-xr-decoded-source-pose-evidence/1',binding=identity,original_sqlite_sha256=provenance['source_sha256'],source_provenance_sha256=digest(provenance_path),independent_gate_sha256=digest(gate_path),timeline='recording',source_frame='world',view_origin='world',native_trajectory_compatible=False,first_valid_pose_time=motion['first_pose_time'],poses=rows,motion=motion,camera_display=camera_contract)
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
            import_camera_display(context,actual,camera_contract,evidence)
            import_presentation_facts(context,actual,facts,evidence)
            for kind,english,chinese in [('low_speed_intervals','Low derived speed','低推导速度'),('turn_intervals','Turning from recorded poses','记录姿态中的转弯')]:
                for i,interval in enumerate(motion[kind]):
                    ref=_ref('motion_interval',actual,kind,interval['start'],interval['end'])
                    props=dict(interval,kind=kind,timeline='recording',provenance='deterministic_derivation',method=motion['rules'],source_evidence=evidence,causality_available=False)
                    db.execute('INSERT INTO evidence VALUES(?,?,?,?)',(ref,'derived_motion_interval',_text({'source_evidence':evidence}),_text(props)))
                    kr=_ref('knowledge',ref);db.execute('INSERT INTO knowledge VALUES(?,?,?,?,?,?)',(kr,kind+' '+str(i),english+' '+interval['start']+'..'+interval['end']+'; sampled pose threshold, not proof of being stuck.',chinese+' '+interval['start']+'..'+interval['end']+'；不是受困原因的证据。','https://github.com/dimensionalOS/dimos','deterministic_motion_interval'))
                    db.execute('INSERT INTO relations VALUES(?,?,?,?)',(robot,'has_motion_interval',ref,evidence))
            ref=_ref('knowledge',actual,'motion_scope')
            db.execute('INSERT INTO knowledge VALUES(?,?,?,?,?,?)',(ref,'hongkong_motion_scope','Speed is derived from recorded odometry. No cmd_vel is recorded; low speed alone cannot establish a stuck cause. The map uses only scans preceding the cursor. The camera image uses its original recorded optical pose; its display projection is authored because source intrinsics are absent. LiDAR colors encode source height, not camera RGB.','速度由记录的里程计推导。没有 cmd_vel，低速无法证明受困原因。地图只使用游标之前的扫描。相机使用其原始记录的光学位姿；源内参缺失，因此显示投影由展示作者设定。激光雷达颜色编码源高度，不是相机 RGB。','https://github.com/dimensionalOS/dimos','source_limitations'))
            _coverage(db,'decoded_source_pose_history','available','Verified original SQLite LCM pose rows, exact original sample clocks; separate from native renderer frame resolver',[evidence])
            _coverage(db,'derived_motion_events','available','Threshold intervals with original source-row references; not physical cause classification')
            _coverage(db,'trajectory','unavailable','No qualified native pose-trajectory adapter for this /world-origin recording; decoded original SQLite pose history is available separately; no shared validator weakened')
            _coverage(db,'motion_commands','unavailable','No recorded cmd_vel channel')
    registry=SpecialistRegistry((HongKong(),),revision='hongkong-original-sqlite-evidence/4')
    prepare_semantics(package.root,output,profile='generic',source_path=source,allow_preview=True,specialist_registry=registry,specialist_inputs={'hongkong_source_evidence':provenance_path})
    output.with_name(output.name+'.source-facts.json').write_bytes(canonical(dict(facts,binding=identity)))
    portable=output.with_name(output.name+'.local.json');mobile=export_recording(output,package.root,portable)
    with SemanticStore(output,package.root) as store:
        refs={r['path']:r['ref'] for r in store.db.execute('SELECT path,ref FROM objects')}
        checks={q:len(store.search(q)['matches']) for q in ['Go2','机器狗','Accumulated LiDAR map','累计激光雷达地图']}
        if not all(checks.values()):raise ValueError('Bilingual target search failed')
        evidence=[r['ref'] for r in store.db.execute("SELECT ref FROM evidence WHERE kind IN ('derived_motion_interval','decoded_original_sqlite_pose_history')")]
        for ref in evidence:store.inspect(ref)
        labels=[dict(names={'en':'Unitree Go2','zh':'宇树 Go2'},reference=refs['/world/go2/body_axes'],anchor={'space':'recording_root','source_view_origin':'world','frame':'world','target_entity':'/world/go2/body_axes','pose_entity':'/world/go2','mode':'original_transform_origin'},validity={'timeline':'recording','start':motion['first_pose_time'],'end':motion['last_pose_time']},review='source_identity_and_time_binding_verified',presentation_status='requires_runtime_anchor_binding')]
        coverage=store.coverage()
    receipt=dict(binding=identity,semantic_revision=digest(output/'manifest.json'),portable=mobile,first_valid_robot_label_time=motion['first_pose_time'],pose_samples=len(rows),low_speed_intervals=len(motion['low_speed_intervals']),turn_intervals=len(motion['turn_intervals']),bilingual_search=checks,labels=labels,coverage=coverage,native_trajectory_compatible=False,presentation_facts=facts,rights_qualification='Separate source-bound rights ledger; not established by semantic preparation',application_modified=False)
    output.with_name(output.name+'.verification.json').write_bytes(canonical(receipt));return receipt


def main():
    p=argparse.ArgumentParser(description=__doc__)
    for name in ['source','package','provenance','gate','output']:p.add_argument('--'+name,required=True,type=Path)
    a=p.parse_args();print(json.dumps(prepare(a.source,a.package,a.provenance,a.gate,a.output),indent=2))
if __name__=='__main__':main()
