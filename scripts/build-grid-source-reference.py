#!/usr/bin/env python3
"""Independent original-palette oracle over real DimOS-derived source arrays.

Uses rustc against the unmodified pinned re_renderer CPU palette source, because
VoxelGridMap uses that CPU RGBA8 path (depth panels instead use WGSL palettes).
No grid extraction, meshing or Unity renderer implementation is imported.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import struct
import subprocess


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('--sdk', type=Path, required=True)
    p.add_argument('--corpus', type=Path, required=True)
    p.add_argument('--scratch', type=Path, required=True)
    args = p.parse_args()
    root = Path(__file__).resolve().parents[1]
    sdk, corpus, scratch = args.sdk.resolve(), args.corpus.resolve(), args.scratch.resolve()
    ssd = Path(os.environ['RERUN_XR_BUILDS']).parent.resolve()
    if not all(path.is_relative_to(ssd) for path in (sdk, corpus, scratch)):
        p.error('All oracle inputs and artifacts must remain on external SSD')
    revision = subprocess.check_output(['git', '-C', str(sdk), 'rev-parse', 'HEAD'], text=True).strip()
    if revision != 'da3164fcb09437b5b32375460a8626cd3f960ddd':
        raise ValueError('Requires pinned source revision')
    original = sdk / 'crates/viewer_support/re_renderer/src/colormap.rs'
    manifest = json.loads((corpus / 'manifest.json').read_text())
    provenance = json.loads((corpus / 'derived.provenance.json').read_text())
    if sha(corpus / 'derived.rrd') != provenance['output_sha256']:
        raise ValueError('RRD checksum differs from provenance')
    values = sorted({v[0] for row in manifest['snapshots'] for v in struct.iter_unpack('<f', (corpus / row['values']).read_bytes())})
    scratch.mkdir(parents=True, exist_ok=True)
    harness = scratch / 'palette.rs'
    # Include the original complete module directly. The optimization flag merely
    # selects its normal release debug-assertion behavior, matching production.
    harness.write_text('#[path=' + json.dumps(str(original)) + '] mod original;\n' + '''
fn main() {
    for value in std::env::args().skip(1) {
        let value:f32=value.parse().unwrap();
        let t=(value-(-0.5f32))/(2.0f32-(-0.5f32));
        let c=original::colormap_srgba(original::Colormap::Turbo,t);
        println!("height {} {} {} {} {}",value.to_bits(),c[0],c[1],c[2],c[3]);
    }
    for value in [0u8,100,255] {
        let c=original::colormap_srgba(original::Colormap::RvizMap,f32::from(value)/255.0);
        println!("grid {} {} {} {} {}",value,c[0],c[1],c[2],c[3]);
    }
}
''')
    deps = Path(os.environ['CARGO_TARGET_DIR']) / 'debug/deps'
    command = ['rustc', '--edition=2024', '-O', '-C', 'debug-assertions=off', '-A', 'dead_code', str(harness), '-o', str(scratch / 'palette'), '-L', 'dependency=' + str(deps)]
    for crate in ('glam', 'serde', 're_log'):
        libraries = sorted(deps.glob('lib' + crate + '-*.rlib'), key=lambda path: path.stat().st_mtime, reverse=True)
        if not libraries:
            raise ValueError('Build the pinned server once before this oracle: missing ' + crate)
        command.extend(['--extern', crate + '=' + str(libraries[0])])
    subprocess.run(command, check=True)
    output = subprocess.check_output([str(scratch / 'palette'), *map(repr, values)], text=True)
    height_colors, grid_colors = {}, {}
    for line in output.splitlines():
        kind, value, *color = line.split()
        (height_colors if kind == 'height' else grid_colors)[value] = list(map(int, color))
    samples = []
    for row in manifest['snapshots']:
        raw = (corpus / row['grid']).read_bytes()
        expected = bytes(channel for value in raw for channel in grid_colors[str(value)])
        rgba = corpus / (row['grid'] + '.expected-rgba')
        rgba.write_bytes(expected)
        samples.append({**row, 'grid_rgba': rgba.name, 'grid_rgba_sha256': sha(rgba)})
    reference = {'synthetic': False, 'source': str(corpus / 'derived.rrd'),
        'source_sha256': provenance['output_sha256'], 'original_recording_sha256': manifest['source_sha256'],
        'revision': revision, 'original_palette_sha256': sha(original),
        'oracle': 'Unmodified pinned colormap.rs included by rustc release harness; original ReplayStream/DimOS-derived arrays, no extraction or renderer imports',
        'producer_sha256': sha(Path(__file__)), 'height_colors_f32bits': height_colors,
        'voxel_size': manifest['derivation']['voxel_size'], 'uniform_boxes_rgba': [80, 179, 255, 255],
        'snapshots': samples, 'source_frames': len(manifest['inputs']),
        'genuine_removed_cells': sum(row['removed_cells'] for row in samples),
        'license': manifest['license']}
    (corpus / 'source-reference.json').write_text(json.dumps(reference, indent=2) + '\n')
    print(json.dumps({'snapshots': len(samples), 'height_values': len(height_colors), 'reference': str(corpus / 'source-reference.json')}))


if __name__ == '__main__':
    main()
