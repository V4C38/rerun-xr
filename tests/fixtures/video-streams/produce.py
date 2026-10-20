"""Independent stdlib wire oracle; native PTS uses non-float epoch integers."""
import json
from pathlib import Path
import struct
root=Path(__file__).parent
vectors=[]
for codec in range(5):
    for pts in [1_777_436_785_302_221_001,-9_223_372_036_854_775_791]:
        payload=struct.pack('<IBBHq',9,codec,1,0,pts)+b'\x00\x00\x01\x09'
        frame=struct.pack('<4sHHQII',b'VSMP',1,0,(9<<32)|1,7,len(payload))+payload
        vectors.append({'codec':codec,'minor':1,'pts':str(pts),'frame_hex':frame.hex()})
bad=[]
for name,offset,value in [('unknown_codec',28,5),('unknown_keyframe',29,2),('padding0',30,1),('padding1',31,1)]:
    data=bytearray.fromhex(vectors[0]['frame_hex']);data[offset]=value
    bad.append({'name':name,'frame_hex':data.hex()})
for codec in [3,4]:
    data=bytearray.fromhex(vectors[2*codec]['frame_hex']);data[4:6]=b'\0\0'
    bad.append({'name':f'minor0_codec{codec}','frame_hex':data.hex()})
(root/'goldens.json').write_text(json.dumps({'producer':'Python struct only; no production wire implementation','valid':vectors,'invalid':bad},indent=2)+'\n')
