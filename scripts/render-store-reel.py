#!/usr/bin/env python3
"""Assemble the freshly rendered Unity store shots and produce PICO upload assets."""
import argparse
import hashlib
import json
from pathlib import Path
import subprocess

from PIL import Image

FPS = 30
WIDTH, HEIGHT = 2160, 1440
RATE = 48000
CUT_FRAMES = (0, 104, 204, 254, 339, 452, 554, 627, 702)
DURATION = CUT_FRAMES[-1] / FPS
TAIL_TRIMS = {5: 3, 6: 5}
MUSIC_SHA256 = '73f5628439c4ebb2a3242f1cf40a194ce3c552caad155646c32dce8b02337d09'
MUSIC_CREDIT = (
    'Music: Singularity (calm) by Vitalezzz, CC0 1.0. '
    'https://opengameart.org/content/singularity-0. Excerpt with fades.'
)


def ffmpeg(*args):
    subprocess.run(['ffmpeg', '-hide_banner', '-loglevel', 'error', '-y', *map(str, args)], check=True)


def probe(path):
    return json.loads(subprocess.check_output([
        'ffprobe', '-v', 'error', '-show_format', '-show_streams', '-of', 'json', path
    ]))


def render(capture, output, music):
    initial, peak = map(float, (capture / 'scale-proof.txt').read_text().split())
    if not (initial * 1.08 <= peak <= initial * 1.50):
        raise ValueError('Capture did not grow recording data by 8–50%')
    with music.open('rb') as source:
        if hashlib.file_digest(source, 'sha256').hexdigest() != MUSIC_SHA256:
            raise ValueError('Music file differs from the credited CC0 source. See docs/PICO_STORE_REEL.md.')

    frames = [end - start for start, end in zip(CUT_FRAMES, CUT_FRAMES[1:])]
    shots = [capture / f'shot-{index:02}.mp4' for index in (1, 2, 3, 4, 7, 5, 8, 9)]
    for index, (shot, expected) in enumerate(zip(shots, frames)):
        expected += TAIL_TRIMS.get(index, 0)
        stream = probe(shot)['streams'][0]
        actual = (stream['width'], stream['height'], stream['avg_frame_rate'], int(stream['nb_frames']))
        if actual != (WIDTH, HEIGHT, f'{FPS}/1', expected):
            raise ValueError(f'{shot} must have {expected} frames at {WIDTH}×{HEIGHT}, {FPS} fps. Found {actual}.')

    output.mkdir(parents=True, exist_ok=True)
    video = output / 'pico-store-sizzle.mp4'
    cover = output / 'pico-store-cover.jpg'
    inputs = [arg for shot in shots for arg in ('-threads', '2', '-i', shot)]
    callouts = {
        0: ('Tracked vehicle', 1.48, 3.15, '84', '125'),
        1: ('Move and scale in 3D', .82, 2.75, '84', 'h-th-95'),
        3: ('Synchronized camera views', .86, 2.62, 'w-tw-95', 'h-th-108'),
        5: ('Expand the workspace', 1.22, 3.03, 'w-tw-95', 'h-th-108'),
    }
    font = Path(__file__).resolve().parents[1] / (
        'clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/Fonts/JetBrainsMono-Regular.ttf'
    )
    filters = []
    for index in range(len(shots)):
        trim = f'trim=end_frame={frames[index]},' if index in TAIL_TRIMS else ''
        chain = f'[{index}:v]{trim}setpts=PTS-STARTPTS,setsar=1'
        if index in callouts:
            label, start, end, x, y = callouts[index]
            chain += (f",drawtext=fontfile='{font}':text='{label}':fontsize=46:"
                      f"x={x}:y={y}:fontcolor=0xeaf3fc:box=1:boxcolor=0x18222e@0.76:"
                      f"boxborderw=16:enable='between(t,{start},{end})'")
        filters.append(chain + f'[v{index}]')
    graph = ';'.join(filters) + ';'
    graph += ''.join(f'[v{i}]' for i in range(len(shots))) + f'concat=n={len(shots)}:v=1:a=0[out]'
    ffmpeg(*inputs, '-i', music,
           '-filter_complex_threads', 2, '-filter_complex', graph, '-map', '[out]', '-map', f'{len(shots)}:a',
           '-af', f'atrim=duration={DURATION},loudnorm=I=-17:TP=-1.5:LRA=5,'
                  f'afade=t=in:d=0.09,afade=t=out:st={DURATION - 1.35}:d=1.35',
           '-ar', RATE, '-c:a', 'aac', '-b:a', '192k', '-metadata', f'comment={MUSIC_CREDIT}',
           '-c:v', 'libx264', '-threads', '6', '-crf', 16, '-maxrate', '22M', '-bufsize', '36M', '-preset', 'fast',
           '-pix_fmt', 'yuv420p', '-color_primaries', 'bt709', '-color_trc', 'bt709', '-colorspace', 'bt709',
           '-movflags', '+faststart', '-t', DURATION, video)
    ffmpeg('-ss', '4.6', '-i', video, '-vf', 'pad=2560:1440:200:0:color=0x404040', '-frames:v', 1, '-q:v', 2, cover)


    metadata = probe(video)
    if int(metadata['streams'][0]['nb_frames']) != CUT_FRAMES[-1]:
        raise ValueError('Output frame count does not match the assembled edit')
    if abs(float(metadata['format']['duration']) - DURATION) > .002 or video.stat().st_size > 100_000_000:
        raise ValueError(f'Output must be {CUT_FRAMES[-1]} frames at {FPS} fps and no larger than 100 MB')
    with Image.open(cover) as image:
        if image.size != (2560, HEIGHT) or cover.stat().st_size > 5_000_000:
            raise ValueError('Cover must be 2560×1440 and no larger than 5 MB')
    subprocess.run(['ffmpeg', '-v', 'error', '-xerror', '-i', video, '-f', 'null', '-'], check=True)
    print(json.dumps({'video': str(video), 'duration': DURATION, 'bytes': video.stat().st_size,
                      'cover': str(cover), 'observed_scale': [initial, peak],
                      'music_credit': MUSIC_CREDIT, 'music_sha256': MUSIC_SHA256}, indent=2))


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('capture', type=Path)
    parser.add_argument('output', type=Path)
    parser.add_argument('--music', type=Path, required=True, help='Downloaded Singularity (calm) MP3')
    options = parser.parse_args()
    render(options.capture, options.output, options.music)
