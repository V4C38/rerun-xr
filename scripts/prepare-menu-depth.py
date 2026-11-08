#!/usr/bin/env python3
"""Bake/verify curated menu depth. Run with the external menu-depth Python environment through scripts/dev.

Inference uses only the pinned Apache-2.0 Small model; no model or inference dependency ships in the app.
Use Python 3.12 with scripts/menu-depth-requirements.txt in Development/Caches/python/menu-depth.
Clone https://github.com/DepthAnything/Depth-Anything-V2 into --cache/Depth-Anything-V2 at CODE_REVISION.
Download depth_anything_v2_vits.pth from
https://huggingface.co/depth-anything/Depth-Anything-V2-Small/resolve/MODEL_REVISION/depth_anything_v2_vits.pth
into --cache (replace MODEL_REVISION with the constant below). Both identities are verified before inference.
Then scripts/dev run -- <environment>/bin/python scripts/prepare-menu-depth.py --generate.
Without --generate, only source/asset verification runs; no torch/model/network access is required.
"""
from __future__ import annotations
import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import uuid

ROOT = Path(__file__).resolve().parents[1]
RESOURCES = ROOT / 'clients/unity/Assets/RerunXRUnityClient/Resources'
OUTPUT = RESOURCES / 'RerunXR/MenuDepth'
CODE_REVISION = 'a561b849ebae10a6f5ef49e26c83cbbcd36c71bf'
MODEL_REVISION = '03876f8651c73a60fe4c2c48294e09fcb6838fcf'
WEIGHT_SHA256 = '715fade13be8f229f8a70cc02066f656f2423a59effd0579197bbf57860e1378'
SOURCES = [('MenuHero', 'RerunXR/Brand/MenuHero', '.jpg', .020),
           *[(name, 'RerunXR/Examples/' + name, '.png', .008)
             for name in ('go2-moving', 'arkit-scenes', 'dicom-mri', 'urdf')]]


def digest(path):
    return hashlib.sha256(Path(path).read_bytes()).hexdigest()


def meta(path, texture=False):
    path = Path(path)
    target = path.with_name(path.name + '.meta')
    if target.exists():
        return
    text = 'fileFormatVersion: 2\nguid: ' + uuid.uuid5(uuid.NAMESPACE_URL, 'rerunxr/menu-depth/' + path.name).hex + '\n'
    if texture:
        text += '''TextureImporter:
  serializedVersion: 13
  mipmaps:
    mipMapMode: 0
    enableMipMap: 0
    sRGBTexture: 0
  isReadable: 0
  textureSettings:
    serializedVersion: 2
    filterMode: 1
    aniso: 0
    mipBias: 0
    wrapU: 1
    wrapV: 1
    wrapW: 1
  maxTextureSize: 512
  textureCompression: 0
  alphaSource: 0
  textureType: 0
  textureShape: 1
  platformSettings:
  - serializedVersion: 3
    buildTarget: DefaultTexturePlatform
    maxTextureSize: 512
    textureFormat: 9
    textureCompression: 0
    overridden: 1
'''
    target.write_text(text)


def verify():
    manifest = json.loads((OUTPUT / 'index.json').read_text())
    if len(manifest['images']) != 5 or manifest['model']['weights_sha256'] != WEIGHT_SHA256:
        raise ValueError('Unexpected curated set or model')
    from PIL import Image
    import numpy as np
    for record, (name, source, suffix, strength) in zip(manifest['images'], SOURCES):
        original = RESOURCES / (source + suffix)
        depth = RESOURCES / (record['depth_resource'] + '.png')
        if record['source_resource'] != source or record['source_sha256'] != digest(original):
            raise ValueError('Stale source depth: ' + name)
        if record['depth_sha256'] != digest(depth) or record['max_depth_metres'] != strength:
            raise ValueError('Stale depth/profile: ' + name)
        data = np.asarray(Image.open(depth))
        if data.ndim != 2 or data.max() <= data.min() or data.max() > 65535:
            raise ValueError('Invalid depth: ' + name)
        if Image.open(original).size != tuple(record['source_size']):
            raise ValueError('Source dimensions changed: ' + name)
    print('PASS: five original images and baked depth hashes/profiles')


def generate(args):
    import cv2
    import numpy as np
    import torch
    from PIL import Image
    checkout = args.cache / 'Depth-Anything-V2'
    checkpoint = args.cache / 'depth_anything_v2_vits.pth'
    revision = subprocess.check_output(['git', '-C', str(checkout), 'rev-parse', 'HEAD'], text=True).strip()
    if revision != CODE_REVISION or digest(checkpoint) != WEIGHT_SHA256:
        raise ValueError('Model checkout or checkpoint differs from the pinned identity')
    sys.path.insert(0, str(checkout))
    from depth_anything_v2.dpt import DepthAnythingV2
    device = 'mps' if torch.backends.mps.is_available() else 'cpu'
    model = DepthAnythingV2(encoder='vits', features=64, out_channels=[48, 96, 192, 384])
    model.load_state_dict(torch.load(checkpoint, map_location='cpu', weights_only=True))
    model.to(device).eval()
    OUTPUT.mkdir(parents=True, exist_ok=True)
    images = []
    for name, resource, suffix, strength in SOURCES:
        path = RESOURCES / (resource + suffix)
        rgb = cv2.imread(str(path))
        with torch.inference_mode():
            raw = model.infer_image(rgb, input_size=518)
        lo, hi = np.percentile(raw, [2, 98])
        # Relative disparity (near=large) becomes shallow recession (near=0, far=1).
        depth = 1 - np.clip((raw - lo) / max(hi - lo, 1e-6), 0, 1)
        depth = cv2.bilateralFilter(depth.astype('float32'), 7, .10, 3)
        h, w = depth.shape
        x, y = np.meshgrid(np.linspace(0, 1, w), np.linspace(0, 1, h))
        correction = 'bilateral edge preservation; 2/98 percentile relative-depth normalization'
        if name == 'go2-moving':
            # Keep the captured surrounding app chrome fixed; only the central scene has depth.
            mask = np.clip((x-.17)/.08, 0, 1)*np.clip((.77-x)/.08, 0, 1)
            mask *= np.clip((y-.34)/.08, 0, 1)*np.clip((.75-y)/.08, 0, 1)
            depth *= mask
            correction += '; zero depth on captured chrome; feathered central scene mask'
        elif name == 'dicom-mri':
            # The volume is transparent: use a soft envelope, not inferred internal brain folds.
            mask = np.exp(-(((x-.51)/.36)**4+((y-.47)/.47)**4))
            depth = cv2.GaussianBlur(depth, (0, 0), 9)*mask
            correction += '; broad volume envelope, smoothed transparent interior'
        elif name == 'arkit-scenes':
            # Flatten the small captured annotation labels; preserve the surrounding scene.
            for left, top, right, bottom in ((.64,.40,.84,.49),(.27,.59,.40,.65),(.0,.64,.13,.70),(.76,.53,.94,.58),(.70,.62,.87,.68),(.48,.81,.60,.88)):
                mask=np.clip(np.maximum.reduce([(left-x)/.008,(x-right)/.008,(top-y)/.008,(y-bottom)/.008]),0,1)
                depth *= mask
            correction += '; zero-depth feathered captured annotation rectangles'
        max_side = 512 if name == 'MenuHero' else 256
        scale = min(1, max_side / max(w, h))
        depth = cv2.resize(depth, (round(w*scale), round(h*scale)), interpolation=cv2.INTER_AREA)
        output = OUTPUT / (name + '.png')
        Image.fromarray(np.round(depth*65535).astype('uint16')).save(output)
        meta(output, True)
        images.append(dict(source_resource=resource, source_sha256=digest(path), source_size=[w,h],
                           depth_resource='RerunXR/MenuDepth/'+name, depth_sha256=digest(output),
                           max_depth_metres=strength, corrections=correction))
        print(name, 'depth', output.stat().st_size, 'bytes', flush=True)
    manifest = dict(schema=1, model=dict(name='Depth Anything V2 Small', code_revision=CODE_REVISION,
                    model_revision=MODEL_REVISION, weights_sha256=WEIGHT_SHA256, license='Apache-2.0',
                    input_size=518, torch=torch.__version__, device=device), images=images)
    (OUTPUT/'index.json').write_text(json.dumps(manifest,indent=2)+'\n')
    meta(OUTPUT/'index.json')
    verify()


if __name__ == '__main__':
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--generate',action='store_true')
    parser.add_argument('--cache',type=Path,default=Path(os.environ.get('RERUN_XR_DEVELOPMENT_ROOT','/Volumes/M2_EXT_1/Development'))/'Caches/menu-depth')
    args=parser.parse_args()
    generate(args) if args.generate else verify()
