#!/usr/bin/env python3
"""Compile source-bound MASt3R preview knowledge without metric/rights claims."""
from pathlib import Path
import argparse,json,sys
sys.path.insert(0,str(Path(__file__).resolve().parents[1]))
from assistant.semantic.package import VerifiedPackage,canonical,digest
from assistant.semantic.bundle import prepare_semantics,SemanticStore,_ref,_text,_coverage
from assistant.semantic.preparation_specialists import SpecialistRegistry
from assistant.semantic.mobile import export_recording

def prepare(source,package_path,output):
    source,package_path,output=map(Path,(source,package_path,output));package=VerifiedPackage(package_path)
    if digest(source)!=package.source_sha:raise ValueError('Source/package mismatch')
    t=next(t for t in package.timelines if t['name']=='frame')
    camera='/world/current_camera/pinhole';geometry='/world/keyframes/keyframe-0/pointcloud'
    class Concepts:
        name='mast3r_source_concepts'
        def prepare(self,context,artifact):
            for path,names in [(camera,['Estimated camera pose','Reconstruction camera','估计相机位姿','重建相机']),(geometry,['Reconstructed scene','Reconstructed point cloud','重建场景','重建点云'])]:
                ref=context.entity_refs[path]
                for name in names:
                    context.database.execute('INSERT OR IGNORE INTO aliases VALUES(?,?)',(ref,name));context.database.execute('INSERT INTO search_index VALUES(?,?)',(ref,name))
            concept=_ref('knowledge',package.source_sha,'reconstruction_scope')
            context.database.execute('INSERT INTO knowledge VALUES(?,?,?,?,?,?)',(concept,'mast3r_reconstruction_scope','This preview shows estimated camera poses and algorithm-derived keyframe point clouds. It is not LiDAR ground truth. Metric scale, physical accuracy, confidence calibration, capture FPS and loop closure events are not qualified. The frame timeline is retained; no capture duration is invented. Source data rights remain unresolved.','此预览展示估计的相机位姿和算法重建的关键帧点云，不是激光雷达真值。未验证米制尺度、物理精度、置信度校准、采集帧率或回环事件。保留原帧索引，不虚构采集时长。源数据权利尚未解决。','https://github.com/rerun-io/mast3r-slam','source_limitations'))
            for capability in ['metric_geometry','physical_pose_accuracy','loop_closure_events','scene_object_classification','distribution_rights']:_coverage(context.database,capability,'unavailable','Not qualified for this source-filtered local-review preview')
    prepare_semantics(package.root,output,profile='generic',source_path=source,allow_preview=True,specialist_registry=SpecialistRegistry((Concepts(),),revision='mast3r-source-concepts/1'),specialist_inputs={'mast3r_source_concepts':str(source)})
    portable=export_recording(output,package.root,output.with_name(output.name+'.local.json'))
    with SemanticStore(output,package.root) as store:
        refs={r['path']:r['ref'] for r in store.db.execute('SELECT path,ref FROM objects')}
        checks={x:len(store.search(x)['matches']) for x in ['Estimated camera pose','估计相机位姿','Reconstructed scene','重建场景']}
        if not all(checks.values()):raise ValueError('Bilingual source-concept search failed')
        labels=[dict(names={'en':en,'zh':zh},reference=refs[path],anchor={'space':'recording_root','source_view_origin':'world','frame':'world','target_entity':path,'mode':mode,'units':'reconstruction_units_unqualified'},validity={'timeline':'frame','start':t['range'][0],'end':t['range'][1]},review='source_identity_verified',presentation_status='requires_runtime_anchor_binding') for en,zh,path,mode in [('Estimated camera pose','估计相机位姿',camera,'original_estimated_pinhole_optical_center'),('Reconstructed scene','重建场景',geometry,'keyframe_geometry_bounds')]]
        coverage=store.coverage()
    report=dict(binding={'source_sha256':package.source_sha,'replay_manifest_sha256':package.identity,'store_id':package.store_id},semantic_revision=digest(output/'manifest.json'),portable=portable,labels=labels,bilingual_search=checks,coverage=coverage,distribution_cleared=False,metric_geometry_qualified=False,application_modified=False)
    output.with_name(output.name+'.verification.json').write_bytes(canonical(report));return report

def main():
    p=argparse.ArgumentParser(description=__doc__)
    for arg in ['source','package','output']:p.add_argument('--'+arg,type=Path,required=True)
    a=p.parse_args();print(json.dumps(prepare(a.source,a.package,a.output),indent=2))
if __name__=='__main__':main()
