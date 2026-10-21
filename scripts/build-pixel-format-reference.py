#!/usr/bin/env python3
"""Run original pinned YUV/Bayer WGSL on Metal, without production decoders.

Outputs remain in external scratch. Review regenerated golden JSON before copying
it into tests/fixtures/image-formats; this script never overwrites that fixture.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess

parser=argparse.ArgumentParser(description=__doc__)
parser.add_argument('--sdk',type=Path,required=True)
parser.add_argument('--scratch',type=Path,required=True)
parser.add_argument('--edge-dimensions',action='store_true',help='Original I4202x2/4x6 packed-row edge cases')
args=parser.parse_args()
args.scratch=args.scratch.resolve()
assert str(args.scratch).startswith('/Volumes/'), 'Oracle build must remain on external SSD'
args.scratch.mkdir(parents=True,exist_ok=True)
shader=args.sdk/'crates/viewer_support/re_renderer/shader/conversions'
provenance=dict(revision='da3164fcb09437b5b32375460a8626cd3f960ddd',scope='Unmodified original GPU conversion functions and addressing; compute wrapper only',pixel_shader_sources={})
for stem in ['yuv','bayer']:
    path=shader/(stem+'_converter.wgsl')
    original=path.read_text()
    provenance['pixel_shader_sources'][str(path)]=hashlib.sha256(original.encode()).hexdigest()
    source='const ERROR_RGBA=vec4f(1.,0.,1.,1.);\n'+'\n'.join(line for line in original[:original.index('@fragment')].splitlines() if not line.startswith('#import'))
    source+='''
@group(0)@binding(2)var<storage,read_write>output:array<vec4f>;
@compute @workgroup_size(4,4)fn main(@builtin(global_invocation_id)id:vec3u){
 let coords=id.xy;if(any(coords>=vec2u(4,4))){return;}
'''
    source+=('let yuv=sample_yuv(uniform_buffer.yuv_layout,input_texture,coords,uniform_buffer.target_texture_size);output[id.y*4u+id.x]=vec4f(srgb_from_yuv(yuv,uniform_buffer.yuv_matrix_coefficients,uniform_buffer.yuv_range),1.);' if stem=='yuv' else 'output[id.y*4u+id.x]=vec4f(demosaic(coords)/255.,1.);')+'\n}\n'
    if args.edge_dimensions and stem=='yuv':
        source=source.replace('coords>=vec2u(4,4)','coords>=uniform_buffer.target_texture_size').replace('id.y*4u+id.x','id.y*uniform_buffer.target_texture_size.x+id.x')
    (args.scratch/('original-'+stem+'.wgsl')).write_text(source)
repo=Path(__file__).resolve().parent
(args.scratch/'src/bin').mkdir(parents=True,exist_ok=True)
binary='pixel_edges' if args.edge_dimensions else 'pixel_formats'
shutil.copy2(repo/('oracles/pixel-edges.rs' if args.edge_dimensions else 'oracles/pixel-formats.rs'),args.scratch/('src/bin/'+binary+'.rs'))
shutil.copy2(repo/'oracles/pixel-formats.Cargo.lock',args.scratch/'Cargo.lock')
(args.scratch/'Cargo.toml').write_text('''[package]
name="pinned-colormap-oracle"
version="0.1.0"
edition="2021"
[dependencies]
wgpu="24"
pollster="0.4"
bytemuck={version="1",features=["derive"]}
serde_json="1"
''')
target=Path(os.environ['RERUN_XR_BUILDS'])/'m2/pixel-format-oracle-target'
subprocess.run(['cargo','build','--manifest-path',str(args.scratch/'Cargo.toml'),'--locked','--release','--target-dir',str(target),'--bin',binary,'-j2'],check=True)
subprocess.run([str(target/'release'/binary)],cwd=args.scratch,check=True)
(args.scratch/'PROVENANCE.json').write_text(json.dumps(provenance,indent=2)+'\n')
print(args.scratch/('pixel-edge-golden.json' if args.edge_dimensions else 'pixel-formats-golden.json'))
