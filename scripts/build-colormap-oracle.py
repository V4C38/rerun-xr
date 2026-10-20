#!/usr/bin/env python3
"""Execute unmodified pinned Rerun WGSL palettes on Metal, outside the checkout."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import struct
import subprocess

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--sdk', type=Path, required=True)
parser.add_argument('--scratch', type=Path, required=True)
parser.add_argument('--cargo-home', type=Path, required=True)
parser.add_argument('--update-fixtures', action='store_true')
args = parser.parse_args()
root = Path(__file__).resolve().parents[1]
revision = subprocess.check_output(['git', 'rev-parse', 'HEAD'], cwd=args.sdk, text=True).strip()
if revision != 'da3164fcb09437b5b32375460a8626cd3f960ddd':
    raise SystemExit('Oracle requires pinned SDK revision')
shader_root = args.sdk / 'crates/viewer_support/re_renderer/shader'
project = args.scratch.resolve() / 'colormap-oracle'
(project / 'src').mkdir(parents=True, exist_ok=True)
for source, destination in [('Cargo.toml', 'Cargo.toml'), ('Cargo.lock', 'Cargo.lock'), ('main.rs', 'src/main.rs')]:
    shutil.copyfile(root / 'tests/oracles/colormap-wgsl' / source, project / destination)
palette = '\n'.join(line for line in (shader_root / 'colormap.wgsl').read_text().splitlines() if not line.startswith('#import'))
compute = '''
@group(0) @binding(0) var<storage,read> inputs: array<f32>;
@group(0) @binding(1) var<storage,read_write> outputs: array<vec4f>;
@compute @workgroup_size(64) fn main(@builtin(global_invocation_id) id: vec3u) {
let samples = arrayLength(&inputs); let index = id.x;
if index >= samples * 12u { return; }
let which = index / samples + 1u; let t = inputs[index % samples];
outputs[index*2u] = colormap_srgba(which,t);
outputs[index*2u+1u] = colormap_linear(which,t);
}
'''
(project / 'source.wgsl').write_text('const ERROR_RGBA = vec4f(1.0, 0.0, 1.0, 1.0);\n' + (shader_root / 'utils/srgb.wgsl').read_text() + '\n' + palette + compute)
env = dict(os.environ, CARGO_HOME=str(args.cargo_home.resolve()), CARGO_TARGET_DIR=str(args.scratch.resolve() / 'colormap-oracle-target'))
subprocess.run(['cargo', 'run', '--release', '--locked', '--bin', 'pinned-colormap-oracle'], cwd=project, env=env, check=True)
golden = json.loads((project / 'golden.json').read_text())
values = [value for palette in golden['maps'] for row in palette['values'] for kind in ['srgba', 'linear_rgba'] for value in row[kind]]
output = struct.pack('<' + 'f' * len(values), *values)
metadata = {'revision': revision, 'sources': {name: hashlib.sha256((shader_root / name).read_bytes()).hexdigest() for name in ['colormap.wgsl', 'types.wgsl', 'utils/srgb.wgsl']},
            'shader_preprocessing': 'Remove only #import directives; concatenate unmodified srgb.wgsl and colormap.wgsl, ERROR_RGBA constant from types.wgsl; append compute entry.',
            'adapter': golden['adapter'], 'input_t': golden['input_t'], 'layout': 'map1..12, input sample order, sRGBA float4 then linearRGBA float4; IEEE754 little endian; no output clamping',
            'output_sha256': hashlib.sha256(output).hexdigest()}
(project / 'pinned-wgsl-f32.bin').write_bytes(output)
(project / 'pinned-wgsl.json').write_text(json.dumps(metadata, indent=2) + '\n')
# Rectangle normalization oracle includes valid equal/descending ranges and NaN/Inf.
(project / 'src/bin').mkdir(exist_ok=True)
shutil.copyfile(root / 'tests/oracles/colormap-wgsl/normalization.rs', project / 'src/bin/normalization.rs')
normalization_compute = """
@group(0) @binding(0) var<storage,read> inputs: array<vec4f>;
@group(0) @binding(1) var<storage,read_write> outputs: array<vec4f>;
@compute @workgroup_size(64) fn main(@builtin(global_invocation_id) id: vec3u) {
let count=arrayLength(&inputs);let i=id.x;if i>=count{return;}
let raw=inputs[i];let n=(raw.x-raw.y)/(raw.z-raw.y);let g=pow(n,1.0);
outputs[i*2u]=vec4f(n,g,0.0,0.0);outputs[i*2u+1u]=colormap_linear(u32(raw.w),g);
}
"""
(project / 'source-normalization.wgsl').write_text((project / 'source.wgsl').read_text().split('@group(0)')[0] + normalization_compute)
subprocess.run(['cargo', 'run', '--release', '--locked', '--bin', 'normalization'], cwd=project, env=env, check=True)
normalization = json.loads((project / 'normalization-golden.json').read_text())
normalization.update({'revision': revision, 'rectangle_fs_sha256': hashlib.sha256((shader_root / 'rectangle_fs.wgsl').read_bytes()).hexdigest(),
                      'pipeline': 'Original rectangle_fs normalization=(value-lo)/(hi-lo); gamma=pow(normalized,1); original colormap_linear. Inputs/output float bitpatterns preserve NaN/Inf.'})
(project / 'pinned-normalization.json').write_text(json.dumps(normalization, indent=2) + '\n')
if args.update_fixtures:
    destination = root / 'tests/fixtures/colormaps'
    destination.mkdir(exist_ok=True, parents=True)
    for name in ['pinned-wgsl-f32.bin', 'pinned-wgsl.json', 'pinned-normalization.json']:
        shutil.copyfile(project / name, destination / name)
print('Independent original WGSL oracle:', metadata['output_sha256'])
