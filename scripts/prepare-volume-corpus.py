#!/usr/bin/env python3
"""Convert actual CC0 OpenNeuro scans into pinned SDK f16 input, no synthetic data.
NIfTI affine maps voxel centers; Volume3D maps minimum corners. Store that exact
half-cell correction and the full normalized entity matrix (reflection retained).
"""
import argparse,hashlib,json,platform
from pathlib import Path
import nibabel as nib
import numpy as np
parser=argparse.ArgumentParser(description=__doc__)
parser.add_argument('--corpus',type=Path,required=True)
parser.add_argument('--frames',type=int,default=16)
args=parser.parse_args();assert args.frames>0;root=args.corpus.resolve();assert str(root).startswith('/Volumes/')
source_provenance=json.loads((root/'PROVENANCE.json').read_text());output=root/'prepared';output.mkdir(exist_ok=True)
manifest=dict(authentic=True,synthetic=False,source_dataset=source_provenance,python=platform.python_version(),numpy=np.__version__,nibabel=nib.__version__,layout='little-endian f16 [z,y,x], exact source values narrowed to SDK-supported f16',entries=[])
for item in source_provenance['files']:
    source=Path(item['file']);assert hashlib.sha256(source.read_bytes()).hexdigest()==item['sha256']
    image=nib.load(source);units,time_unit=image.header.get_xyzt_units();unit_scale={'meter':1.,'mm':.001,'micron':.000001}[units]
    affine=np.asarray(image.affine,dtype=np.float64);columns=affine[:3,:3];spacing=np.linalg.norm(columns,axis=0);orientation=columns/spacing
    minimum=(affine[:3,3]-.5*columns.sum(axis=1))*unit_scale;world=np.column_stack([orientation,minimum]);raw=np.asanyarray(image.dataobj)
    assert np.isfinite(raw).all(), 'Nonfinite source must be recorded explicitly rather than replaced'
    assert float(np.max(np.abs(raw)))<=65504, 'Source exceeds f16 finite range; do not silently clamp'
    count=min(args.frames,raw.shape[3]) if raw.ndim==4 else 1
    zooms=image.header.get_zooms();tr=float(zooms[3]) if raw.ndim==4 else 0
    if raw.ndim==4: assert time_unit in ('sec','msec','usec') and np.isfinite(tr) and tr>0, 'A real time unit and positive TR are required'
    time_scale={'sec':1.,'msec':.001,'usec':.000001}[time_unit] if raw.ndim==4 else 1.
    scalar_min=float(raw[..., :count].min()) if raw.ndim==4 else float(raw.min());scalar_max=float(raw[..., :count].max()) if raw.ndim==4 else float(raw.max())
    entry=dict(path='/mri/bold' if raw.ndim==4 else '/mri/t1',source=source.name,source_sha256=item['sha256'],source_shape=list(raw.shape),source_datatype=str(raw.dtype),source_affine=affine.tolist(),source_units=[units,time_unit],source_qform_code=int(image.header['qform_code']),source_sform_code=int(image.header['sform_code']),voxel_size=(spacing*unit_scale).tolist(),root_from_entity=world.flatten(order='F').tolist(),tensor_dimensions=list(raw.shape[:3][::-1]),source_value_range=[scalar_min,scalar_max],valuerange=[float(np.float16(scalar_min)),float(np.float16(scalar_max))],range_provenance="finite extrema after documented SDK-required f16 narrowing, preventing artificial out-of-range holes",gamma=1.,optical_density=8.,colormap=1,frames=[])
    for index in range(count):
        values=raw[...,index] if raw.ndim==4 else raw
        volume=np.ascontiguousarray(values.transpose(2,1,0),dtype='<f2');name=('bold-%03d.f16'%index) if raw.ndim==4 else 't1.f16';body=volume.tobytes();(output/name).write_bytes(body)
        max_error=float(np.max(np.abs(volume.astype(np.float32)-values.transpose(2,1,0).astype(np.float32))))
        entry['frames'].append(dict(file=name,source_frame=index,time_ns=round((float(image.header['toffset'])+index*tr)*time_scale*1e9),bytes=len(body),sha256=hashlib.sha256(body).hexdigest(),f16_max_abs_error=max_error,source_min=float(values.min()),source_max=float(values.max())))
    manifest['entries'].append(entry)
(output/'manifest.json').write_text(json.dumps(manifest,indent=2)+'\n');print(output/'manifest.json')
