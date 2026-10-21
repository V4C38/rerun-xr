#!/usr/bin/env python3
"""Independent original NOAA observations -> source oracle and Natural Earth offline XYZ tiles.
No public tile provider is contacted; original inputs must already exist on external storage.
"""
import argparse,csv,datetime,hashlib,json,math,os,struct,zlib
from pathlib import Path
LAT=85.0511287798066

def digest(p):
 with p.open('rb') as f:return hashlib.file_digest(f,'sha256').hexdigest()
def world(lat,lon):
 phi=math.radians(max(-LAT,min(LAT,lat)));return ((lon+180)%360/360,(1-math.asinh(math.tan(phi))/math.pi)/2)
def tile_png(rows,width=256,height=256):
 def chunk(kind,data):return struct.pack('>I',len(data))+kind+data+struct.pack('>I',zlib.crc32(kind+data)&0xffffffff)
 return b'\x89PNG\r\n\x1a\n'+chunk(b'IHDR',struct.pack('>IIBBBBB',width,height,8,2,0,0,0))+chunk(b'IDAT',zlib.compress(b''.join(b'\0'+bytes(row) for row in rows),9))+chunk(b'IEND',b'')
def prepare_land(geo):
 polygons=[]
 for feature in geo['features']:
  geometry=feature['geometry'];groups=[geometry['coordinates']] if geometry['type']=='Polygon' else geometry['coordinates']
  for group in groups:
   rings=[]
   for ring in group:
    values=[];previous=None
    for lon,lat,*_ in ring:
     x,y=world(lat,lon)
     if previous is not None:x+=round(previous-x)
     previous=x;values.append((x,y))
    rings.append(values)
   polygons.append(rings)
 return polygons
def raster(polygons,z,x,y):
 n=2**z;size=n*256;image=[bytearray([20,31,49])*256 for _ in range(256)]
 for rings in polygons:
  for wrap in [-1,0,1]:
   xs=[(px+wrap)*size-x*256 for ring in rings for px,py in ring];ys=[py*size-y*256 for ring in rings for px,py in ring]
   if not xs or max(xs)<0 or min(xs)>256 or max(ys)<0 or min(ys)>256:continue
   intersections={}
   for ring in rings:
    for a,b in zip(ring,ring[1:]):
     x1,y1=(a[0]+wrap)*size-x*256,a[1]*size-y*256;x2,y2=(b[0]+wrap)*size-x*256,b[1]*size-y*256
     if y1==y2:continue
     for row in range(max(0,math.ceil(min(y1,y2)-.5)),min(256,math.ceil(max(y1,y2)-.5))):intersections.setdefault(row,[]).append(x1+(row+.5-y1)*(x2-x1)/(y2-y1))
   for row,positions in intersections.items():
    positions.sort()
    for lo,hi in zip(positions[::2],positions[1::2]):
     start=max(0,min(256,math.ceil(lo-.5)));end=max(0,min(256,math.ceil(hi-.5)))
     if end>start:image[row][start*3:end*3]=bytes([74,87,101])*(end-start)
 return tile_png(image)
def main():
 p=argparse.ArgumentParser(description=__doc__);p.add_argument('--source',type=Path,required=True);p.add_argument('--land',type=Path,required=True);p.add_argument('--output',type=Path,required=True);p.add_argument('--storm',default='AL122005');a=p.parse_args();out=a.output.resolve();builds=Path(os.environ['RERUN_XR_BUILDS']).resolve();datasets=Path(os.environ['RERUN_XR_DATASETS']).resolve();assert out.is_relative_to(builds) or out.is_relative_to(datasets),'External output required';out.mkdir(parents=True,exist_ok=True)
 lines=a.source.read_text().splitlines();observations=[];name=None
 for index,line in enumerate(lines):
  header=[v.strip() for v in line.split(',')]
  if header[0]!=a.storm:continue
  name=header[1];count=int(header[2])
  for offset in range(count):
   fields=[v.strip() for v in lines[index+1+offset].split(',')];date=fields[0];clock=fields[1];start=datetime.datetime.strptime(date,'%Y%m%d').replace(tzinfo=datetime.timezone.utc)+datetime.timedelta(hours=int(clock[:2]),minutes=int(clock[2:]));time=int(start.timestamp())*1_000_000_000;lat=float(fields[4][:-1])*(1 if fields[4][-1]=='N' else -1);lon=float(fields[5][:-1])*(1 if fields[5][-1]=='E' else -1);wind=int(fields[6]);color=[255,179,71,255] if wind>=64 else [89,181,232,255]
   observations.append(dict(index=offset,t=str(time),date=date,clock=clock,latlon=[lat,lon],source_lat=fields[4],source_lon=fields[5],source_line=index+2+offset,wind_knots=wind,status=fields[3],rgba=color,latlon_f64_bits=[struct.pack('<d',v).hex() for v in [lat,lon]]))
  break
 assert name and len(observations)>10,'Original storm observations missing'
 oracle=dict(authenticity='Original NOAA/NHC HURDAT2 best-track observations; SDK containers, history prefixes, color and offline tiles are derived visualizations, not original robot recordings',storm=a.storm,name=name,source_sha256=digest(a.source),source_url='https://www.nhc.noaa.gov/data/hurdat/'+a.source.name,license='NOAA/NWS public domain; https://www.weather.gov/disclaimer',positions=observations,derived='One static archive of original observation coordinates; one point per native timestamp; track prefixes concatenate only original observations at their original times; authored map blueprint and display colors/radii are new',source_path=str(a.source.resolve()))
 (out/'source-reference.json').write_text(json.dumps(oracle,indent=2)+'\n')
 polygons=prepare_land(json.loads(a.land.read_text()));tiles=out/'tiles';tiles.mkdir(exist_ok=True);inventory=[]
 # An explicitly licensed local tileset for the Atlantic storm region. This is not an OSM download/archive.
 for z in range(7):
  n=2**z;left,top=world(50,-115);right,bottom=world(5,-45)
  for y in range(max(0,int(top*n)-1),min(n,int(bottom*n)+2)):
   for x in range(max(0,int(left*n)-1),min(n,int(right*n)+2)):
    tile=tiles/str(z)/str(x)/(str(y)+'.png');tile.parent.mkdir(parents=True,exist_ok=True);tile.write_bytes(raster(polygons,z,x,y));inventory.append(dict(z=z,x=x,y=y,sha256=digest(tile),bytes=tile.stat().st_size))
 (tiles/'tileset.json').write_text(json.dumps(dict(name='Natural Earth offline coastline',attribution='Made with Natural Earth · public domain · naturalearthdata.com',source_sha256=digest(a.land),source_url='https://raw.githubusercontent.com/nvkelso/natural-earth-vector/master/geojson/ne_110m_land.geojson',license='https://www.naturalearthdata.com/about/terms-of-use/',derived='Independent scanline rasterization of original coastline coordinates into Web Mercator XYZ PNG; no tile provider requests',min_zoom=0,max_zoom=6),indent=2)+'\n');(out/'offline-tile-inventory.json').write_text(json.dumps(inventory,indent=2)+'\n');print('Original observations:',len(observations),'derived local tiles:',len(inventory))
if __name__=='__main__':main()
