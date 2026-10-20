from pathlib import Path
import struct,zlib,json
root=Path('tests/fixtures/depth-formats');root.mkdir(exist_ok=True)
def png(w,h,bits,values):
 def chunk(k,v):return struct.pack('>I',len(v))+k+v+struct.pack('>I',zlib.crc32(k+v))
 rows=b''.join(b'\0'+b''.join(struct.pack('>H' if bits==16 else 'B',v) for v in values[y*w:(y+1)*w]) for y in range(h))
 return b'\x89PNG\r\n\x1a\n'+chunk(b'IHDR',struct.pack('>IIBBBBB',w,h,bits,0,0,0,0))+chunk(b'IDAT',zlib.compress(rows))+chunk(b'IEND',b'')
def tiff(w,h,bits,values,float_=False):
 # Classic TIFF, one uncompressed strip, deliberately independent of Rust codecs.
 tags=[(256,4,w),(257,4,h),(258,3,bits),(259,3,1),(262,3,1),(273,4,0),(277,3,1),(278,4,h),(279,4,len(values)*bits//8),(339,3,3 if float_ else 1)]
 offset=8+2+12*len(tags)+4
 tags=[(k,t,offset if k==273 else v) for k,t,v in tags]
 return b'II'+struct.pack('<HIH',42,8,len(tags))+b''.join(struct.pack('<HHII',k,t,1,v) for k,t,v in tags)+struct.pack('<I',0)+struct.pack('<'+('f' if float_ else 'H' if bits==16 else 'B')*len(values),*values)
def rvl(w,h,values,a=0,b=0):
 ns=[]
 def vle(v):
  while True:
   ns.append((v&7)|(8 if v>7 else 0));v>>=3
   if not v:break
 i=0;prev=0
 while i<len(values):
  start=i
  while i<len(values) and values[i]==0:i+=1
  vle(i-start);start=i
  while i<len(values) and values[i]!=0:i+=1
  vle(i-start)
  for v in values[start:i]:
   delta=v-prev;vle((delta<<1)^(delta>>31));prev=v
 ns.extend([0]*((-len(ns))%8))
 payload=b''.join(struct.pack('<I',sum(n<<(28-4*i) for i,n in enumerate(ns[j:j+8]))) for j in range(0,len(ns),8))
 return struct.pack('<iffII',0,a,b,w,h)+payload
vals=[0,1000,2500,65535]
(root/'u16.png').write_bytes(png(2,2,16,vals))
(root/'u8.png').write_bytes(png(2,2,8,[0,1,128,255]))
(root/'u16.tiff').write_bytes(tiff(2,2,16,vals))
(root/'u8.tiff').write_bytes(tiff(2,2,8,[0,1,128,255]))
(root/'f32.tiff').write_bytes(tiff(2,2,32,[0,1.0004,2.5006,float('nan')],True))
(root/'u16.rvl').write_bytes(rvl(2,2,vals))
(root/'inverse.rvl').write_bytes(rvl(2,2,[0,100,50,25],100,0))
(root/'fractional.f32').write_bytes(struct.pack('<4f',0,1.0004,2.5006,float('nan')))
(root/'README.md').write_text('Independent golden containers built with Python struct/zlib; no Rust codec encoder. Run `python3 tests/generate-depth-formats.py` to reproduce. U16 pixels: [0,1000,2500,65535]; U8: [0,1,128,255]. F32 meter=1 -> [0,1000,2501,0] mm. Inverse RVL A=100 B=0, meter=1 -> [0,1000,2000,4000] mm.\n')
# Larger containers for the replay fixture, with holes and a horizontal depth ramp.
values=[0 if i%7==0 else 1000+(i%64)*10 for i in range(64*48)]
(root/'replay.png').write_bytes(png(64,48,16,values))
(root/'replay-u16.tiff').write_bytes(tiff(64,48,16,values))
(root/'replay-f32.tiff').write_bytes(tiff(64,48,32,[v/1000 for v in values],True))
(root/'replay.rvl').write_bytes(rvl(64,48,values))
(root/'replay-inverse.rvl').write_bytes(rvl(64,48,[round(10000/(v/1000)) if v else 0 for v in values],10000,0))
(root/'oversized.png').write_bytes(png(16384,16384,16,[]))
# Unsupported layouts: RGB, multiple pages, signed integer and rotated TIFF.
base=bytearray(tiff(2,2,16,[0,1000,2500,65535]))
rgb=bytearray(base);rgb[8+2+4*12+8:8+2+4*12+12]=struct.pack('<I',2);rgb[8+2+6*12+8:8+2+6*12+12]=struct.pack('<I',3)
(root/'rgb.tiff').write_bytes(rgb)
multi=bytearray(base);multi[130:134]=struct.pack('<I',8);(root/'multipage.tiff').write_bytes(multi)
signed=bytearray(base);signed[126:130]=struct.pack('<I',2);(root/'signed.tiff').write_bytes(signed)
