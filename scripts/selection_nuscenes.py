#!/usr/bin/env python3
"""Acquire one authentic nuScenes scene without storing the full mini archive.

Source files retain their original names, bytes and clocks. Prepared derivatives
remain CC-BY-NC-SA-4.0 plus nuScenes Dataset Terms, separately from MIT app code.
"""
from __future__ import annotations
import argparse
from concurrent.futures import ThreadPoolExecutor
import hashlib
import http.client
import io
import json
import math
from pathlib import Path, PurePosixPath
import shutil
import tarfile
import threading
import urllib.request
from urllib.parse import urlsplit
import time

URL = 'https://www.nuscenes.org/data/v1.0-mini.tgz'
ARCHIVE_BYTES = 4167696325
ARCHIVE_ETAG = '"0e429041111a03d43ec0419e1eb02d5f-497"'
SCENE = 'scene-0061'
DEFAULT = Path('/Volumes/M2_EXT_1/Development/Builds/recording-corrections/nuscenes')
CAMERAS = ('CAM_FRONT_LEFT','CAM_FRONT','CAM_FRONT_RIGHT','CAM_BACK_RIGHT','CAM_BACK','CAM_BACK_LEFT')
META = ('attribute','calibrated_sensor','category','ego_pose','instance','log','map','sample','sample_annotation','sample_data','scene','sensor','visibility')

class BoundedRangeReader:
    """Ordered streaming through a bounded 16 MiB HTTP prefetch window.

    CloudFront's single full-object stream is much slower than bounded ranges.
    No complete archive is retained, and a server ignoring Range is rejected.
    """
    def __init__(self,url=URL,size=ARCHIVE_BYTES,workers=16,block_bytes=1024**2):
        self.url=url; self.size=size; self.block_bytes=block_bytes; self.workers=workers; self.position=0; self.next_submit=0; self.futures={}; self.local=threading.local(); self.connections=[]; self.connection_lock=threading.Lock(); self.progress_bucket=0
        self.pool=ThreadPoolExecutor(max_workers=workers)
        self._fill()
    def _fetch(self,index):
        first=index*self.block_bytes; last=min(self.size,first+self.block_bytes)-1
        for attempt in range(5):
            try:
                parsed=urlsplit(self.url)
                if parsed.scheme!='https': raise ValueError('Archive transport must use HTTPS')
                connection=getattr(self.local,'connection',None)
                if connection is None:
                    connection=http.client.HTTPSConnection(parsed.netloc,timeout=10); self.local.connection=connection
                    with self.connection_lock: self.connections.append(connection)
                connection.request('GET',parsed.path+('?' +parsed.query if parsed.query else ''),headers={'Range':f'bytes={first}-{last}','Accept-Encoding':'identity','If-Match':ARCHIVE_ETAG})
                response=connection.getresponse()
                if response.status in (429,500,502,503,504): response.read(); raise OSError('Transient archive response')
                if response.status!=206 or response.headers.get('Content-Range')!=f'bytes {first}-{last}/{self.size}' or response.headers.get('ETag')!=ARCHIVE_ETAG: raise ValueError('Range/source identity differs; refusing full-object fallback')
                chunks=[]; start=time.monotonic(); received=0
                while received<last-first+1:
                    chunk=response.read(min(65536,last-first+1-received))
                    if not chunk: raise OSError('Truncated range')
                    chunks.append(chunk); received+=len(chunk)
                    if time.monotonic()-start>20: raise TimeoutError('Archive range exceeded wall-clock budget')
                return b''.join(chunks)
            except ValueError: raise
            except Exception:
                connection=getattr(self.local,'connection',None)
                if connection is not None: connection.close(); self.local.connection=None
                if attempt==4: raise
                time.sleep(min(8,2**attempt))
    def _fill(self):
        while len(self.futures)<self.workers and self.next_submit*self.block_bytes<self.size:
            index=self.next_submit; self.next_submit+=1; self.futures[index]=self.pool.submit(self._fetch,index)
    def read(self,size):
        if size<0: raise ValueError('Unbounded archive read is forbidden')
        result=[]; remaining=min(size,self.size-self.position)
        while remaining:
            index=self.position//self.block_bytes; offset=self.position%self.block_bytes; value=self.futures[index].result(); count=min(remaining,len(value)-offset)
            result.append(value[offset:offset+count]); self.position+=count; remaining-=count
            if offset+count==len(value): del self.futures[index]; self._fill()
        if self.position//(128*1024**2)>self.progress_bucket:
            self.progress_bucket=self.position//(128*1024**2); print('Archive streamed',self.position//1024**2,'MiB',flush=True)
        return b''.join(result)
    def close(self):
        for future in self.futures.values(): future.cancel()
        self.pool.shutdown(wait=True,cancel_futures=True)
        for connection in self.connections: connection.close()
    def __enter__(self): return self
    def __exit__(self,*args): self.close()

def digest(path):
    with Path(path).open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()

def write_json(path, data):
    path = Path(path); path.parent.mkdir(parents=True, exist_ok=True)
    temporary = path.with_name(path.name+'.part')
    temporary.write_text(json.dumps(data, indent=2)+'\n'); temporary.replace(path)

def reserve(path, size=0):
    path = Path(path)
    while not path.exists(): path = path.parent
    free = shutil.disk_usage(path).free
    if free-size < 30*1024**3: raise ValueError('Acquisition would cross the required 30 GiB reserve')
    return free

def safe_name(name):
    value = PurePosixPath(name)
    if value.is_absolute() or '..' in value.parts or '\\' in name: raise ValueError('Unsafe source archive member')
    return value

def read_metadata(root):
    return {name:json.loads((Path(root)/'v1.0-mini'/f'{name}.json').read_text()) for name in META}

def scene_selection(meta, scene=SCENE):
    selected = next(row for row in meta['scene'] if row['name']==scene)
    samples = {row['token']:row for row in meta['sample']}; tokens=set(); cursor=selected['first_sample_token']
    while cursor:
        if cursor in tokens: raise ValueError('Cyclic source sample chain')
        tokens.add(cursor); cursor=samples[cursor]['next']
    if len(tokens)!=selected['nbr_samples']: raise ValueError('Source scene keyframe count differs')
    rows=[row for row in meta['sample_data'] if row['sample_token'] in tokens]
    filenames={row['filename'] for row in rows}
    if len(filenames)!=len(rows): raise ValueError('Duplicate source sensor filename')
    return selected, rows

def acquire(output=DEFAULT, seed=None, url=URL):
    output=Path(output); root=output/'source'; root.mkdir(parents=True,exist_ok=True); reserve(root)
    receipt_path=output/'acquisition.json'; completed={}
    if receipt_path.exists():
        old=json.loads(receipt_path.read_text())
        if old['source_url']!=url or old['scene']!=SCENE: raise ValueError('Existing acquisition has a different source')
        for row in old['files']:
            path=root/row['path']
            if path.is_file() and path.stat().st_size==row['bytes'] and digest(path)==row['sha256']: completed[row['path']]=row
        if old.get('complete') and len(completed)==len(old['files']) and all('v1.0-mini/'+name+'.json' in completed for name in META):
            _,rows=scene_selection(read_metadata(root)); expected={row['filename'] for row in rows}|{'v1.0-mini/'+name+'.json' for name in META}
            if set(completed)==expected:
                if old.get('archive_etag',ARCHIVE_ETAG)!=ARCHIVE_ETAG: raise ValueError('Existing completed source archive identity differs')
                return old
    if seed:
        seed=Path(seed)
        seed_receipt=json.loads((seed/'scene-0061-partial-probe-receipt.json').read_text())
        seed_metadata=json.loads((seed/'nuscenes-meta-hashes.json').read_text())
        seed_members={row['path']:row for row in seed_receipt['retained']}
        if seed_receipt['source_url']!=url or seed_receipt['scene']!=SCENE: raise ValueError('Seed receipt belongs to a different source')
        for name in META:
            src=seed/'nuscenes-mini-meta'/f'{name}.json'; dst=root/'v1.0-mini'/src.name
            if src.stat().st_size!=seed_metadata[src.name]['bytes'] or digest(src)!=seed_metadata[src.name]['sha256']: raise ValueError('Source seed metadata hash changed')
            if src.is_file() and not dst.exists(): dst.parent.mkdir(parents=True,exist_ok=True); shutil.copyfile(src,dst)
            if digest(dst)==seed_metadata[src.name]['sha256']: completed['v1.0-mini/'+src.name]=dict(path='v1.0-mini/'+src.name,**seed_metadata[src.name])
        for src in (seed/'scene-0061-probe').rglob('*'):
            if src.is_file():
                relative=str(src.relative_to(seed/'scene-0061-probe')); expected=seed_members[relative]
                if src.stat().st_size!=expected['bytes'] or digest(src)!=expected['sha256']: raise ValueError('Source seed member hash changed')
                dst=root/relative; dst.parent.mkdir(parents=True,exist_ok=True)
                if not dst.exists(): shutil.copyfile(src,dst)
                if digest(dst)==expected['sha256']: completed[relative]=expected
    wanted=None; scene=None; reported=0
    def checkpoint(complete=False):
        value=dict(schema=1,scene=SCENE,source_url=url,archive_bytes=ARCHIVE_BYTES,archive_etag=ARCHIVE_ETAG,complete=complete,files=sorted(completed.values(),key=lambda r:r['path']),source_root=str(root.resolve()),rights='CC-BY-NC-SA-4.0 plus nuScenes Dataset Terms',terms_url='https://www.nuscenes.org/terms-of-use',attribution='nuScenes / Motional; Caesar et al., CVPR 2020',status='acquired_not_render_qualified')
        if wanted is not None: value.update(expected_sensor_files=len(wanted),scene_metadata=scene)
        write_json(receipt_path,value); return value
    checkpoint()
    try:
        with BoundedRangeReader(url) as response:
            with tarfile.open(fileobj=response,mode='r|gz',bufsize=1024*1024) as archive:
                for member in archive:
                    safe_name(member.name)
                    if not member.isfile(): continue
                    is_meta=member.name.startswith('v1.0-mini/') and member.name.endswith('.json')
                    if wanted is None and not is_meta and all('v1.0-mini/'+n+'.json' in completed for n in META):
                        scene,rows=scene_selection(read_metadata(root)); wanted={r['filename'] for r in rows}
                    if not is_meta and (wanted is None or member.name not in wanted): continue
                    dst=root/member.name; dst.parent.mkdir(parents=True,exist_ok=True)
                    if member.name in completed and completed[member.name]['bytes']==member.size:
                        row=completed[member.name]
                    else:
                        reserve(root,member.size); temporary=dst.with_name(dst.name+'.part')
                        try:
                            with temporary.open('wb') as target: shutil.copyfileobj(archive.extractfile(member),target,1024*1024)
                            if temporary.stat().st_size!=member.size: raise ValueError('Truncated source archive member')
                            temporary.replace(dst)
                        finally: temporary.unlink(missing_ok=True)
                        row=dict(path=member.name,bytes=member.size,sha256=digest(dst))
                    completed[member.name]=row
                    if len(completed)//100>reported:
                        reported=len(completed)//100; checkpoint(); print('Acquired',len(completed),'members',flush=True)
                    if wanted is not None and wanted.issubset(completed): break
        if wanted is None or not wanted.issubset(completed): raise ValueError('Source archive did not contain every selected scene member')
        return checkpoint(True)
    finally: checkpoint(wanted is not None and wanted.issubset(completed))

def rotation(quaternion):
    import numpy as np
    q=np.asarray(quaternion,dtype=np.float64); q=q/np.linalg.norm(q); w,x,y,z=q
    return np.array([[1-2*(y*y+z*z),2*(x*y-z*w),2*(x*z+y*w)],[2*(x*y+z*w),1-2*(x*x+z*z),2*(y*z-x*w)],[2*(x*z-y*w),2*(y*z+x*w),1-2*(x*x+y*y)]])

def resized_intrinsics(intrinsic, source_resolution, target_resolution=(640,360)):
    """Pillow resampling preserves pixel-center rays, including the half-pixel offset."""
    import numpy as np
    sx=target_resolution[0]/source_resolution[0]; sy=target_resolution[1]/source_resolution[1]
    pixel_transform=np.array([[sx,0,(sx-1)/2],[0,sy,(sy-1)/2],[0,0,1]],dtype=float)
    return pixel_transform@np.asarray(intrinsic,dtype=float)

def world_points(points, calibration, ego):
    import numpy as np
    sensor=np.asarray(points,dtype=np.float64)@rotation(calibration['rotation']).T+calibration['translation']
    return sensor@rotation(ego['rotation']).T+ego['translation']

def select_rate(rows, hz=10):
    """Latest-at source observations on a regular grid; retain final source sample."""
    rows=sorted(rows,key=lambda r:r['timestamp'])
    if not rows: return []
    result=[rows[0]]; cursor=0; target=rows[0]['timestamp']+1_000_000/hz
    while target<=rows[-1]['timestamp']:
        while cursor+1<len(rows) and rows[cursor+1]['timestamp']<=target: cursor+=1
        if rows[cursor]['token']!=result[-1]['token']: result.append(rows[cursor])
        target+=1_000_000/hz
    if result[-1]['token']!=rows[-1]['token']: result.append(rows[-1])
    return result

def interpolate_box(a,b,time):
    import numpy as np
    t=0 if a['timestamp']==b['timestamp'] else min(1,max(0,(time-a['timestamp'])/(b['timestamp']-a['timestamp'])))
    qa=np.asarray(a['rotation'],dtype=float); qb=np.asarray(b['rotation'],dtype=float)
    if np.dot(qa,qb)<0: qb=-qb
    dot=float(np.clip(np.dot(qa,qb),-1,1))
    if dot>.9995: q=qa+t*(qb-qa); q=q/np.linalg.norm(q)
    else:
        theta=math.acos(dot); q=(math.sin((1-t)*theta)*qa+math.sin(t*theta)*qb)/math.sin(theta)
    return dict(translation=((1-t)*np.asarray(a['translation'])+t*np.asarray(b['translation'])).tolist(),size=((1-t)*np.asarray(a['size'])+t*np.asarray(b['size'])).tolist(),rotation=q.tolist())

def moving_mask(points, boxes, padding=.15):
    import numpy as np
    points=np.asarray(points); mask=np.zeros(len(points),dtype=bool)
    for box in boxes:
        distance=points-box['translation']
        width,length,height=box['size']
        extent=np.array([length,width,height])/2+padding
        candidate=np.flatnonzero(np.max(np.abs(distance),axis=1)<=np.linalg.norm(extent))
        local=distance[candidate]@rotation(box['rotation'])
        mask[candidate]|=np.all(np.abs(local)<=extent,axis=1)
    return mask

def radar_points(path):
    """Read the original uncompressed binary PCD; do not silently apply devkit filters."""
    import numpy as np
    with Path(path).open('rb') as stream:
        header={}
        while True:
            line=stream.readline()
            if not line: raise ValueError('Missing PCD DATA header')
            parts=line.decode('ascii').strip().split()
            if parts and not parts[0].startswith('#'): header[parts[0]]=parts[1:]
            if parts[:1]==['DATA']: break
        if header['DATA']!=['binary']: raise ValueError('Only authentic binary radar PCD supported')
        fields=header['FIELDS']; sizes=list(map(int,header['SIZE'])); counts=list(map(int,header['COUNT']))
        if any(count!=1 for count in counts): raise ValueError('Unexpected radar field multiplicity')
        kind={'F':'f','I':'i','U':'u'}
        dtype=np.dtype([(name,'<'+kind[t]+str(size)) for name,t,size in zip(fields,header['TYPE'],sizes)])
        count=int(header['POINTS'][0]); data=stream.read()
        expected=count*dtype.itemsize
        if len(data)<expected or any(data[expected:]): raise ValueError('Radar PCD byte count differs or nonzero trailing data')
        values=np.frombuffer(data,dtype=dtype,count=count)
        return np.column_stack([values[n] for n in ('x','y','z')]),values

def annotation_tracks(meta, scene_rows):
    samples={row['token']:row for row in meta['sample']}; instances={row['token']:row for row in meta['instance']}; categories={row['token']:row['name'] for row in meta['category']}
    sample_ids={row['sample_token'] for row in scene_rows}; tracks={}; by_sample={}
    for row in meta['sample_annotation']:
        if row['sample_token'] not in sample_ids: continue
        value=dict(row,timestamp=samples[row['sample_token']]['timestamp'],category=categories[instances[row['instance_token']]['category_token']])
        tracks.setdefault(row['instance_token'],[]).append(value); by_sample.setdefault(row['sample_token'],[]).append(value)
    for values in tracks.values(): values.sort(key=lambda row:row['timestamp'])
    return tracks,by_sample

def dynamic_boxes(tracks, timestamp):
    import bisect
    result=[]
    for values in tracks.values():
        if not values[0]['category'].startswith(('vehicle.','human.','animal')): continue
        if timestamp<values[0]['timestamp']-500_000 or timestamp>values[-1]['timestamp']+500_000: continue
        index=bisect.bisect_left([v['timestamp'] for v in values],timestamp)
        a=values[max(0,index-1)]; b=values[min(index,len(values)-1)]
        result.append(interpolate_box(a,b,timestamp))
    return result

def verify_readback(destination,root,meta,source_rows,frame_rows,camera_rows):
    """Independently inspect actual emitted Arrow rows against original source files."""
    import numpy as np
    from PIL import Image
    from rerun.chunk import RrdReader
    selected={frame_rows[i]['timestamp_us']:frame_rows[i] for i in (0,len(frame_rows)//2,len(frame_rows)-1)}
    sources={row['timestamp']:row for row in source_rows if row['token'] in {r['source_token'] for r in frame_rows}}
    calibration={r['token']:r for r in meta['calibrated_sensor']}; ego={r['token']:r for r in meta['ego_pose']}; tracks,_=annotation_tracks(meta,source_rows)
    samples={}; camera_counts={channel:0 for channel in CAMERAS}; camera_clocks={channel:set() for channel in CAMERAS}; camera_matrices={}; camera_poses={}; first_camera={}
    for row in camera_rows: first_camera.setdefault(row['channel'],row)
    pose_targets={}
    for channel in CAMERAS:
        values=[row for row in camera_rows if row['channel']==channel]
        pose_targets[channel]={values[i]['timestamp_us']:values[i] for i in (0,len(values)//2,len(values)-1)}
    all_data={r['token']:r for r in source_rows}
    for chunk in RrdReader(destination).stream():
        batch=chunk.to_record_batch(); names=batch.schema.names; path=chunk.entity_path
        if path in ('/world/lidar/static','/world/lidar/moving') and 'Points3D:positions' in names:
            times=batch.column('timestamp').cast('int64').to_pylist()
            for i,ns in enumerate(times):
                if ns%1000: raise ValueError('Actual RRD source clock lost microsecond precision')
                us=ns//1000
                if us not in selected: continue
                value=batch.column('Points3D:positions')[i].as_py()
                if value is not None: samples.setdefault(us,{})[path.rsplit('/',1)[-1]]=np.asarray(value,dtype=float).reshape(-1,3)
        if path.startswith('/world/cameras/') and path.endswith('/image'):
            channel=path.split('/')[-2]
            if 'Pinhole:image_from_camera' in names:
                for value in batch.column('Pinhole:image_from_camera').to_pylist():
                    if value: camera_matrices[channel]=np.asarray(value[0]).reshape(3,3,order='F')
            if 'EncodedImage:blob' in names:
                for i,value in enumerate(batch.column('EncodedImage:blob').to_pylist()):
                    if value:
                        ns=batch.column('timestamp').cast('int64')[i].as_py()
                        if ns%1000: raise ValueError('Actual RRD image clock lost microsecond precision')
                        camera_clocks[channel].add(ns//1000)
                        with Image.open(io.BytesIO(bytes(value[0]))) as image:
                            if image.size!=(640,360): raise ValueError('Actual RRD camera image dimensions differ')
                        camera_counts[channel]+=1
        if path.startswith('/world/cameras/') and not path.endswith('/image') and 'Transform3D:mat3x3' in names:
            channel=path.rsplit('/',1)[-1]
            for i,ns in enumerate(batch.column('timestamp').cast('int64').to_pylist()):
                if ns//1000 in pose_targets[channel]:
                    rotation_value=batch.column('Transform3D:mat3x3')[i].as_py(); translation_value=batch.column('Transform3D:translation')[i].as_py()
                    if rotation_value and translation_value: camera_poses[(channel,ns//1000)]=(np.asarray(rotation_value[0]).reshape(3,3,order='F'),np.asarray(translation_value[0]))
    witnesses=[]
    for us in selected:
        if set(samples.get(us,{}))!={'static','moving'}: raise ValueError('Actual RRD point partition rows missing')
        row=sources[us]; cal=calibration[row['calibrated_sensor_token']]; ep=ego[row['ego_pose_token']]
        source=np.fromfile(Path(root)/row['filename'],dtype='<f4').reshape(-1,5)[:,:3]
        a=np.eye(4); a[:3,:3]=rotation(cal['rotation']); a[:3,3]=cal['translation']; b=np.eye(4); b[:3,:3]=rotation(ep['rotation']); b[:3,3]=ep['translation']
        expected=(np.column_stack([source,np.ones(len(source))])@(b@a).T)[:,:3]; mask=moving_mask(expected,dynamic_boxes(tracks,us)); maximum=0.
        for kind,indices in [('static',~mask),('moving',mask)]:
            actual=samples[us][kind]
            if len(actual)!=int(indices.sum()): raise ValueError('Actual RRD partition loses or duplicates source points')
            error=float(np.max(np.abs(actual-expected[indices]))) if len(actual) else 0; maximum=max(maximum,error)
            if error>1e-4: raise ValueError('Actual RRD positions differ from original source homogeneous transform')
        witnesses.append(dict(timestamp_us=us,source_token=row['token'],source_points=len(source),actual_static_points=len(samples[us]['static']),actual_moving_points=len(samples[us]['moving']),max_source_transform_error_m=maximum))
    for channel in CAMERAS:
        expected_count=sum(row['channel']==channel for row in camera_rows)
        if camera_counts[channel]!=expected_count or camera_clocks[channel]!={r['timestamp_us'] for r in camera_rows if r['channel']==channel}: raise ValueError('Actual RRD camera frame count or original clocks differ')
        row=all_data[first_camera[channel]['source_token']]; expected=resized_intrinsics(calibration[row['calibrated_sensor_token']]['camera_intrinsic'],[row['width'],row['height']])
        if channel not in camera_matrices or not np.allclose(camera_matrices[channel],expected,rtol=0,atol=1e-4): raise ValueError('Actual RRD resized camera intrinsics differ from source pixel-center rays')
    pose_witnesses=[]
    for channel,targets in pose_targets.items():
        for us,target in targets.items():
            row=all_data[target['source_token']]; cal=calibration[row['calibrated_sensor_token']]; ep=ego[row['ego_pose_token']]
            expected_rotation=rotation(ep['rotation'])@rotation(cal['rotation']); expected_translation=rotation(ep['rotation'])@cal['translation']+ep['translation']
            if (channel,us) not in camera_poses: raise ValueError('Actual RRD camera world pose missing')
            actual_rotation,actual_translation=camera_poses[(channel,us)]; rerror=float(np.max(np.abs(actual_rotation-expected_rotation))); terror=float(np.max(np.abs(actual_translation-expected_translation)))
            if rerror>1e-6 or terror>1e-4: raise ValueError('Actual RRD camera world pose differs from original calibration and ego motion')
            pose_witnesses.append(dict(channel=channel,timestamp_us=us,source_token=row['token'],max_rotation_error=rerror,max_translation_error_m=terror))
    return dict(point_source_witnesses=witnesses,camera_pose_witnesses=pose_witnesses,camera_frame_counts=camera_counts,all_six_resized_intrinsics_match=True,all_camera_images_640x360=True,all_original_camera_clocks_match=True)

def convert(output=DEFAULT):
    import numpy as np
    from PIL import Image
    import matplotlib
    import pyarrow as pa
    import rerun as rr
    import rerun.blueprint as rrb
    rr.set_strict_mode(True)
    output=Path(output); acquisition=json.loads((output/'acquisition.json').read_text()); root=output/'source'
    if not acquisition['complete'] or acquisition['scene']!=SCENE: raise ValueError('Complete original source acquisition required')
    if acquisition.get('archive_etag',ARCHIVE_ETAG)!=ARCHIVE_ETAG or acquisition.get('archive_bytes',ARCHIVE_BYTES)!=ARCHIVE_BYTES: raise ValueError('Source archive identity differs')
    if 'archive_etag' not in acquisition:
        acquisition.update(archive_bytes=ARCHIVE_BYTES,archive_etag=ARCHIVE_ETAG); write_json(output/'acquisition.json',acquisition)
    for row in acquisition['files']:
        path=root/row['path']
        if path.stat().st_size!=row['bytes'] or digest(path)!=row['sha256']: raise ValueError('Original source member changed: '+row['path'])
    destination=output/'source.rrd'
    if destination.exists(): raise ValueError('Preserve existing converted source; explicitly retire it before reconversion')
    reserve(output,300*1024**2)
    meta=read_metadata(root); scene,all_rows=scene_selection(meta); calibration={v['token']:v for v in meta['calibrated_sensor']}; sensors={v['token']:v for v in meta['sensor']}; ego={v['token']:v for v in meta['ego_pose']}
    groups={}
    for row in all_rows:
        channel=sensors[calibration[row['calibrated_sensor_token']]['sensor_token']]['channel']; groups.setdefault(channel,[]).append(row)
    groups={name:sorted(rows,key=lambda row:row['timestamp']) for name,rows in groups.items()}
    lidar=select_rate(groups['LIDAR_TOP']); tracks,boxes_by_sample=annotation_tracks(meta,all_rows)
    start=min(row['timestamp'] for row in groups['LIDAR_TOP']); end=max(row['timestamp'] for row in groups['LIDAR_TOP'])
    rows=[]; camera_rows=[]; radar_rows=[]; projection_checks=[]; peak=0; history=[]
    rec=rr.RecordingStream('rerun_xr_nuscenes_'+SCENE); temporary=destination.with_name(destination.name+'.part'); rec.save(str(temporary))
    def time(value): rec.set_time('timestamp',timestamp=np.datetime64(int(value)*1000,'ns'))
    def pose(path,translation,quaternion,static=False): rec.log(path,rr.Transform3D(translation=translation,quaternion=np.roll(quaternion,-1)),static=static)
    color_map=matplotlib.colormaps['turbo_r']
    def colors(points): return np.rint(color_map(np.clip((np.linalg.norm(points,axis=1)-3)/72,0,1))*255).astype(np.uint8)
    try:
        rec.log('world',rr.ViewCoordinates.RIGHT_HAND_Z_UP,static=True)
        rec.log('provenance',rr.TextDocument(json.dumps(dict(source_url=URL,scene=SCENE,rights=acquisition['rights'],terms_url=acquisition['terms_url'],acquisition_sha256=digest(output/'acquisition.json')))),static=True)
        panels=[]
        for channel in CAMERAS:
            row=groups[channel][0]; cal=calibration[row['calibrated_sensor_token']]; image='world/cameras/'+channel+'/image'
            source_width,source_height=row['width'],row['height']; intrinsic=resized_intrinsics(cal['camera_intrinsic'],[source_width,source_height])
            rec.log(image,rr.Pinhole(image_from_camera=intrinsic,resolution=[640,360],image_plane_distance=5),static=True)
            if channel in CAMERAS[:3]: panels.append(rrb.Spatial2DView(name=channel.replace('CAM_','').replace('_',' ').title(),origin=image))
        rec.send_blueprint(rrb.Horizontal(rrb.Spatial3DView(name='nuScenes street',origin='/world',overrides={'world/lidar/static':rrb.VisibleTimeRanges(timeline='timestamp',start=rrb.TimeRangeBoundary.cursor_relative(seconds=-1),end=rrb.TimeRangeBoundary.cursor_relative())}),rrb.Vertical(*panels),column_shares=[3,1]))
        for index,row in enumerate(lidar):
            cal=calibration[row['calibrated_sensor_token']]; ep=ego[row['ego_pose_token']]; source=np.fromfile(root/row['filename'],dtype='<f4')
            if source.size%5: raise ValueError('Source lidar requires original five-float records')
            source=source.reshape(-1,5)[:,:3]; world=world_points(source,cal,ep); mask=moving_mask(world,dynamic_boxes(tracks,row['timestamp'])); rgba=colors(source)
            if not np.isfinite(world).all(): raise ValueError('Non-finite original lidar positions')
            time(row['timestamp']); pose('world/ego',ep['translation'],ep['rotation'])
            for kind,subset in [('static',~mask),('moving',mask)]: rec.log('world/lidar/'+kind,rr.Points3D(world[subset].astype(np.float32),colors=rgba[subset],radii=.035),rr.AnyValues(source_token=row['token'],source_timestamp_us=row['timestamp']))
            # A one-second inclusive range is bounded independently from SDK-render claims.
            history=[entry for entry in history if entry[0]>=row['timestamp']-1_000_000]; history.append((row['timestamp'],int((~mask).sum()))); visible=sum(n for _,n in history)+int(mask.sum()); peak=max(peak,visible)
            if visible>400000: raise ValueError('Selected history exceeds the 400k point budget')
            rows.append(dict(source_token=row['token'],timestamp_us=row['timestamp'],source_points=len(source),static_points=int((~mask).sum()),moving_points=int(mask.sum()),visible_history_points=visible))
        for channel in CAMERAS:
            for index,row in enumerate(select_rate(groups[channel])):
                if row['timestamp']<start-100_000 or row['timestamp']>end+100_000: continue
                cal=calibration[row['calibrated_sensor_token']]; ep=ego[row['ego_pose_token']]; rotation_world=rotation(ep['rotation'])@rotation(cal['rotation']); translation=rotation(ep['rotation'])@cal['translation']+ep['translation']
                # Compose into a world-space camera pose, avoiding async ego latest-at errors.
                time(row['timestamp']); rec.log('world/cameras/'+channel,rr.Transform3D(translation=translation,mat3x3=rotation_world))
                with Image.open(root/row['filename']) as image:
                    image=image.convert('RGB').resize((640,360),Image.Resampling.LANCZOS); encoded=io.BytesIO(); image.save(encoded,format='JPEG',quality=85)
                rec.log('world/cameras/'+channel+'/image',rr.EncodedImage(contents=encoded.getvalue(),media_type='image/jpeg'),rr.AnyValues(source_token=row['token'],source_timestamp_us=row['timestamp']))
                camera_rows.append(dict(channel=channel,source_token=row['token'],timestamp_us=row['timestamp'],source_file=row['filename'],jpeg_bytes=len(encoded.getvalue())))
                if index in (0,len(select_rate(groups[channel]))//2,len(select_rate(groups[channel]))-1):
                    # Independently compare composed transforms with sequential homogeneous application.
                    sensor_origin=world_points(np.array([[0,0,0],[1,2,3]]),cal,ep); composed=np.array([[0,0,0],[1,2,3]])@rotation_world.T+translation; error=float(np.max(np.abs(sensor_origin-composed)))
                    if error>1e-9: raise ValueError('Camera rigid transform composition differs')
                    projection_checks.append(dict(channel=channel,source_token=row['token'],composition_error_m=error,source_intrinsic=cal['camera_intrinsic'],source_resolution=[row['width'],row['height']]))
        for channel,sources in groups.items():
            if not channel.startswith('RADAR_'): continue
            for row in select_rate(sources):
                cal=calibration[row['calibrated_sensor_token']]; ep=ego[row['ego_pose_token']]; source,measurements=radar_points(root/row['filename']); valid=np.isfinite(source).all(axis=1); world=world_points(source[valid],cal,ep)
                velocity=pa.array(np.column_stack([measurements['vx_comp'][valid],measurements['vy_comp'][valid]]).tolist(),type=pa.list_(pa.float32(),2))
                time(row['timestamp']); rec.log('world/radars/'+channel,rr.Points3D(world.astype(np.float32),colors=[255,180,60],radii=.08),rr.AnyValues(source_token=row['token'],source_timestamp_us=row['timestamp'],source_dyn_prop=measurements['dyn_prop'][valid],source_rcs=measurements['rcs'][valid],source_velocity_compensated=velocity))
                radar_rows.append(dict(channel=channel,source_token=row['token'],timestamp_us=row['timestamp'],source_points=len(source),delivered_points=len(world)))
        samples={row['token']:row for row in meta['sample']}
        for token,annotations in boxes_by_sample.items():
            time(samples[token]['timestamp']); rec.log('world/boxes',rr.Boxes3D(centers=[r['translation'] for r in annotations],sizes=[[r['size'][1],r['size'][0],r['size'][2]] for r in annotations],quaternions=[np.roll(r['rotation'],-1) for r in annotations],labels=[r['category'] for r in annotations]),rr.AnyValues(source_token=[r['token'] for r in annotations],instance=[r['instance_token'] for r in annotations],category=[r['category'] for r in annotations]))
        rec.flush(); rec.disconnect(); temporary.replace(destination)
    finally: rec.disconnect(); temporary.unlink(missing_ok=True)
    report=dict(schema=1,scene=SCENE,source_url=URL,source_acquisition_sha256=digest(output/'acquisition.json'),metadata_root=str((root/'v1.0-mini').resolve()),rrd=str(destination.resolve()),rrd_sha256=digest(destination),rrd_bytes=destination.stat().st_size,sdk_version=rr.__version__,source_start_us=start,source_end_us=end,duration_seconds=(end-start)/1e6,timeline='timestamp',frames=rows,cameras=camera_rows,radars=radar_rows,rights=acquisition['rights'],terms_url=acquisition['terms_url'],policy=dict(lidar_rate_hz=10,camera_rate_hz=10,camera_resolution=[640,360],jpeg_quality=85,history_seconds=1,history_max_points=400000,history_dynamic_exclusion='All source vehicle.*,human.*,animal category boxes, interpolated original centers/size/quaternion; 0.15m conservative padding',colors='Rerun reference matplotlib turbo_r distance3–75m',point_partition='Every selected source point stored once: static range stream plus latest-at potentially moving stream'),status='converted_not_app_render_qualified',physical_headset=False)
    write_json(output/'source.provenance.json',report)
    readback=verify_readback(destination,root,meta,all_rows,rows,camera_rows)
    fidelity=dict(schema=1,result='passed',qualification='Original-source conversion checks only; native export, rendering and physical headset remain separate',rrd_sha256=report['rrd_sha256'],source_acquisition_sha256=report['source_acquisition_sha256'],lidar_frames=len(rows),all_points_partitioned_once=all(r['source_points']==r['static_points']+r['moving_points'] for r in rows),peak_history_points=peak,history_point_budget=400000,camera_composition_checks=projection_checks,actual_rrd_readback=readback,source_clock_microseconds_preserved_as_exact_ns=True)
    write_json(output/'fidelity.json',fidelity); print('Converted',destination,report['rrd_bytes'],'bytes',flush=True); return report

def main():
    parser=argparse.ArgumentParser(description=__doc__); sub=parser.add_subparsers(dest='command',required=True)
    acq=sub.add_parser('acquire'); acq.add_argument('--output',type=Path,default=DEFAULT); acq.add_argument('--seed',type=Path)
    conv=sub.add_parser('convert'); conv.add_argument('--output',type=Path,default=DEFAULT)
    args=parser.parse_args()
    if args.command=='acquire': acquire(args.output,args.seed)
    else: convert(args.output)

if __name__=='__main__': main()
