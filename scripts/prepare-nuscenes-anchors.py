#!/usr/bin/env python3
"""Bind the original nuScenes ego poses to a final replay's vehicle-label sidecar.

This verifies actual RRD RowIds, exact source clocks and both float32 pose
components against the publisher metadata. It never infers a chassis centre or
substitutes a LiDAR transform. Output requires an explicit final package.
"""
from __future__ import annotations
import argparse
import json
from pathlib import Path
import sys
import uuid

sys.path.insert(0,str(Path(__file__).resolve().parent))
from selection_nuscenes import META, SCENE, URL, digest, read_metadata, scene_selection, select_rate

SOURCE_SHA='92603b3a6507141af3e9de1bbf8779efcb574ae07f849d1eec37888adc49b4e5'
MAXIMUM_ANCHORS=1024
MAXIMUM_GAP_NS=160_000_000

def verify_original_rows(acquisition,source):
    import numpy as np
    from rerun.chunk import RrdReader
    acquisition,source=Path(acquisition),Path(source)
    receipt=json.loads(acquisition.read_text()); provenance_path=source.with_suffix('.provenance.json'); provenance=json.loads(provenance_path.read_text())
    if not receipt.get('complete') or receipt.get('scene')!=SCENE or receipt.get('source_url')!=URL:
        raise ValueError('Complete original nuScenes acquisition required')
    if digest(source)!=SOURCE_SHA or provenance.get('rrd_sha256')!=SOURCE_SHA or provenance.get('source_acquisition_sha256')!=digest(acquisition):
        raise ValueError('Pinned original acquisition/RRD binding differs')
    root=Path(receipt['source_root']); files={row['path']:row for row in receipt['files']}
    if len(files)!=len(receipt['files']): raise ValueError('Duplicate source acquisition paths')
    hashes={}
    for name in META:
        relative='v1.0-mini/'+name+'.json'; path=root/relative; expected=files.get(relative)
        if expected is None or path.stat().st_size!=expected['bytes'] or digest(path)!=expected['sha256']:
            raise ValueError('Original source metadata file differs: '+relative)
        hashes[name]=expected['sha256']
    metadata=read_metadata(root); _,data=scene_selection(metadata)
    sensors={row['token']:row for row in metadata['sensor']}; calibration={row['token']:row for row in metadata['calibrated_sensor']}; poses={row['token']:row for row in metadata['ego_pose']}
    selected=select_rate([row for row in data if sensors[calibration[row['calibrated_sensor_token']]['sensor_token']]['channel']=='LIDAR_TOP'])
    if not 1<=len(selected)<=MAXIMUM_ANCHORS: raise ValueError('Original pose anchor count exceeds bounds')
    expected={int(row['timestamp'])*1000:row for row in selected}
    if len(expected)!=len(selected): raise ValueError('Duplicate original source pose clocks')
    if [(row['source_token'],row['timestamp_us']) for row in provenance['frames']]!=[(row['token'],row['timestamp']) for row in selected]:
        raise ValueError('Converted source pose selection differs from original clocks')
    reader=RrdReader(source); recordings=reader.recordings()
    if len(recordings)!=1: raise ValueError('Original recording store is not unique')
    entry=recordings[0]; store='Recording:'+entry.application_id+':'+entry.recording_id
    found={}; row_ids=set()
    for chunk in reader.stream().filter(content=['/world/ego'],has_timeline='timestamp'):
        batch=chunk.to_record_batch()
        if chunk.entity_path!='/world/ego' or 'Transform3D:translation' not in batch.schema.names: continue
        if 'Transform3D:quaternion' not in batch.schema.names: raise ValueError('Actual RRD ego quaternion missing')
        for index in range(batch.num_rows):
            ns=batch.column('timestamp').cast('int64')[index].as_py()
            if ns in found or ns not in expected: raise ValueError('Unexpected or duplicate original ego timestamp')
            original=poses[expected[ns]['ego_pose_token']]
            xyz=np.asarray(batch.column('Transform3D:translation')[index].as_py(),dtype=np.float32).reshape(-1)
            quaternion=np.asarray(batch.column('Transform3D:quaternion')[index].as_py(),dtype=np.float32).reshape(-1)
            if xyz.shape!=(3,) or quaternion.shape!=(4,) or not np.isfinite(xyz).all() or not np.isfinite(quaternion).all(): raise ValueError('Invalid actual RRD ego pose')
            if not np.array_equal(xyz,np.asarray(original['translation'],dtype=np.float32)) or not np.array_equal(quaternion,np.asarray(np.roll(original['rotation'],-1),dtype=np.float32)):
                raise ValueError('Actual RRD ego pose differs from original ego_pose metadata')
            row_id=batch.column('rerun.controls.RowId')[index].as_py().hex()
            if len(row_id)!=32 or row_id in row_ids: raise ValueError('Original RRD RowId is missing or duplicated')
            row_ids.add(row_id); found[ns]=dict(time=str(ns),source_row_id=row_id,translation=xyz.tolist())
    if set(found)!=set(expected): raise ValueError('Original ego pose rows missing from RRD')
    samples=[found[tick] for tick in sorted(found)]; ticks=sorted(found); gap=max((b-a for a,b in zip(ticks,ticks[1:])),default=0)
    if gap>MAXIMUM_GAP_NS: raise ValueError('Original pose sampling gap exceeds qualified latest-at lifetime')
    evidence=dict(original_metadata_sha256=hashes,source_acquisition_sha256=digest(acquisition),source_provenance_sha256=digest(provenance_path),rrd_rows_verified=len(samples),pose_quaternions_verified=len(samples),observed_maximum_gap_ticks=str(gap),anchor_definition='Original nuScenes ego_pose world-from-ego translation logged as /world/ego; publisher ego frame origin, not a substituted LiDAR position or inferred chassis centre',narrowing='Original translations and wxyz-to-xyzw quaternions narrowed to float32 exactly as the verified converted RRD')
    return samples,evidence,store

def build(acquisition,source,package,output):
    package,output=Path(package),Path(output)
    samples,evidence,store=verify_original_rows(acquisition,source)
    manifest_path=package/'manifest.json'; manifest=json.loads(manifest_path.read_text())
    if manifest.get('source_sha256')!=SOURCE_SHA or manifest.get('store_id')!=store or 'timestamp' not in manifest.get('timelines',[]):
        raise ValueError('Final replay source/store/timeline binding differs')
    value=dict(format='rerun-xr-source-pose-anchors/1',binding=dict(source_sha256=SOURCE_SHA,replay_manifest_sha256=digest(manifest_path),store_id=store),timeline='timestamp',entity_path='/world/ego',source_frame='world',range=[samples[0]['time'],samples[-1]['time']],maximum_gap_ticks=str(MAXIMUM_GAP_NS),samples=samples,evidence=evidence)
    output.parent.mkdir(parents=True,exist_ok=True)
    temporary=output.with_name(output.name+'.part'); temporary.write_text(json.dumps(value,sort_keys=True,separators=(',',':'))+'\n'); temporary.replace(output)
    meta=Path(str(output)+'.meta')
    if not meta.exists(): meta.write_text('fileFormatVersion: 2\nguid: '+uuid.uuid5(uuid.NAMESPACE_URL,'rerunxr:source-anchors:'+output.name).hex+'\n')
    return dict(result='passed',rows=len(samples),source_sha256=SOURCE_SHA,replay_manifest_sha256=digest(manifest_path),store_id=store,sidecar_sha256=digest(output),bytes=output.stat().st_size)

def main():
    parser=argparse.ArgumentParser(description=__doc__)
    for name in ('acquisition','source','package','output'): parser.add_argument('--'+name,type=Path,required=True)
    args=parser.parse_args(); print(json.dumps(build(args.acquisition,args.source,args.package,args.output),indent=2))

if __name__=='__main__': main()
