#!/usr/bin/env python3
"""Assemble the freshly rendered Unity store shots and produce PICO upload assets."""
import argparse
import hashlib
import json
from pathlib import Path
import subprocess
import tempfile

from PIL import Image, ImageDraw, ImageFont

FPS = 30
WIDTH, HEIGHT = 2560, 1440
RATE = 48000
CUT_FRAMES = (0, 99, 195, 237, 309, 396, 438, 567, 657, 750)
DURATION = CUT_FRAMES[-1] / FPS
FONT = Path(__file__).resolve().parents[1] / (
    'clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/Fonts/JetBrainsMono-Regular.ttf'
)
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


def write_title(path):
    layer = Image.new('RGBA', (WIDTH, HEIGHT))
    font = ImageFont.truetype(str(FONT), 54)
    ImageDraw.Draw(layer).text(
        (WIDTH // 2, 900), 'makes physical AI data come to life.',
        fill='#f4f8fa', font=font, anchor='mm',
    )
    layer.save(path)


def render(capture, output, music):
    initial, minimum = map(float, (capture / 'scale-proof.txt').read_text().split())
    if not (0 < minimum <= initial * .72):
        raise ValueError('Capture did not shrink recording data by at least 28%')
    with music.open('rb') as source:
        if hashlib.file_digest(source, 'sha256').hexdigest() != MUSIC_SHA256:
            raise ValueError('Music file differs from the credited CC0 source. See docs/PICO_STORE_REEL.md.')

    frames = [end - start for start, end in zip(CUT_FRAMES, CUT_FRAMES[1:])]
    shots = [capture / f'shot-{index:02}.mp4' for index in range(1, len(frames) + 1)]
    for shot, expected in zip(shots, frames):
        stream = probe(shot)['streams'][0]
        actual = (stream['width'], stream['height'], stream['avg_frame_rate'], int(stream['nb_frames']))
        if actual != (WIDTH, HEIGHT, f'{FPS}/1', expected):
            raise ValueError(f'{shot} must have {expected} frames at {WIDTH}×{HEIGHT}, {FPS} fps. Found {actual}.')

    output.mkdir(parents=True, exist_ok=True)
    video = output / 'pico-store-sizzle.mp4'
    cover = output / 'pico-store-cover.jpg'
    with tempfile.TemporaryDirectory(prefix='rerun-store-edit-') as directory:
        staging = Path(directory)
        title = staging / 'title.png'
        write_title(title)
        inputs = [arg for shot in shots for arg in ('-threads', '2', '-i', shot)]
        last = len(shots) - 1
        graph = ''.join(f'[{i}:v]setpts=PTS-STARTPTS,setsar=1[v{i}];' for i in range(last))
        graph += (
            f'[{last}:v]setpts=PTS-STARTPTS,setsar=1[plate];'
            f'[{len(shots)}:v]format=rgba,fade=t=in:s=18:n=9:alpha=1[title];'
            f'[plate][title]overlay=0:0:shortest=1[v{last}];'
        )
        graph += ''.join(f'[v{i}]' for i in range(len(shots))) + f'concat=n={len(shots)}:v=1:a=0[out]'
        ffmpeg(*inputs, '-loop', '1', '-framerate', FPS, '-i', title, '-i', music,
               '-filter_complex_threads', 2, '-filter_complex', graph, '-map', '[out]', '-map', f'{len(shots) + 1}:a',
               '-af', 'atrim=duration=25,loudnorm=I=-17:TP=-1.5:LRA=5,'
                      'afade=t=in:d=0.09,afade=t=out:st=23.65:d=1.35',
               '-ar', RATE, '-c:a', 'aac', '-b:a', '192k', '-metadata', f'comment={MUSIC_CREDIT}',
               '-c:v', 'libx264', '-threads', '6', '-crf', 16, '-maxrate', '22M', '-bufsize', '36M', '-preset', 'fast',
               '-pix_fmt', 'yuv420p', '-color_primaries', 'bt709', '-color_trc', 'bt709', '-colorspace', 'bt709',
               '-movflags', '+faststart', '-t', DURATION, video)
        ffmpeg('-ss', '5.1', '-i', video, '-frames:v', 1, '-q:v', 2, cover)

    metadata = probe(video)
    if int(metadata['streams'][0]['nb_frames']) != CUT_FRAMES[-1]:
        raise ValueError('Output frame count does not match the 25-second edit')
    if float(metadata['format']['duration']) != DURATION or video.stat().st_size > 100_000_000:
        raise ValueError('Output must be exactly 25 seconds and no larger than 100 MB')
    with Image.open(cover) as image:
        if image.size != (WIDTH, HEIGHT) or cover.stat().st_size > 5_000_000:
            raise ValueError('Cover must be 2560×1440 and no larger than 5 MB')
    subprocess.run(['ffmpeg', '-v', 'error', '-xerror', '-i', video, '-f', 'null', '-'], check=True)
    print(json.dumps({'video': str(video), 'duration': DURATION, 'bytes': video.stat().st_size,
                      'cover': str(cover), 'observed_scale': [initial, minimum],
                      'music_credit': MUSIC_CREDIT, 'music_sha256': MUSIC_SHA256}, indent=2))


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('capture', type=Path)
    parser.add_argument('output', type=Path)
    parser.add_argument('--music', type=Path, required=True, help='Downloaded Singularity (calm) MP3')
    options = parser.parse_args()
    render(options.capture, options.output, options.music)
