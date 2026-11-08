#!/usr/bin/env python3
"""Author a lightweight iPad Pro 11-inch style presentation mesh in metres.
Original geometry: rounded enclosure, glass, camera island, dual lenses and LiDAR.
"""
import math,struct,json,hashlib
from pathlib import Path
v=[];c=[]
def tri(a,b,d,color):v.extend((a,b,d));c.extend((color,)*3)
def slab(cx,cy,z,w,h,depth,r,color):
 ring=[]
 for x,y,start in [(cx+w/2-r,cy+h/2-r,0),(cx-w/2+r,cy+h/2-r,90),(cx-w/2+r,cy-h/2+r,180),(cx+w/2-r,cy-h/2+r,270)]:
  for j in range(9):
   a=math.radians(start+j*90/8);ring.append((x+r*math.cos(a),y+r*math.sin(a)))
 for i,(x,y) in enumerate(ring):
  nx,ny=ring[(i+1)%len(ring)];a=(x,y,z);b=(nx,ny,z);d=(x,y,z+depth);e=(nx,ny,z+depth)
  tri((cx,cy,z),b,a,color);tri((cx,cy,z+depth),d,e,color);tri(a,b,e,color);tri(a,e,d,color)
slab(0,.124,0,.1785,.2476,.0059,.008,(155,162,172,255))
slab(0,.124,.006,.170,.239,.0006,.007,(18,23,30,255))
slab(-.064,.222,-.002,.036,.036,.002,.007,(65,69,75,255))
for x,y,radius in [(-.072,.232,.006),(-.072,.215,.006),(-.056,.215,.0045)]:
 slab(x,y,-.003,.014,.014,.001,radius,(27,31,37,255));slab(x,y,-.0032,.009,.009,.0002,.0044,(28,54,72,255))
slab(-.056,.232,-.003,.005,.005,.001,.0024,(218,210,180,255))
data=struct.pack('<4I',0x31525854,1,len(v),len(v))+b''.join(struct.pack('<3f',*p) for p in v)+b''.join(bytes(p) for p in c)+struct.pack('<'+'I'*len(v),*range(len(v)))
out=Path('clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/Brand');(out/'IpadPro.bytes').write_bytes(data);(out/'IpadPro-provenance.json').write_text(json.dumps(dict(source='Original authored geometry; scripts/prepare-ipad-model.py',description='iPad Pro 11-inch style enclosure with rear camera and LiDAR',output_sha256=hashlib.sha256(data).hexdigest(),vertices=len(v)),indent=2)+'\n')
