#!/usr/bin/env python3
"""Bake the pinned CC0 Innerscene scanner, including bore liner and head coil."""
import argparse,hashlib,json,struct
from pathlib import Path
from urllib.request import urlopen
SOURCE='https://www.innerscene.com/api/library/mri-scanner-d575e68d/download'
SHA='2ffdb2c45e4aa9d4b7d33619082116c45c438a4fc80e9d7b83e7784cea0bd4a0'
def main():
 parser=argparse.ArgumentParser();parser.add_argument('--source',type=Path);args=parser.parse_args()
 raw=args.source.read_bytes() if args.source else urlopen(SOURCE).read()
 assert hashlib.sha256(raw).hexdigest()==SHA,'Source model changed'
 n=struct.unpack_from('<I',raw,12)[0];doc=json.loads(raw[20:20+n]);binary=raw[28+n:]
 def values(index):
  a=doc['accessors'][index];v=doc['bufferViews'][a['bufferView']];fmt={5126:'f',5125:'I',5123:'H',5121:'B'}[a['componentType']];width={'SCALAR':1,'VEC3':3}[a['type']];stride=v.get('byteStride',struct.calcsize(fmt)*width);offset=v.get('byteOffset',0)+a.get('byteOffset',0)
  return [struct.unpack_from('<'+fmt*width,binary,offset+i*stride) for i in range(a['count'])]
 vertices=[];colors=[]
 for node in doc['nodes']:
  if 'mesh' not in node:continue
  assert not any(k in node for k in ('matrix','translation','rotation','scale'))
  for primitive in doc['meshes'][node['mesh']]['primitives']:
   positions=values(primitive['attributes']['POSITION']);indices=values(primitive['indices']);name=node.get('name','').lower();color=(210,218,225,255)
   if any(word in name for word in ('cushion','control','coil')):color=(65,86,106,255)
   if 'light' in name:color=(155,215,240,255)
   for (i,) in indices:
    x,y,z=positions[i];vertices.append((x*.12,y*.12,-z*.12));colors.append(color)
 assert len(vertices)<600000
 data=struct.pack('<4I',0x31525854,1,len(vertices),len(vertices))+b''.join(struct.pack('<3f',*v) for v in vertices)+b''.join(bytes(c) for c in colors)+struct.pack('<'+'I'*len(vertices),*range(len(vertices)))
 out=Path('clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/Brand');(out/'MriScanner.bytes').write_bytes(data)
 (out/'MriScanner-LICENSE.txt').write_text('MRI scanner by Innerscene. CC0 1.0 Universal.\nhttps://creativecommons.org/publicdomain/zero/1.0/\nhttps://www.innerscene.com/tools/library/3d-parts/mri-scanner-d575e68d\n')
 (out/'MriScanner-provenance.json').write_text(json.dumps(dict(source=SOURCE,source_sha256=SHA,output_sha256=hashlib.sha256(data).hexdigest(),vertices=len(vertices),scale=.12,license='CC0-1.0'),indent=2)+'\n')
if __name__=='__main__':main()
