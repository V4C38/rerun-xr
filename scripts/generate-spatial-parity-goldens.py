#!/usr/bin/env python3
"""Independent Python struct goldens for pinned native spatial presentation."""
from pathlib import Path
import struct,json,hashlib
n=Path(__file__).resolve().parents[1]
cases=[]
def frame(name,strips,radii,flags=8,colors=None,axis=False):
 colors=colors or [[240,120,30,255] for _ in strips];count=sum(map(len,strips));offset=[0]
 for s in strips:offset.append(offset[-1]+len(s))
 data=struct.pack('<IIIf',len(strips),count,flags,1.)+struct.pack('<'+'I'*len(offset),*offset)+b''.join(struct.pack('<3f',*point) for strip in strips for point in strip)+bytes(v for color in colors for v in color)
 if flags in [8,16]:data+=struct.pack('<'+'f'*len(radii),*radii)
 wire=struct.pack('<4sHHQII',b'LINE',1 if flags in [8,16] else 0,0,1200+len(cases),77,len(data))+data
 cases.append(dict(name=name,frame_hex=wire.hex(),strips=strips,radii=radii,flags=flags,axis=axis,colors=colors))
frame('world_round_cap_join',[[[-.5,0,2],[.5,0,2],[.5,.5,2]]],[.1])
frame('mixed_endpoint_discs',[[[-.5,0,2],[.5,0,2]]],[.1,-8],16)
frame('signed_zero_invisible',[[[-.5,0,2],[.5,0,2]]],[-0.])
frame('transparent_cap',[[[-.5,0,2],[.5,0,2]]],[.1],colors=[[240,120,30,0]])
for length in [1.,-2.]:frame('axes_'+str(length),[[[0,0,0],[length,0,0]],[[0,0,0],[0,length,0]],[[0,0,0],[0,0,length]]],[1.],4,[[255,105,129,255],[0,178,102,255],[122,149,255,255]],True)
refs=dict(schema=1,synthetic=True,pinned_revision='da3164fcb09437b5b32375460a8626cd3f960ddd',native_sources=['re_view_spatial/src/visualizers/transform_axes_3d.rs','re_view_spatial/src/visualizers/utilities/proc_mesh_vis.rs','re_renderer/shader/lines.wgsl'],cases=cases,world_probes=[dict(x=-.56,y=0,hit=True,index=0),dict(x=-.59,y=.09,hit=False,index=0),dict(x=.56,y=-.06,hit=True,index=0),dict(x=.59,y=-.09,hit=False,index=0)],box_centers=[[0,0,0],[10,0,0],[10,0,0]],box_colors=[[240,120,30,255],[30,180,170,255],[30,180,170,255]])
p=n/'tests/fixtures/spatial-parity.json';p.write_text(json.dumps(refs,indent=2)+'\n');print(hashlib.sha256(p.read_bytes()).hexdigest())
