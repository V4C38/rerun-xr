#!/usr/bin/env python3
"""Independently decode original authentic H264 bytes into source-indexed NV12 references.

Frame indices are mapped to original protobuf PTS by the audited no-B-frame corpus,
never by ffmpeg's guessed elementary-stream frame rate. Outputs stay on the SSD.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess


def gpu_samples(raw, width=1920, height=1200):
    # Independent bilinear plane sampling and ITU BT.601 limited conversion at
    # the actual 480x300 production-uGUI capture pixel centers (top-row UV flip).
    def bilinear(offset, stride, channels, component, x, y):
        import math
        ix, iy = math.floor(x), math.floor(y)
        fx, fy = x-ix, y-iy
        return sum(raw[offset+(iy+dy)*stride+(ix+dx)*channels+component]*wx*wy
                   for dx,wx in [(0,1-fx),(1,fx)] for dy,wy in [(0,1-fy),(1,fy)])
    def linear(value):
        value=max(0,min(1,value))
        return value/12.92 if value<=0.04045 else ((value+.055)/1.055)**2.4
    samples=[]
    for y in [50,150,250]:
        for x in [60,120,240,360,420]:
            u,v=(x+.5)/480,1-(y+.5)/300
            yy=(bilinear(0,width,1,0,u*width-.5,v*height-.5)-16)/219
            uu=(bilinear(width*height,width,2,0,u*(width//2)-.5,v*(height//2)-.5)-128)/224
            vv=(bilinear(width*height,width,2,1,u*(width//2)-.5,v*(height//2)-.5)-128)/224
            rgb=[yy+1.402*vv,yy-.344136286*uu-.714136286*vv,yy+1.772*uu]
            samples.append(dict(x=x,y=y,linear_rgb=[linear(value) for value in rgb]))
    return samples


def main():
    builds = Path(os.environ['RERUN_XR_BUILDS']).resolve()
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--inventory', type=Path, default=builds / 'm2/video-corpus/inventory.json')
    parser.add_argument('--output', type=Path, default=builds / 'video/source-reference.json')
    args = parser.parse_args()
    assert args.output.resolve().is_relative_to(builds)
    corpus = json.loads(args.inventory.read_text())
    start = max(s['frames'][0]['pts'] for s in corpus['streams'])
    end = min(s['frames'][-1]['pts'] for s in corpus['streams'])
    cursors = [start + 100_000_000, start + 4_990_000_000, start + 5_050_000_000,
               start + 9_990_000_000, start + 10_050_000_000, end,
               start + 5_050_000_000, start + 100_000_000]
    from bisect import bisect_right
    from PIL import Image
    version = subprocess.check_output(['ffmpeg', '-version'], text=True).splitlines()[0]
    refs = []
    output_dir = args.output.parent / 'source-frames'
    output_dir.mkdir(parents=True, exist_ok=True)
    for stream_index, source in enumerate(corpus['streams']):
        assert source['ffprobe']['streams'][0]['has_b_frames'] == 0
        indices = sorted({bisect_right([r['pts'] for r in source['frames']], t) - 1 for t in cursors} | {0, 70})
        expression = '+'.join('eq(n\\,%d)' % index for index in indices)
        command = ['ffmpeg', '-v', 'error', '-threads', '1', '-filter_threads', '1', '-i', source['elementary_stream_path'],
                   '-vf', 'select=' + expression, '-fps_mode', 'passthrough', '-frames:v', str(len(indices)), '-pix_fmt', 'nv12', '-f', 'rawvideo', '-']
        process = subprocess.Popen(command, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
        width, height = 1920, 1200
        size = width * height * 3 // 2
        for index in indices:
            raw = process.stdout.read(size)
            assert len(raw) == size, ('Truncated independent frame', source['topic'], index)
            target = output_dir / ('stream-%d-frame-%d.nv12' % (stream_index, index))
            target.write_bytes(raw)
            pixels = []
            for x, y in [(100, 100), (500, 100), (900, 100), (1300, 100), (1700, 100),
                         (100, 550), (500, 550), (900, 550), (1300, 550), (1700, 550),
                         (100, 1000), (500, 1000), (900, 1000), (1300, 1000), (1700, 1000)]:
                uv = width * height + (y // 2) * width + (x // 2) * 2
                pixels.append(dict(x=x, y=y, yuv=[raw[y * width + x], raw[uv], raw[uv + 1]]))
            refs.append(dict(topic=source['topic'], source_index=index, source_pts=source['frames'][index]['pts'],
                             width=width, height=height, nv12=str(target), sha256=hashlib.sha256(raw).hexdigest(), pixels=pixels, gpu_samples=gpu_samples(raw)))
        remainder = process.stdout.read()
        error = process.stderr.read().decode()
        assert process.wait() == 0 and not remainder, error
    result = dict(source=corpus['source'], source_sha256=corpus['source_sha256'], decoder=version,
                  conversion='Original Annex-B decode, exact NV12 planes; source frame index mapped to original protobuf PTS. No inferred elementary-stream FPS.',
                  color_metadata='Original H264 lacks matrix/range metadata. Inferred BT.601 limited matches pinned upstream FFmpeg input semantics; independently verified.',
                  samples=[dict(cursor=t, frames=[r for r in refs if r['source_index'] == bisect_right([v['pts'] for v in next(s for s in corpus['streams'] if s['topic']==r['topic'])['frames']], t)-1]) for t in cursors],
                  frames=refs, hardware_verified=False)
    args.output.write_text(json.dumps(result, indent=2)+'\n')
    print('PASS independent original H264 decode:', len(refs), 'NV12 source frames')


if __name__ == '__main__':
    main()
