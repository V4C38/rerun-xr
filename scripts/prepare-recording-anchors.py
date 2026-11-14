#!/usr/bin/env python3
"""Verify original PandaSet poses against actual RRD rows; publish a bound label-only sidecar."""
import argparse,json,hashlib,sys,uuid
from pathlib import Path
ROOT=Path(__file__).resolve().parents[1];sys.path[:0]=[str(ROOT),str(ROOT/'scripts')]
from selection_panda import pose_fields,source_timestamp_ns

def sha(path):return hashlib.sha256(Path(path).read_bytes()).hexdigest()
def build(acquisition,source,package,output):
    import numpy as np
    import pyarrow as pa
    from rerun.chunk import RrdReader
    acquisition,source,package,output=map(Path,(acquisition,source,package,output))
    receipt=json.loads(acquisition.read_bytes());root=Path(receipt['source_root']);manifest=json.loads((package/'manifest.json').read_bytes());provenance=json.loads(source.with_suffix('.provenance.json').read_bytes())
    if receipt['frames']!=80 or sha(acquisition)!=provenance['source_acquisition_sha256'] or sha(source)!=manifest['source_sha256'] or manifest['source_sha256']!=provenance['rrd_sha256']:raise ValueError('Source acquisition/RRD/replay binding differs')
    paths=[root/'lidar/poses.json',root/'lidar/timestamps.json']
    for p in paths:
        entry=next(r for r in receipt['files'] if r['path']=='pandaset/'+receipt['scene']+'/'+str(p.relative_to(root)))
        if sha(p)!=entry['sha256'] or p.stat().st_size!=entry['bytes']:raise ValueError('Original source pose/time file differs')
    poses,times=[json.loads(p.read_bytes()) for p in paths];found={}
    if len(poses)!=80 or len(times)!=80:raise ValueError('Original pose selection changed')
    for chunk in RrdReader(source).stream().filter(content=['/world/ego'],has_timeline='timestamp'):
        batch=chunk.to_record_batch()
        if 'Transform3D:translation' not in batch.schema.names:continue
        for i in range(batch.num_rows):
            frame=batch.column('frame_index')[i].as_py();tick=batch.column('timestamp').cast(pa.int64())[i].as_py()
            if frame in found or not 0<=frame<80:raise ValueError('Unexpected/duplicate original pose frame')
            translation,quaternion=pose_fields(poses[frame]);xyz=np.asarray(batch.column('Transform3D:translation')[i].as_py(),dtype=np.float32).reshape(-1);q=np.asarray(batch.column('Transform3D:quaternion')[i].as_py(),dtype=np.float32).reshape(-1)
            if tick!=source_timestamp_ns(times[frame]) or not np.array_equal(xyz,np.asarray(translation,dtype=np.float32)) or not np.array_equal(q,np.asarray(quaternion,dtype=np.float32)):raise ValueError('Actual RRD pose differs from original pose/time')
            found[frame]=dict(time=str(tick),source_row_id=batch.column('rerun.controls.RowId')[i].as_py().hex(),translation=xyz.tolist())
    if set(found)!=set(range(80)):raise ValueError('Original pose rows missing')
    samples=[found[i] for i in range(80)]
    value=dict(format='rerun-xr-source-pose-anchors/1',binding=dict(source_sha256=manifest['source_sha256'],replay_manifest_sha256=sha(package/'manifest.json'),store_id=manifest['store_id']),timeline='timestamp',entity_path='/world/ego',source_frame='world',range=[samples[0]['time'],samples[-1]['time']],maximum_gap_ticks='150000000',samples=samples,evidence=dict(original_poses_sha256=sha(paths[0]),original_timestamps_sha256=sha(paths[1]),source_acquisition_sha256=sha(acquisition),rrd_rows_verified=80,pose_quaternions_verified=80,anchor_definition='Original world-from-LiDAR translation logged as /world/ego; vehicle-mounted sensor position, not inferred vehicle base centre',narrowing='Original translations and quaternions narrowed to float32 exactly as the verified converted RRD'))
    output.parent.mkdir(parents=True,exist_ok=True);output.write_text(json.dumps(value,sort_keys=True,separators=(',',':'))+'\n')
    meta=Path(str(output)+'.meta')
    if not meta.exists():meta.write_text('fileFormatVersion: 2\nguid: '+uuid.uuid5(uuid.NAMESPACE_URL,'rerunxr:source-anchors:'+output.name).hex+'\n')
    return dict(result='passed',rows=80,source_sha256=manifest['source_sha256'],replay_manifest_sha256=sha(package/'manifest.json'),sidecar_sha256=sha(output),bytes=output.stat().st_size)
def main():
    p=argparse.ArgumentParser(description=__doc__)
    for name in ['acquisition','source','package','output']:p.add_argument('--'+name,type=Path,required=True)
    a=p.parse_args();print(json.dumps(build(a.acquisition,a.source,a.package,a.output),indent=2))
if __name__=='__main__':main()
