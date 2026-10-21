#!/usr/bin/env python3
"""Independent struct-only wire reference. Default checks, --write replaces golden."""
import argparse,json,math,struct
from pathlib import Path

def frame(kind,blob,entity,payload):
    return struct.pack('<4sHHQII',kind,1,0,blob,entity,len(payload))+payload

def references():
    rows=[]
    for name,flags,radii,blob in [('strip_world_ui',8,[.125,-4.],909),('point_taper_mixed_signed_zero',16,[.125,.25,-6.,-0.,.5],917)]:
        payload=struct.pack('<IIIf3I',2,5,flags,1.,0,3,5)
        for point in [(-1.,0.,2.),(0.,0.,2.),(1.,0.,2.),(-1.,1.,2.),(1.,1.,2.)]:payload+=struct.pack('<3f',*point)
        payload+=bytes([255,40,80,255,40,180,220,255])+struct.pack('<'+'f'*len(radii),*radii)
        rows.append(dict(name=name,flags=flags,radii=radii,frame_hex=frame(b'LINE',blob,42,payload).hex()))
    arrows=[]
    for index,name in enumerate(['world_shaft','world_head','ui_shaft','ui_head']):
        ui=index>=2;radius=6. if ui else .08
        payload=struct.pack('<BBHI10f4B',3+index%2,1 if ui else 4,0,1,-.6,.5 if ui else -.5,2.,0.,math.sqrt(.5),0.,math.sqrt(.5),radius,radius,1.2,*( [40,180,220,255] if ui else [255,40,80,255]))
        arrows.append(dict(name=name,frame_hex=frame(b'INST',950+index,43,payload).hex(),blob_id=950+index))
    return dict(producer='Python standard-library struct, independent of Rust/C# encoders',cases=rows,arrows=arrows)

if __name__=='__main__':
    p=argparse.ArgumentParser(description=__doc__);p.add_argument('--write',action='store_true');p.add_argument('--path',type=Path,default=Path(__file__).resolve().parents[1]/'tests/fixtures/line-radii.json');a=p.parse_args();expected=references()
    if a.write:a.path.write_text(json.dumps(expected,indent=2)+'\n')
    else:assert json.loads(a.path.read_text())==expected,'Independent LINE/INST wire golden differs'
    print('Independent LINE/INST goldens PASS: 6 original struct frames')
