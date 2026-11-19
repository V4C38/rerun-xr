#!/usr/bin/env python3
"""Assemble the freshly rendered Unity store shots and produce PICO upload assets."""
import argparse
import json
from pathlib import Path
import subprocess
import tempfile
import wave

import numpy as np
from PIL import Image

DURATION = 24.5
RATE = 48000
CUTS = (5, 9, 12, 15, 18, 22)
BRAND = Path(__file__).resolve().parents[1] / 'clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/Brand'


def ffmpeg(*args):
    subprocess.run(['ffmpeg', '-hide_banner', '-loglevel', 'error', '-y', *map(str, args)], check=True)


def probe(path):
    return json.loads(subprocess.check_output([
        'ffprobe', '-v', 'error', '-show_format', '-show_streams', '-of', 'json', path
    ]))


def write_score(path):
    time = np.arange(round(DURATION * RATE)) / RATE
    score = np.zeros((time.size, 2))
    for section, (start, end, root) in enumerate(((0, 5, 98), (5, 12, 110), (12, 18, 87.31), (18, 24.5, 98))):
        age = time - start
        envelope = np.clip(age / .55, 0, 1) * np.clip((end - time + .6) / 1.4, 0, 1)
        for channel in range(2):
            phase = 2 * np.pi * (time * root + .12 * np.sin(time * .93 + channel * .8))
            score[:, channel] += .055 * envelope * (np.sin(phase) + .42 * np.sin(1.5 * phase) + .18 * np.sin(4 * phase))
        for beat in np.arange(start + .5, end, .5):
            age = np.maximum(time - beat, 0)
            pulse = (time >= beat) * np.exp(-age * 12) * np.minimum(age * 170, 1)
            pitch = root * (2, 3, 4, 2.5)[round((beat - start) * 2 + section) % 4]
            score += (.038 * np.sin(2 * np.pi * pitch * age) * pulse)[:, None] * np.array([1, .8])
    for cut in (1.1, *CUTS):
        age = np.maximum(time - cut, 0)
        strike = np.exp(-age * 12) * np.minimum(age * 160, 1)
        score += (.12 * strike * np.sin(2 * np.pi * (49 * age + 1.25 * (1 - np.exp(-age * 8)))))[:, None]
    lift = np.clip((time - 1.1) / 1.9, 0, 1)
    scale = np.sin(2 * np.pi * (180 * time + 52 * np.maximum(time - 1.1, 0) ** 2))
    score += (.014 * scale * np.sin(np.pi * lift) ** 2)[:, None]
    score *= (np.clip(time / .12, 0, 1) * np.clip((DURATION - time) / .85, 0, 1))[:, None]
    with wave.open(str(path), 'wb') as output:
        output.setparams((2, 2, RATE, 0, 'NONE', 'not compressed'))
        output.writeframes((np.clip(score, -1, 1) * 32767).astype('<i2').tobytes())


def write_wordmark(path):
    mark = Image.new('RGBA', (628, 110))
    for name, width, x in [('Rerun', 421, 0), ('XR', 196, 432)]:
        with Image.open(BRAND / f'{name}Wordmark.png') as source:
            alpha = source.convert('RGBA').getchannel('A').resize((width, 102), Image.Resampling.LANCZOS)
            logo = Image.new('RGBA', alpha.size, '#f4f8fa')
            logo.putalpha(alpha)
            mark.alpha_composite(logo, (x, 4))
    mark.save(path)


def render(capture, output):
    starting, peak = map(float, (capture / 'scale-proof.txt').read_text().split())
    assert peak >= starting * 1.2, 'Capture did not scale recording data'
    shots = [capture / f'shot-{index:02}.mp4' for index in range(1, 8)]
    frames = [150, 120, 90, 90, 90, 120, 75]
    for shot, expected in zip(shots, frames):
        video = probe(shot)['streams'][0]
        assert (video['width'], video['height'], int(video['nb_frames'])) == (1920, 1080, expected), shot
    output.mkdir(parents=True, exist_ok=True)
    video = output / 'pico-store-sizzle.mp4'
    cover = output / 'pico-store-cover.jpg'
    with tempfile.TemporaryDirectory(prefix='rerun-store-edit-') as staging:
        staging = Path(staging)
        score, logo = staging / 'score.wav', staging / 'wordmark.png'
        write_score(score)
        write_wordmark(logo)
        inputs = [arg for shot in shots for arg in ('-i', shot)]
        graph = ''.join(f'[{i}:v]setpts=PTS-STARTPTS,setsar=1[v{i}];' for i in range(6))
        graph += ('[6:v]setpts=PTS-STARTPTS,setsar=1,eq=brightness=-.05:saturation=.69,'
                  'drawbox=t=fill:color=0x061019@0.59[plate];'
                  '[7:v]format=rgba[mark];[plate][mark]overlay=(W-w)/2:(H-h)/2[v6];')
        graph += ''.join(f'[v{i}]' for i in range(7)) + 'concat=n=7:v=1:a=0[out]'
        ffmpeg(*inputs, '-i', logo, '-i', score, '-filter_complex', graph, '-map', '[out]', '-map', '8:a',
               '-af', 'loudnorm=I=-17:TP=-1.5:LRA=5', '-ar', RATE, '-c:a', 'aac', '-b:a', '192k',
               '-c:v', 'libx264', '-crf', 16, '-maxrate', '22M', '-bufsize', '36M', '-preset', 'fast',
               '-pix_fmt', 'yuv420p', '-color_primaries', 'bt709', '-color_trc', 'bt709', '-colorspace', 'bt709',
               '-movflags', '+faststart', '-t', DURATION, video)
        ffmpeg('-ss', '1.8', '-i', video, '-vf', 'scale=2560:1440:flags=lanczos', '-frames:v', 1, '-q:v', 2, cover)
    metadata = probe(video)
    assert sum(frames) == int(metadata['streams'][0]['nb_frames'])
    assert float(metadata['format']['duration']) == DURATION and video.stat().st_size < 100_000_000
    with Image.open(cover) as image:
        assert image.size == (2560, 1440) and cover.stat().st_size < 5_000_000
    subprocess.run(['ffmpeg', '-v', 'error', '-xerror', '-i', video, '-f', 'null', '-'], check=True)
    print(json.dumps({'video': str(video), 'duration': DURATION, 'bytes': video.stat().st_size,
                      'cover': str(cover), 'observed_scale': [starting, peak]}, indent=2))


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('capture', type=Path)
    parser.add_argument('output', type=Path)
    options = parser.parse_args()
    render(options.capture, options.output)
