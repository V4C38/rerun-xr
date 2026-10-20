#!/usr/bin/env python3
"""Execute original pinned YUV WGSL on Metal; preserve independent float output."""
from pathlib import Path
import hashlib,json,os,shutil,subprocess
root=Path(__file__).resolve().parents[1]
sdk=Path('/Volumes/M2_EXT_1/Development/SDKs/rerun-0.39.0')
scratch=Path(os.environ['RERUN_XR_BUILDS'])/'video-decoder/yuv-oracle'
(scratch/'src').mkdir(parents=True,exist_ok=True)
for name in ['Cargo.toml','Cargo.lock']:shutil.copyfile(root/'tests/oracles/colormap-wgsl'/name,scratch/name)
shutil.copyfile(root/'tests/oracles/video-yuv/main.rs',scratch/'src/main.rs')
shader=sdk/'crates/viewer_support/re_renderer/shader'
source=(shader/'conversions/yuv_converter.wgsl').read_text()
start=source.index('fn srgb_from_yuv(');end=source.index('///',start)
function=source[start:end]
constants='const ERROR_RGBA=vec4f(1.,0.,1.,1.); const COEFFS_IDENTITY=0u; const COEFFS_BT601=1u; const COEFFS_BT709=2u; const YUV_RANGE_LIMITED=0u; const YUV_RANGE_FULL=1u;'
compute="""
@group(0) @binding(0) var<storage,read> inputs:array<vec4f>;
@group(0) @binding(1) var<storage,read_write> outputs:array<vec4f>;
@compute @workgroup_size(64) fn main(@builtin(global_invocation_id) id:vec3u){let count=arrayLength(&inputs);let i=id.x;if i>=count*4u{return;}let standard=i/count;let rgb=srgb_from_yuv(inputs[i%count].xyz,standard/2u+1u,standard%2u);outputs[i]=vec4f(linear_from_srgb(rgb),1.);}
"""
(scratch/'source.wgsl').write_text(constants+(shader/'utils/srgb.wgsl').read_text()+function+compute)
env=dict(os.environ,CARGO_TARGET_DIR=str(Path(os.environ['RERUN_XR_BUILDS'])/'m2/colormap-oracle-target'))
subprocess.run(['cargo','run','--release','--locked','--bin','pinned-colormap-oracle'],cwd=scratch,env=env,check=True)
golden=json.loads((scratch/'golden.json').read_text());golden['source_sha256']=hashlib.sha256(source.encode()).hexdigest();golden['revision']=subprocess.check_output(['git','rev-parse','HEAD'],cwd=sdk,text=True).strip()
(root/'tests/fixtures/video-yuv/pinned-wgsl.json').write_text(json.dumps(golden,indent=2)+'\n')
