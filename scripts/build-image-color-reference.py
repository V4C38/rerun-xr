#!/usr/bin/env python3
"""Run unmodified pinned normalization/color WGSL over independent input bits.
Outputs stay on external SSD. This generator imports no production converter.
"""
import argparse, hashlib, json, os, shutil, struct, subprocess
from pathlib import Path
parser=argparse.ArgumentParser(description=__doc__)
parser.add_argument('--sdk',type=Path,required=True)
parser.add_argument('--scratch',type=Path,required=True)
args=parser.parse_args(); scratch=args.scratch.resolve()
assert str(scratch).startswith('/Volumes/'), 'Oracle outputs must remain on SSD'
(scratch/'src').mkdir(parents=True,exist_ok=True)
repo=Path(__file__).resolve().parent.parent
shader=args.sdk/'crates/viewer_support/re_renderer/shader'
rectangle=(shader/'rectangle_fs.wgsl').read_text();srgb=(shader/'utils/srgb.wgsl').read_text()
prefix='const ERROR_RGBA=vec4f(1.0,0.0,1.0,1.0);\nconst TEXTURE_ALPHA_OPAQUE=1u;const TEXTURE_ALPHA_SEPARATE_ALPHA=2u;const TEXTURE_ALPHA_ALREADY_PREMULTIPLIED=3u;\nstruct RectInfo {range_min_max:vec2f,decode_srgb:u32,bgra_to_rgba:u32,texture_alpha:u32};\nvar<private> rect_info:RectInfo;\n'
source=prefix+srgb+'\n'+rectangle[rectangle.index('fn normalize_range'):rectangle.index('/// Takes a floating point texel coordinate')]+'''\nstruct Case {sampled:vec4f,range:vec4f,flags:vec4u};
@group(0)@binding(0)var<storage,read>cases:array<Case>;
@group(0)@binding(1)var<storage,read_write>outputs:array<vec4f>;
@compute @workgroup_size(64)fn main(@builtin(global_invocation_id)id:vec3u){
 let i=id.x;if(i>=arrayLength(&cases)){return;}let c=cases[i];
 rect_info.range_min_max=c.range.xy;rect_info.decode_srgb=c.flags.x;rect_info.bgra_to_rgba=c.flags.y;rect_info.texture_alpha=c.flags.z;
 outputs[i]=decode_color(c.sampled);
}
'''
(scratch/'original-color.wgsl').write_text(source)
inputs=json.loads((repo/'tests/fixtures/image-formats/color-decode-inputs.json').read_text())
(scratch/'cases.json').write_text(json.dumps(inputs));(scratch/'cases.bin').write_bytes(b''.join(struct.pack('<12I',*case['source_display_bits']) for case in inputs))
shutil.copy2(repo/'scripts/oracles/color-decode.rs',scratch/'src/main.rs');shutil.copy2(repo/'scripts/oracles/pixel-formats.Cargo.lock',scratch/'Cargo.lock')
(scratch/'Cargo.toml').write_text('[package]\nname="pinned-colormap-oracle"\nversion="0.1.0"\nedition="2021"\n[dependencies]\nwgpu="24"\npollster="0.4"\nbytemuck={version="1",features=["derive"]}\nserde_json="1"\n')
target=Path(os.environ['RERUN_XR_BUILDS'])/'m2/pixel-format-oracle-target'
subprocess.run(['cargo','build','--manifest-path',str(scratch/'Cargo.toml'),'--locked','--release','--target-dir',str(target),'-j2'],check=True)
subprocess.run([str(target/'release/pinned-colormap-oracle')],cwd=scratch,check=True)
(scratch/'COLOR_PROVENANCE.json').write_text(json.dumps(dict(revision='da3164fcb09437b5b32375460a8626cd3f960ddd',cases=len(inputs),sources={str(path):hashlib.sha256(path.read_bytes()).hexdigest() for path in [shader/'rectangle_fs.wgsl',shader/'utils/srgb.wgsl']},generated_shader_sha256=hashlib.sha256(source.encode()).hexdigest()),indent=2)+'\n')
print(scratch/'golden.json')
