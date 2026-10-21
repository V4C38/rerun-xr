#!/usr/bin/env python3
"""Execute exact pinned volume WGSL functions on Metal; external outputs only.
Golden fixture replacement remains an explicit review operation.
"""
import argparse,hashlib,json,os,shutil,subprocess
from pathlib import Path
parser=argparse.ArgumentParser(description=__doc__)
parser.add_argument('--sdk',type=Path,required=True)
parser.add_argument('--scratch',type=Path,required=True)
parser.add_argument('--target-dir',type=Path)
args=parser.parse_args();scratch=args.scratch.resolve()
assert str(scratch).startswith('/Volumes/'), 'Oracle builds must stay on external SSD'
scratch.mkdir(parents=True,exist_ok=True);(scratch/'src').mkdir(exist_ok=True)
shader=args.sdk/'crates/viewer_support/re_renderer/shader';volume=(shader/'volume.wgsl').read_text()
def between(a,b):return volume[volume.index(a):volume.index(b)]
functions=between('fn ray_box_intersection','const MAX_STEPS')+between('fn sample_density','fn volume_ray')+between('struct RaymarchResult','fn raymarch_scene')
colormap='\n'.join(line for line in (shader/'colormap.wgsl').read_text().splitlines() if not line.startswith('#import'))
error=next(line for line in (shader/'types.wgsl').read_text().splitlines() if line.startswith('const ERROR_RGBA ='))
prefix='''struct Ray {origin:vec3f,direction:vec3f};
struct VolumeStyle {value_range:vec2f,optical_density:f32,colormap:u32,gamma:f32};
var<private> volume:VolumeStyle;
const MAX_STEPS:u32=512u;
const MIN_TRANSMITTANCE=0.1;
const PICKING_AND_OUTLINE_ALPHA_CUTOFF=0.08;
@group(0) @binding(2) var density_texture:texture_3d<f32>;
@group(0) @binding(3) var trilinear_sampler_repeat:sampler;
'''
source=error+'\n'+(shader/'utils/srgb.wgsl').read_text()+'\n'+colormap+'\n'+prefix+functions
oracles=Path(__file__).resolve().parent/'oracles'
source+=(oracles/'volume-raymarch-wrapper.wgsl').read_text();(scratch/'source.wgsl').write_text(source)
provenance=dict(revision='da3164fcb09437b5b32375460a8626cd3f960ddd',volume_source_sha256=hashlib.sha256((shader/'volume.wgsl').read_bytes()).hexdigest(),extracted_functions_sha256=hashlib.sha256(functions.encode()).hexdigest(),oracle_shader_sha256=hashlib.sha256(source.encode()).hexdigest(),source_hashes={str(p.relative_to(args.sdk)):hashlib.sha256(p.read_bytes()).hexdigest() for p in [shader/'volume.wgsl',shader/'colormap.wgsl',shader/'utils/srgb.wgsl',shader/'types.wgsl']},max_steps=512,production_cap=128,production_manipulation_cap=64,changes='Harness supplies rays/style and calls exact original functions. No extracted function edits. All16³ regression rays use fewer than128 steps.',authentic_demo_evidence=False,synthetic_regression_fixture=True)
(scratch/'PROVENANCE.json').write_text(json.dumps(provenance,indent=2)+'\n')
shutil.copyfile(oracles/'volume-raymarch.rs',scratch/'src/main.rs');shutil.copyfile(oracles/'volume-raymarch.Cargo.lock',scratch/'Cargo.lock')
(scratch/'Cargo.toml').write_text('''[package]
name="pinned-volume-oracle"
version="0.1.0"
edition="2021"
[dependencies]
wgpu="24"
pollster="0.4"
bytemuck={version="1",features=["derive"]}
serde_json="1"
half="2.7.1"
''')
target=(args.target_dir or (Path(os.environ['RERUN_XR_BUILDS'])/'m5/volume-oracle-target')).resolve()
assert str(target).startswith('/Volumes/'), 'Oracle target must stay on external SSD'
subprocess.run(['cargo','build','--manifest-path',str(scratch/'Cargo.toml'),'--locked','--release','--target-dir',str(target),'-j2'],check=True)
subprocess.run([str(target/'release/pinned-volume-oracle'),str(scratch/'golden.json')],cwd=scratch,check=True)
print(scratch/'golden.json')
