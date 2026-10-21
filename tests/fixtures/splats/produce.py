"""Independent Python struct ABI producer; never imports implementation codecs."""
import struct,json,math,hashlib
from pathlib import Path
out=[]
for degree in range(4):
    n=(degree+1)**2-1
    # Identity xyzw: largest w, omitted xyz each quantizes to512.
    quat=3<<30|512|512<<10|512<<20
    payload=struct.pack('<9fIIfII',1,2,3,1,2,3,0,0,0,1,8 if degree else 0,0,degree,0)
    payload+=struct.pack('<4H4HI4B',0,0,0,0,0x3800,0x3c00,0x4000,0,quat,255,64,0,128)
    for i in range(n):payload+=struct.pack('<3e',(i+1)/16,-(i+1)/32,(i+1)/64)
    payload+=b'\0'*(-len(payload)%4)
    out.append(dict(degree=degree,payload_hex=payload.hex(),count=1,center=[1,2,3],scale=[.5,1,2],rgba=[255,64,0,128],packed_quaternion=quat,payload_sha256=hashlib.sha256(payload).hexdigest()))
q=[.1,.2,.3,math.sqrt(.86)]
packed=3<<30
for lane,value in enumerate(q[:3]):packed|=int(math.floor((value*math.sqrt(2)*.5+.5)*1023+.5))<<(lane*10)
extra=dict(out[0]);payload=bytearray.fromhex(extra['payload_hex']);struct.pack_into('<I',payload,72,packed);extra.update(name='asymmetric_quaternion',quaternion=q,packed_quaternion=packed,payload_hex=payload.hex(),payload_sha256=hashlib.sha256(payload).hexdigest());out.append(extra)
Path(__file__).with_name('splats.json').write_text(json.dumps(dict(producer='Independent Python struct IEEE754 f16 / documented SPLT ABI',cases=out),indent=2)+'\n')
