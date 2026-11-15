#!/usr/bin/env python3
"""Restore bounded illustrative relief to the original banner without resampling RGB.

Offline authoring uses the existing cached Depth Anything V2 Small model. Its
relative depth is visual relief, not measured robot geometry. Only the resulting
source-bound grayscale texture is shipped; menu text remains ordinary crisp UI.
"""
from pathlib import Path
import argparse
import hashlib
import importlib.util
import json
import sys

ROOT=Path(__file__).resolve().parents[1]
RESOURCES=ROOT/'clients/unity/Assets/RerunXRUnityClient/Resources'
OUTPUT=RESOURCES/'RerunXR/MenuDepth'
SOURCE=RESOURCES/'RerunXR/Brand/MenuHero.jpg'
SOURCE_SHA='95acc5832b5ec42ce8ca3e8250ef509b69ea7f5c0518e10b181730b78cd7e504'
def sha(path):return hashlib.sha256(path.read_bytes()).hexdigest()
def verify():
    from PIL import Image
    item=json.loads((OUTPUT/'banner.json').read_text())['images'][0]
    assert sha(SOURCE)==SOURCE_SHA==item['source_sha256']
    assert item['source_resource']==item['presentation_resource']=='RerunXR/Brand/MenuHero'
    depth=OUTPUT/'banner.png'
    assert sha(depth)==item['depth_sha256'] and Image.open(depth).size==(512,288)
    assert item['max_depth_metres']==.035
    assert Image.open(depth).getextrema()[0]<Image.open(depth).getextrema()[1]
    print('PASS: original banner RGB, bounded source-bound illustrative depth')
def generate(cache):
    import cv2
    import numpy as np
    import torch
    from PIL import Image
    assert sha(SOURCE)==SOURCE_SHA
    sys.path.insert(0,str(cache/'Depth-Anything-V2'))
    from depth_anything_v2.dpt import DepthAnythingV2
    model=DepthAnythingV2(encoder='vits',features=64,out_channels=[48,96,192,384])
    weights=cache/'depth_anything_v2_vits.pth'
    model.load_state_dict(torch.load(weights,map_location='cpu',weights_only=True))
    device='mps' if torch.backends.mps.is_available() else 'cpu'
    model=model.to(device).eval()
    with torch.no_grad():depth=model.infer_image(cv2.imread(str(SOURCE)),518)
    # Robust relative inverse-depth range becomes shallow recession, with gentle
    # blur only on the depth field. The original source pixels remain untouched.
    near,far=np.percentile(depth,[98,2])
    recession=np.clip((near-depth)/max(near-far,1e-6),0,1)
    recession=cv2.GaussianBlur(cv2.resize(recession,(512,288)),(0,0),1.2)
    output=OUTPUT/'banner.png';Image.fromarray(np.round(recession*65535).astype(np.uint16)).save(output)
    spec=importlib.util.spec_from_file_location('menu_depth',ROOT/'scripts/prepare-menu-depth.py');module=importlib.util.module_from_spec(spec);spec.loader.exec_module(module);module.meta(output,True)
    item=dict(source_resource='RerunXR/Brand/MenuHero',source_sha256=SOURCE_SHA,presentation_resource='RerunXR/Brand/MenuHero',presentation_sha256=SOURCE_SHA,depth_resource='RerunXR/MenuDepth/banner',depth_sha256=sha(output),max_depth_metres=.035,depth_semantics='Relative inferred illustrative relief; not measured robot geometry',model='Depth Anything V2 Small',model_sha256=sha(weights),model_license='Apache-2.0',source_size=list(Image.open(SOURCE).size),depth_size=[512,288])
    path=OUTPUT/'banner.json';path.write_text(json.dumps(dict(schema=1,images=[item]),indent=2)+'\n');module.meta(path);verify()
if __name__=='__main__':
    parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--generate',action='store_true');parser.add_argument('--cache',type=Path,default=Path('/Volumes/M2_EXT_1/Development/Caches/menu-depth'));args=parser.parse_args()
    generate(args.cache) if args.generate else verify()
