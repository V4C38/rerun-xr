#!/usr/bin/env python3
"""Independent Geo v1 JSON/IEEE-754 oracle. Python stdlib only; imports no app code."""
import argparse,json,math,struct
from pathlib import Path
p=argparse.ArgumentParser(description=__doc__);p.add_argument('--out',type=Path,required=True);a=p.parse_args();a.out.mkdir(parents=True,exist_ok=True)
latitude,longitude=55.1234567890123,12.9876543210987
frame=dict(type='geo',version=1,view_id=8,feature_revision=(1<<64)-1,viewport_revision=1<<63,control_id=0,source_store_id='original-source',timeline='recording',center=[10.0,179.9],zoom=3.5,default_center=[10.0,179.9],default_zoom=3.5,requested_provider='OpenStreetMap',provider='Explicit local fixture',provider_reason=None,source_reason=None,attribution='Explicit synthetic wire fixture; source recordings are separate',mercator_clamped=1,longitude_wrapped=1,tiles=[dict(z=3,x=0,y=3,wrap=1,blob_id=(1<<64)-1)],features=[dict(entity_idx=7,instance=0,kind='points',latlon=[[latitude,longitude]],rgba=[10,20,30,40],radius=-3.5,sample_time=1792330155551222001,source_row_id='row_182342300C5F8C327a7b4a6e5a379ac4'),dict(entity_idx=9,instance=4,kind='line',latlon=[[10.0,179.9],[10.0,-179.9],[90.0,540.0]],rgba=[41,42,43,44],radius=1000.0,sample_time=None,source_row_id='row_182342300C5F8C327a7b4a6e5a379ac5')])
pixels=256*2**3.5
longitude_delta=(-179.9-179.9+180)%360-180
reference=dict(producer='scripts/build-geo-wire-golden.py; independent Python stdlib',source_latlon_bits=[struct.pack('<d',v).hex()for v in [latitude,longitude]],dateline_dx=longitude_delta/360*pixels,metre_radius_pixels=1000*pixels/(2*math.pi*6378137*math.cos(math.radians(10))),native_time='1792330155551222001',tile_u64=str((1<<64)-1))
for name,value in [('frame',frame),('reference',reference)]: (a.out/(name+'.json')).write_text(json.dumps(value,indent=2,allow_nan=False)+'\n')
