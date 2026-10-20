#!/usr/bin/env python3
"""Independent canonical mesh and affine JSON golden producer (Python stdlib)."""
import json,struct
from pathlib import Path
uid=2**64-1
positions=[(0.,0.,0.),(1.,0.,0.),(0.,1.,0.)]
body=struct.pack('<II',3,3)+b''.join(struct.pack('<fff',*p) for p in positions)+bytes([255,0,0,255]*3)+struct.pack('<III',0,1,2)
frame=struct.pack('<4sHHQII',b'MESH',0,0,uid,7,len(body))+body
value={'blob_id':uid,'mesh_frame_hex':frame.hex(),'params':{'mesh_draws':[{'blob_id':uid,'root_from_mesh':[-2,0,0,1,3,0,0,0,0,3,4,5]},{'blob_id':uid,'root_from_mesh':[1,0,0,0,1,0,0,0,1,8,0,0]}],'bounds_min':[1,0,0],'bounds_max':[9,7,5]},'first_rank':2,'first_expected_bounds_min':[1,4,5],'first_expected_bounds_max':[4,7,5]}
Path(__file__).with_name('golden.json').write_text(json.dumps(value,indent=2)+'\n')
