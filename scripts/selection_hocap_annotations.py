#!/usr/bin/env python3
"""Read released HO-Cap annotations without MANO models or GPL toolkit imports.

HF image TAR members ending .label.npy actually contain compressed NPZ files.
Hand rows follow publisher image_label_viewer.py's mano_sides[idx] convention;
segmentation values are sequence slots, not offsets into filtered class names.
"""
from __future__ import annotations
import argparse
from contextlib import closing
import hashlib
import io
import json
from pathlib import Path
import tarfile
import zipfile

import selection_hocap as hocap

PUBLISHER_COMMIT = '576c63ebf3b84dfec8744ba0f021234213bf0dab'
HAND_ORDER_SOURCE = f'https://github.com/IRVLUTD/HO-Cap/blob/{PUBLISHER_COMMIT}/examples/image_label_viewer.py'
CHAINS = ((0,1,2,3,4),(0,5,6,7,8),(0,9,10,11,12),(0,13,14,15,16),(0,17,18,19,20))
REQUIRED = {'cam_K','obj_poses','hand_joints_3d','hand_joints_2d','seg_mask','obj_class_inds','obj_class_names'}


def quaternion_matrix(q):
    import numpy as np
    q = np.asarray(q,dtype=float)
    if q.shape != (4,) or not np.isfinite(q).all() or abs(np.linalg.norm(q)-1)>1e-3:
        raise ValueError('Invalid original XYZW quaternion')
    x,y,z,w = q/np.linalg.norm(q)
    return np.array([[1-2*(y*y+z*z),2*(x*y-z*w),2*(x*z+y*w)],
                     [2*(x*y+z*w),1-2*(x*x+z*z),2*(y*z-x*w)],
                     [2*(x*z-y*w),2*(y*z+x*w),1-2*(x*x+y*y)]])


def load_npz(payload):
    """Bound decompression and disallow pickled objects despite .npy filename."""
    import numpy as np
    if len(payload)>2*1024**2: raise ValueError('Annotation member exceeds bound')
    with zipfile.ZipFile(io.BytesIO(payload)) as archive:
        if len(archive.infolist())>20 or sum(i.file_size for i in archive.infolist())>2*1024**2:
            raise ValueError('Annotation NPZ exceeds decompression bounds')
    with np.load(io.BytesIO(payload),allow_pickle=False) as archive:
        if set(archive.files)!=REQUIRED: raise ValueError('Unexpected annotation keys')
        return {name:archive[name] for name in archive.files}


def transform_label(label,camera,meta,object_reference):
    """Convert original camera-frame metre annotations into calibrated world."""
    import numpy as np
    sides = meta['mano_sides'];objects=meta['object_ids'];n=len(objects);h=len(sides)
    expected={'cam_K':(3,3),'obj_poses':(n,4,4),'hand_joints_3d':(h,21,3),'hand_joints_2d':(h,21,2),
              'seg_mask':(int(meta['realsense']['height']),int(meta['realsense']['width']))}
    for name,shape in expected.items():
        if label[name].shape!=shape: raise ValueError('Unexpected source annotation shape: '+name)
    intr=camera['intrinsics']['color'];K=np.array([[intr['fx'],0,intr['ppx']],[0,intr['fy'],intr['ppy']],[0,0,1]])
    if not np.allclose(label['cam_K'],K,rtol=0,atol=1e-3): raise ValueError('NPZ intrinsics disagree with released camera calibration')
    if label['seg_mask'].dtype!=np.uint8 or not set(np.unique(label['seg_mask']))<=set(range(n+h+1)):
        raise ValueError('Invalid sequence-slot segmentation IDs')
    if label['obj_class_inds'].ndim!=1 or label['obj_class_names'].shape!=label['obj_class_inds'].shape:
        raise ValueError('Invalid filtered class metadata')
    names=[str(s) for s in label['obj_class_names']]
    all_names=objects+[s.upper()+'_HAND' for s in sides]
    if any(name not in all_names for name in names): raise ValueError('Unexpected source class name')
    T=np.asarray(camera['camera_to_world'],dtype=float)
    xyz=np.asarray(label['hand_joints_3d'],dtype=float)
    valid3=np.isfinite(xyz).all(axis=-1)&(xyz[...,2]>0)&~np.all(xyz==-1,axis=-1)
    world=xyz@T[:3,:3].T+T[:3,3]
    uv=np.asarray(label['hand_joints_2d'])
    valid2=valid3&np.isfinite(uv).all(axis=-1)&(uv>=0).all(axis=-1)&(uv[...,0]<meta['realsense']['width'])&(uv[...,1]<meta['realsense']['height'])
    projected=xyz@np.asarray(label['cam_K']).T
    with np.errstate(divide='ignore',invalid='ignore'): projected=projected[...,:2]/projected[...,2:]
    projection_error=float(np.max(np.abs(projected[valid2]-uv[valid2]))) if valid2.any() else None
    if projection_error is not None and projection_error>1.02: raise ValueError('3D/2D labels fail original integer-pixel projection agreement')
    poses=np.asarray(label['obj_poses'],dtype=float)
    valid_obj=np.isfinite(poses).all(axis=(1,2))&np.all(np.isclose(poses[:,3,:],[0,0,0,1],atol=1e-6),axis=1)
    world_poses=T@poses
    errors=[]
    for i in range(n):
        if valid_obj[i]:
            original=np.eye(4);original[:3,:3]=quaternion_matrix(object_reference[i,:4]);original[:3,3]=object_reference[i,4:]
            err=float(np.max(np.abs(world_poses[i]-original)));errors.append(err)
            if err>2e-4: raise ValueError('Camera-to-world object labels disagree with original sequence poses/metres')
    # Keep invalid slots as explicit nulls when serialized; emitter sends clears.
    return dict(hand_sides=sides,object_ids=objects,hands_world=world,hand_valid_3d=valid3,hands_2d=uv,hand_valid_2d=valid2,
        object_world_poses=world_poses,object_valid=valid_obj,seg_mask=label['seg_mask'],
        classes=[dict(global_class_id=int(i),name=str(name),sequence_mask_id=all_names.index(str(name))+1) for i,name in zip(label['obj_class_inds'],names)],
        validation=dict(projection_max_error_px=projection_error,object_pose_max_error=float(max(errors)) if errors else None,
                        units='metres; same released camera_to_world as millimetre-depth/1000 backprojection',hand_order_source=HAND_ORDER_SOURCE))


class AnnotationSource:
    def __init__(self,root,archive,verify_pin=True):
        import numpy as np
        self.root=Path(root);self.archive=Path(archive)
        self.meta=hocap.load_yaml(self.root/hocap.SEQUENCE/'meta.yaml')
        if self.meta['subject_id']!='subject_5' or self.meta['num_frames']!=791: raise ValueError('Wrong selected source sequence')
        if verify_pin and (self.archive.stat().st_size!=hocap.ARTIFACTS['images'][1] or hocap.digest(self.archive)!=hocap.ARTIFACTS['images'][2]):
            raise ValueError('Original source image/annotation TAR differs from pin')
        self.cameras=hocap.calibration(self.root,self.meta)
        paths=[self.root/hocap.SEQUENCE/'meta.yaml',self.root/hocap.SEQUENCE/'poses_o.npy',self.root/'calibration/extrinsics'/self.meta['extrinsics']]
        paths += [self.root/'calibration/intrinsics'/(serial+'.yaml') for serial in self.cameras]
        self.source_files=[dict(path=str(path.relative_to(self.root)),sha256=hocap.digest(path),bytes=path.stat().st_size) for path in paths]
        self.object_poses=np.load(self.root/hocap.SEQUENCE/'poses_o.npy',allow_pickle=False)
        if self.object_poses.shape!=(len(self.meta['object_ids']),791,7): raise ValueError('Unexpected original object pose shape')
        self.tar=tarfile.open(self.archive,'r:')
        self.members={m.name:m for m in self.tar if m.isfile()}

    def close(self): self.tar.close()
    def __enter__(self):return self
    def __exit__(self,*args):self.close()

    def frame(self,index,serial):
        if serial not in self.cameras or not 0<=index<self.meta['num_frames']: raise ValueError('Camera/frame outside selected sequence')
        name=f'{serial}-{index:06d}.label.npy'
        if name not in self.members:
            return dict(frame_index=index,serial=serial,available=False,reason='publisher label missing; clear overlays')
        member=self.members[name]
        if member.size>2*1024**2:raise ValueError('Annotation member exceeds bound')
        with self.tar.extractfile(member) as reader:payload=reader.read(2*1024**2+1)
        label=load_npz(payload)
        result=transform_label(label,self.cameras[serial],self.meta,self.object_poses[:,index])
        result.update(frame_index=index,serial=serial,available=True,source_member=name,source_member_sha256=hashlib.sha256(payload).hexdigest(),
                      source_archive_sha256=hocap.ARTIFACTS['images'][2])
        return result


def log_annotation_frame(recording,frame,*,log_world=True,log_camera=True,log_mask=False):
    """Append source annotations to caller's same-identity recording container."""
    import numpy as np
    import rerun as rr
    recording.set_time('frame_index',sequence=frame['frame_index'])
    world='/world/workbench/annotations';camera='/world/cameras/'+frame['serial']+'/annotations'
    if not frame['available']:
        if log_world:recording.log(world,rr.Clear(recursive=True))
        if log_camera:recording.log(camera,rr.Clear(recursive=True))
        return
    colors={'right':[255,190,70],'left':[80,200,255]}
    for i,side in enumerate(frame['hand_sides']):
        color=colors.get(side,[220,160,255])
        if log_world:
            path=world+'/hands/'+side;valid=frame['hand_valid_3d'][i];points=frame['hands_world'][i]
            if not valid.any():recording.log(path,rr.Clear(recursive=True))
            if valid.any():
                recording.log(path+'/joints',rr.Points3D(points[valid].astype(np.float32),colors=color,radii=0.004))
                edges=[points[[a,b]].astype(np.float32) for chain in CHAINS for a,b in zip(chain,chain[1:]) if valid[a] and valid[b]]
                if edges:recording.log(path+'/bones',rr.LineStrips3D(edges,colors=color,radii=0.002))
                else:recording.log(path+'/bones',rr.Clear(recursive=True))
        if log_camera:
            path=camera+'/hands/'+side;valid=frame['hand_valid_2d'][i];points=frame['hands_2d'][i]
            if not valid.any():recording.log(path,rr.Clear(recursive=True))
            if valid.any():
                recording.log(path+'/joints',rr.Points2D(points[valid],colors=color,radii=3))
                edges=[points[[a,b]] for chain in CHAINS for a,b in zip(chain,chain[1:]) if valid[a] and valid[b]]
                if edges:recording.log(path+'/bones',rr.LineStrips2D(edges,colors=color,radii=1.5))
                else:recording.log(path+'/bones',rr.Clear(recursive=True))
    if log_world:
        for i,name in enumerate(frame['object_ids']):
            path=world+'/objects/'+name
            if not frame['object_valid'][i]:recording.log(path,rr.Clear(recursive=True))
            if frame['object_valid'][i]:
                matrix=frame['object_world_poses'][i]
                recording.log(path,rr.Transform3D(translation=matrix[:3,3],mat3x3=matrix[:3,:3]))
                recording.log(path+'/axes',rr.Arrows3D(origins=[[0,0,0]]*3,vectors=np.eye(3)*0.05,colors=[[255,80,80],[80,255,120],[80,130,255]],radii=0.002))
                recording.log(path+'/identity',rr.Points3D([[0,0,0]],colors=[220,160,255],radii=0.008,labels=[name]))
    if log_mask:
        descriptions=[rr.AnnotationInfo(id=0,label='background')]+[rr.AnnotationInfo(id=c['sequence_mask_id'],label=c['name']) for c in frame['classes']]
        recording.log(camera+'/segmentation',rr.AnnotationContext(descriptions))
        recording.log(camera+'/segmentation',rr.SegmentationImage(frame['seg_mask']))


def json_safe(value):
    import numpy as np
    if isinstance(value,np.ndarray):return json_safe(value.tolist())
    if isinstance(value,dict):return {k:json_safe(v) for k,v in value.items()}
    if isinstance(value,(list,tuple)):return [json_safe(v) for v in value]
    if isinstance(value,float) and not np.isfinite(value):return None
    return value


def extract(root,archive,output,start=45,stop=495,step=3):
    """Write small JSON overlay inputs, preserving original per-camera NPZ bytes."""
    import numpy as np
    output=Path(output)
    if output.exists():raise ValueError('Supply a new annotation output directory')
    if start<0 or stop>791 or start>=stop or step<1:raise ValueError('Invalid source frame selection')
    output.mkdir(parents=True)
    frames=[];max_cross=0.;max_proj=0.;max_pose=0.;invalid2=0
    with AnnotationSource(root,archive) as source:
        for index in range(start,stop,step):
            canonical=None
            for serial in source.cameras:
                item=source.frame(index,serial)
                if item['available']:
                    valid=item['hand_valid_3d']
                    if canonical is None:canonical=(item['hands_world'].copy(),valid.copy())
                    else:
                        both=valid&canonical[1]
                        if both.any():max_cross=max(max_cross,float(np.max(np.abs(item['hands_world'][both]-canonical[0][both]))))
                    max_proj=max(max_proj,item['validation']['projection_max_error_px'] or 0)
                    max_pose=max(max_pose,item['validation']['object_pose_max_error'] or 0)
                    invalid2+=int((~item['hand_valid_2d']).sum())
                    # Exact original compressed archive member, renamed .npz only.
                    member=source.members[item['source_member']]
                    path=output/'labels'/serial/f'{index:06d}.npz';path.parent.mkdir(parents=True,exist_ok=True)
                    with source.tar.extractfile(member) as reader:path.write_bytes(reader.read())
                    item['segmentation']=dict(npz=str(path.relative_to(output)),key='seg_mask',dtype='uint8',shape=list(item['seg_mask'].shape),sha256=hashlib.sha256(item['seg_mask'].tobytes()).hexdigest())
                    del item['seg_mask']
                frames.append(json_safe(item))
    if max_cross>2e-4:raise ValueError('Camera world-coordinate hand annotations disagree')
    report=dict(schema=1,sequence=hocap.SEQUENCE,source_revision=hocap.REVISION,source_archive_sha256=hocap.ARTIFACTS['images'][2],
        selection=dict(start=start,stop_exclusive=stop,step=step),timeline='original frame_index; no fabricated sensor duration',
        hand_order_source=HAND_ORDER_SOURCE,mano_models_used=False,toolkit_imported=False,license='dataset CC-BY-4.0; preserve attribution',
        source_file_bindings=source.source_files,
        extraction='NPZ payloads originally named .label.npy in publisher image TAR; poses_m contains MANO parameters, not 3D joints',
        validation=dict(cross_camera_hand_world_max_error_m=max_cross,projection_max_error_px=max_proj,object_pose_max_error=max_pose,invalid_2d_joint_slots=invalid2),frames=frames)
    hocap.write_json(output/'annotations.json',report)
    return {k:v for k,v in report.items() if k!='frames'}


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('root',type=Path);parser.add_argument('--archive',type=Path,required=True);parser.add_argument('--output',type=Path,required=True)
    parser.add_argument('--start',type=int,default=45);parser.add_argument('--stop',type=int,default=495);parser.add_argument('--step',type=int,default=3)
    args=parser.parse_args();print(json.dumps(extract(args.root,args.archive,args.output,args.start,args.stop,args.step),indent=2))


if __name__=='__main__':main()
