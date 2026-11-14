#!/usr/bin/env python3
"""Independent DPTH format-2 vectors. Uses only stdlib struct, never project encoders."""
import hashlib,json,math,struct
from pathlib import Path
OUTPUT=Path(__file__).resolve().parent
# Explicit wire constants, intentionally independent of Rust/C# enum implementations.
TYPES=[('u8',6,'B',[0,127,255]),('i8',7,'b',[-128,0,127]),
 ('u16',8,'H',[0,5000,65535]),('i16',9,'h',[-32768,0,32767]),
 ('u32',10,'I',[0,2147483648,4294967295]),('i32',11,'i',[-2147483648,0,2147483647]),
 ('u64',12,'Q',[0,18446744073709551614,18446744073709551615]),
 ('i64',13,'q',[-9223372036854775808,0,9223372036854775807]),
 ('f16',33,'e',[-2,0,1.5]),('f32',34,'f',[-2,0.00001,100000]),
 ('f64',35,'d',[-1e300,1e-300,1e300])]
BLOB=18446744073709551595

def frame(payload,minor=1):return struct.pack('<4sHHQII',b'DPTH',minor,0,BLOB,12,len(payload))+payload

def scalar(width,height,datatype,fmt,values,meter,indices=None):
 flags=1 if indices is not None else 0
 data=struct.pack('<HHBBHd',width,height,2,datatype,flags,meter)
 data+=struct.pack('<'+fmt*len(values),*values)
 data+=bytes((-len(data))%4)
 if indices is not None:data+=struct.pack('<'+'I'*len(indices),*indices)
 return data

def names(values):
 # Strings make uint64, negative zero, NaN and infinities JSON-exact and portable.
 return [str(v) for v in values]

def record(name,payload,**metadata):
 encoded=frame(payload)
 return dict(name=name,frame_hex=encoded.hex(),payload_hex=payload.hex(),payload_bytes=len(payload),frame_sha256=hashlib.sha256(encoded).hexdigest(),**metadata)

valid=[]
for name,code,fmt,values in TYPES:
 meter=5000.0 if code<33 else 1.0
 valid.append(record('all_types_'+name,scalar(3,1,code,fmt,values,meter,[10,13,14]),datatype=name,datatype_code=code,width=3,height=1,meter=meter,expected_values=names(struct.unpack('<'+fmt*len(values),struct.pack('<'+fmt*len(values),*values))),source_indices=[10,13,14],source_resolution=[8,2],sample_origin=[2,1],sample_stride=2,values_offset=16,indices_offset=(16+3*struct.calcsize(fmt)+3)//4*4))
valid.append(record('u16_no_optional_indices',scalar(3,1,8,'H',[0,1000,2500],1000),datatype='u16',datatype_code=8,width=3,height=1,meter=1000,expected_values=['0','1000','2500'],source_resolution=[3,1],sample_origin=[0,0],sample_stride=1))
for name,code,fmt,_ in TYPES[-3:]:
 values=[-math.inf,-0.5,-0.0,0.0,1.5,math.inf,math.nan]
 valid.append(record('nonfinite_'+name,scalar(7,1,code,fmt,values,1),datatype=name,datatype_code=code,width=7,height=1,meter=1,expected_values=names(values),expected_finite=[False,True,True,True,True,False,False],expected_cloud_valid=[False,False,False,False,True,False,False],source_resolution=[7,1],sample_origin=[0,0],sample_stride=1))
valid.append(record('smallest_positive_meter_is_wire_valid',scalar(1,1,8,'H',[1],5e-324),datatype='u16',datatype_code=8,width=1,height=1,meter_text='4.9406564584124654e-324',expected_values=['1'],note='Wire preserves finite positive meter; renderer must handle nonfinite metric projection separately rather than corrupting scalar panel.'))
coords=[10,13,27,36]
mapping=record('selected_source_pixel_nonzero_origin_stride',scalar(2,2,34,'f',[2,2,2,2],1,coords),datatype='f32',datatype_code=34,width=2,height=2,meter=1,source_indices=coords,source_resolution=[8,6],sample_origin=[2,1],sample_stride=2,intrinsics=[4,8,1,0.5],root_from_rdf=[1,0,0,0,1,0,0,0,1,0,0,0],expected_source_xy=[[2,1],[5,1],[3,3],[4,4]],expected_delivered_xy=[[0,0],[1.5,0],[0.5,1],[1,1.5]],expected_root_points=[[-0.5,-0.125,2],[0.25,-0.125,2],[-0.25,0.125,2],[0,0.25,2]],expected_rgb_uv=[[2.5/8,1.5/6],[5.5/8,1.5/6],[3.5/8,3.5/6],[4.5/8,4.5/6]])
valid.append(mapping)
# Legacy bytes are independently packed and must remain byte-identical.
legacy_payload=struct.pack('<HHIf3H',3,1,1,1000.0,0,1000,2500)+b'\0\0'
legacy=dict(name='legacy_minor0_u16',frame_hex=frame(legacy_payload,minor=0).hex(),payload_hex=legacy_payload.hex(),expected_values=['0','1000','2500'],width=3,height=1,meter=1000)
base=bytearray(bytes.fromhex(valid[0]['payload_hex']));invalid=[]
def bad(name,data,reason,minor=1):invalid.append(dict(name=name,frame_hex=frame(bytes(data),minor).hex(),expected_error=reason))
for name,offset,fmt,value,reason in [
 ('zero_width',0,'H',0,'dimensions'),('zero_height',2,'H',0,'dimensions'),('width_over4096',0,'H',4097,'dimensions'),
 ('unsupported_format',4,'B',3,'format'),('unknown_datatype',5,'B',255,'datatype'),('unknown_optional_flag',6,'H',2,'flags'),
 ('zero_meter',8,'d',0.0,'meter'),('negative_meter',8,'d',-1.0,'meter'),('nan_meter',8,'d',math.nan,'meter'),('infinite_meter',8,'d',math.inf,'meter'),
 ('nonzero_value_padding',19,'B',1,'padding')]:
 data=base.copy();struct.pack_into('<'+fmt,data,offset,value);bad(name,data,reason)
data=base.copy();struct.pack_into('<HH',data,0,640,361);bad('pixel_count_over230400',data,'pixel_budget')
bad('format2_without_minor1',base,'requires_minor1',minor=0)
bad('missing_source_index',base[:-4],'length')
bad('extra_source_index',base+struct.pack('<I',0),'length')
bad('truncated_sample_and_padding',base[:18],'length')
bad('one_trailing_byte',base+b'\0','length')
for n in range(len(base)):bad('payload_truncated_at_'+str(n),base[:n],'length')
# A well-formed tile may require metadata rejection; do not confuse these with wire failures.
projection_invalid=[]
for name,index,source,origin,stride in [('source_index_out_of_bounds',16,[8,2],[2,1],2),('source_index_wrong_reduction_block',14,[8,2],[2,1],2),('missing_source_resolution',10,None,[2,1],2),('zero_source_dimension',10,[0,2],[2,1],2),('negative_origin',10,[8,2],[-1,1],2),('origin_outside_source',10,[8,2],[8,1],2),('zero_stride',10,[8,2],[2,1],0)]:
 data=base.copy();struct.pack_into('<I',data,20,index)
 projection_invalid.append(dict(name=name,frame_hex=frame(data).hex(),source_resolution=source,sample_origin=origin,sample_stride=stride,expected_error='projection_metadata',wire_must_accept=True))
manifest=dict(description='Independent stdlib struct-packed DPTH minor1 format2 original scalar depth, all11 pinned SDK datatypes; exact integer values encoded as decimal strings',abi='ABI.md',producer='produce.py',valid=valid,legacy=legacy,invalid_wire=invalid,invalid_projection=projection_invalid)
OUTPUT.joinpath('typed-depth.json').write_text(json.dumps(manifest,indent=2,allow_nan=False)+'\n')
print('valid',len(valid),'legacy',1,'invalid_wire',len(invalid),'invalid_projection',len(projection_invalid))
