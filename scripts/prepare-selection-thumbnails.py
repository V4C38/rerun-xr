#!/usr/bin/env python3
"""Build six source-bound library thumbnails; unresolved data stays external.

No AI imagery or application-capture claim. Images are reviewed publisher RGB,
source MRI slices, or an explicitly derived prepared-point-cloud illustration.
"""
import argparse
import hashlib
import io
import json
from pathlib import Path
import shutil
import uuid

SIZE=(600,400)  # Library card's actual 168x112 image region is 3:2.
BLOCKED={'go2-moving','mast3r-slam'}


def digest(path):
    with Path(path).open('rb') as f:return hashlib.file_digest(f,'sha256').hexdigest()


def metadata(identity):
    guid=uuid.uuid5(uuid.NAMESPACE_URL,'rerun-xr-example-thumbnail:'+identity).hex
    return f'''fileFormatVersion: 2
guid: {guid}
TextureImporter:
  externalObjects: {{}}
  serializedVersion: 13
  mipmaps:
    enableMipMap: 0
  isReadable: 0
  maxTextureSize: 1024
  textureType: 0
  textureShape: 1
  sRGBTexture: 1
'''


def generate(builds,datasets,output,repository=None,include_unresolved=False):
    from PIL import Image,ImageDraw,ImageOps
    import numpy as np
    builds,datasets,output=Path(builds),Path(datasets),Path(output)
    output.mkdir(parents=True,exist_ok=True)
    resources=Path(repository)/'clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/Examples' if repository else None
    sources={
        'aist':(builds/'manipulation/aist-actual-overhead-frame-0050.jpg','Original AIST episode23 overhead RGB, frame50','CC-BY-4.0','AIST / MOTODA Tomohiro, AIST Bimanual Manipulation Dataset',builds/'manipulation/aist/source-inventory.json'),
        'pandaset':(datasets/'panda/source/001/camera/front_camera/39.jpg','Original PandaSet001 front-camera frame39','CC-BY-4.0 plus PandaSet Dataset Terms','PandaSet — Scale AI, Inc. and Hesai Photonics Technology Co., Ltd.',builds/'vision/pandaset/inventory.json'),
        'hocap':(builds/'manipulation/hocap/raw/subject_5/20231027_113202/105322251564/color_000270.jpg','Original HO-Cap RGB frame270 with released 2D hand joints','CC-BY-4.0','Wang, Zhang, Chao, Wen, Guo, Xiang. HO-Cap, 2025.',builds/'manipulation/hocap/annotations-validation.json'),
        'openneuro-mri':(builds/'mri-navigation/source-slices.png','Three reviewed slices of original defaced OpenNeuro ds000114 T1; no synthetic anatomy','CC0-1.0','OpenNeuro ds000114 v1.0.2',builds/'mri-navigation/input.json'),
        'go2-moving':(builds/'dimos/source-preview/hongkong-prepared-source-illustration.png','Prepared original HK point cloud + original front JPEG; source illustration, not application capture','recording-specific grant unresolved','DimensionalOS / DimOS Hong Kong Go2 recording',builds/'dimos/source-preview/hongkong-prepared-source-illustration.json'),
        'mast3r-slam':(builds/'vision/mast3r/source-selected-crop.jpg','Original recorded RGB frame1900; model-derived reconstruction data, not measured RGB-D','recording-specific grant unresolved','MASt3R-SLAM recording source; rights unresolved',builds/'vision/mast3r/source-selected-crop.json'),
    }
    report=[]
    for identity,(source,kind,license,attribution,evidence) in sources.items():
        with Image.open(source) as raw:image=raw.convert('RGB')
        operations=[];extra=[]
        if identity=='openneuro-mri':
            # Exact image-only rectangles from the reviewed source figure.
            rects=[(12,114,341,375),(406,80,735,409),(818,59,1111,429)]
            thumb=Image.new('RGB',SIZE,(8,12,18))
            for index,rect in enumerate(rects):
                tile=ImageOps.contain(image.crop(rect),(192,364),Image.Resampling.LANCZOS)
                thumb.paste(tile,(4+index*200+(192-tile.width)//2,(SIZE[1]-tile.height)//2))
            operations=['crop reviewed axial/coronal/sagittal source-image rectangles '+str(rects),'contain each plane without left/right reflection; no anatomy synthesis']
        elif identity=='go2-moving':
            # Middle prepared-state plot and its original camera image; discard
            # figure labels because library UI provides the recording title.
            thumb=Image.new('RGB',SIZE,(12,18,28))
            cloud=image.crop((640,145,1240,680))
            thumb.paste(ImageOps.contain(cloud,(400,400),Image.Resampling.LANCZOS),(0,22))
            camera=builds/'dimos/source-preview/camera-464s.jpg'
            with Image.open(camera) as rgb:thumb.paste(ImageOps.fit(rgb.convert('RGB'),(196,400),Image.Resampling.LANCZOS),(404,0))
            operations=['prepared source-map illustration middle state, image rectangle(640,145,1240,680)','original camera464s portrait centre crop inset; no application-capture claim']
            extra.append(dict(path=str(camera),sha256=digest(camera)))
        else:
            if identity=='mast3r-slam':
                image=image.crop((0,32,512,320));operations.append('extract original frame1900 rectangle(0,32,512,320), removing contact-sheet caption')
            if identity=='hocap':
                npz=builds/'manipulation/hocap/annotations/labels/105322251564/000270.npz'
                with np.load(npz,allow_pickle=False) as labels:uv=labels['hand_joints_2d'].copy()
                draw=ImageDraw.Draw(image)
                for hand,color in zip(uv,[(255,190,70),(80,200,255)]):
                    valid=(hand>=0).all(axis=1)&(hand[:,0]<image.width)&(hand[:,1]<image.height)
                    for chain in [(0,1,2,3,4),(0,5,6,7,8),(0,9,10,11,12),(0,13,14,15,16),(0,17,18,19,20)]:
                        for a,b in zip(chain,chain[1:]):
                            if valid[a] and valid[b]:draw.line([tuple(hand[a]),tuple(hand[b])],fill=color,width=3)
                    for x,y in hand[valid]:draw.ellipse((int(x)-3,int(y)-3,int(x)+3,int(y)+3),fill=color)
                operations.append('draw only original released hand_joints_2d; hand rows follow verified publisher mano_sides[right,left]')
                extra.append(dict(path=str(npz),sha256=digest(npz),key='hand_joints_2d'))
            thumb=ImageOps.fit(image,SIZE,Image.Resampling.LANCZOS,centering=(.5,.5))
            operations.append('centre cover crop to600x400; Lanczos resize, no mirroring or invented pixels beyond resampling')
        target=output/(identity+'.png');thumb.save(target,optimize=True)
        if thumb.size!=SIZE or target.stat().st_size>1024**2:raise ValueError('Thumbnail exceeds intended texture bound')
        meta_path=output/(identity+'.png.meta')
        old_meta=resources/(identity+'.png.meta') if resources else None
        meta_path.write_text(old_meta.read_text() if old_meta and old_meta.exists() else metadata(identity))
        row=dict(schema=1,id=identity,source_kind=kind,source=str(source),source_sha256=digest(source),
            source_evidence=str(evidence),source_evidence_sha256=digest(evidence),additional_sources=extra,
            transforms=operations,dimensions=list(SIZE),thumbnail_sha256=digest(target),thumbnail_bytes=target.stat().st_size,
            source_license=license,attribution=attribution,rights_unresolved=identity in BLOCKED,application_capture=False)
        (output/(identity+'.provenance.json')).write_text(json.dumps(row,indent=2)+'\n')
        materialize=resources is not None and (identity not in BLOCKED or include_unresolved)
        if materialize:
            resources.mkdir(parents=True,exist_ok=True)
            for suffix in ('.png','.png.meta','.provenance.json'):
                shutil.copyfile(output/(identity+suffix),resources/(identity+suffix))
        row['materialized']=materialize
        report.append(row)
    sheet=Image.new('RGB',(1200,1260),(12,18,28));draw=ImageDraw.Draw(sheet)
    for index,row in enumerate(report):
        with Image.open(output/(row['id']+'.png')) as image:sheet.paste(image,((index%2)*600,(index//2)*420))
        draw.text(((index%2)*600+12,(index//2)*420+402),row['id']+(' | LOCAL REVIEW ONLY' if row['rights_unresolved'] else ''),fill=(230,235,245))
    sheet.save(output/'review-contact-sheet.png',optimize=True)
    (output/'index.json').write_text(json.dumps(dict(schema=1,thumbnails=report),indent=2)+'\n')
    return report


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--builds',type=Path,default=Path('/Volumes/M2_EXT_1/Development/Builds/selection-seven'))
    parser.add_argument('--datasets',type=Path,default=Path('/Volumes/M2_EXT_1/Development/Datasets/selection-seven'))
    parser.add_argument('--output',type=Path,required=True)
    parser.add_argument('--repository',type=Path,help='Materialize cleared-source PNGs/metas/provenance into this repository')
    parser.add_argument('--include-unresolved',action='store_true',help='Explicit local/private materialization after root rights review; does not establish publication rights')
    args=parser.parse_args();rows=generate(args.builds,args.datasets,args.output,args.repository,args.include_unresolved)
    print(json.dumps([dict(id=r['id'],bytes=r['thumbnail_bytes'],sha256=r['thumbnail_sha256'],materialized=r['materialized']) for r in rows],indent=2))


if __name__=='__main__':main()
