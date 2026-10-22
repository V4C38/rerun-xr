"""Independent original C ABI encoder, not either Rust or C# transport implementation."""
import ctypes,ctypes.util,hashlib,json,struct,argparse
from pathlib import Path
root=Path(__file__).resolve().parents[1]
parser=argparse.ArgumentParser(description=__doc__);parser.add_argument("--output",type=Path,default=root/"tests/fixtures/zstd/transport.json");args=parser.parse_args();args.output.parent.mkdir(parents=True,exist_ok=True)
path=ctypes.util.find_library('zstd');assert path
z=ctypes.CDLL(path)
z.ZSTD_versionString.restype=ctypes.c_char_p
z.ZSTD_createCCtx.restype=ctypes.c_void_p
z.ZSTD_CCtx_setParameter.argtypes=[ctypes.c_void_p,ctypes.c_int,ctypes.c_int];z.ZSTD_CCtx_setParameter.restype=ctypes.c_size_t
z.ZSTD_compressBound.argtypes=[ctypes.c_size_t];z.ZSTD_compressBound.restype=ctypes.c_size_t
z.ZSTD_compress2.argtypes=[ctypes.c_void_p,ctypes.c_void_p,ctypes.c_size_t,ctypes.c_void_p,ctypes.c_size_t];z.ZSTD_compress2.restype=ctypes.c_size_t
z.ZSTD_isError.argtypes=[ctypes.c_size_t];z.ZSTD_isError.restype=ctypes.c_uint
z.ZSTD_freeCCtx.argtypes=[ctypes.c_void_p]
def compress(source):
 context=z.ZSTD_createCCtx();assert context
 try:
  assert not z.ZSTD_isError(z.ZSTD_CCtx_setParameter(context,100,1))
  assert not z.ZSTD_isError(z.ZSTD_CCtx_setParameter(context,201,1))
  dst=ctypes.create_string_buffer(z.ZSTD_compressBound(len(source)));src=ctypes.create_string_buffer(source)
  n=z.ZSTD_compress2(context,dst,len(dst),src,len(source));assert not z.ZSTD_isError(n);return dst.raw[:n]
 finally:z.ZSTD_freeCCtx(context)
def header(body,flags=1,minor=1):return struct.pack('<4sHHQII',b'PNTS',minor,flags,0xfedcba9876543210,73,len(body))+body
n=1024
payload=struct.pack('<9fIII f',0,0,0,1,2,3,1/65535,2/65535,3/65535,n,1,0,.01)
# PNTS actual header is nine floats + count,flags,radius =48 bytes (no extra u32).
payload=struct.pack('<9fII f',0,0,0,1,2,3,1/65535,2/65535,3/65535,n,1,.01)+struct.pack('<4H',1,2,3,0)*n+bytes([128,40,200,255])*n
body=compress(payload);canonical=header(payload,0);valid=[{'name':'independent_native_C_points','canonical_hex':canonical.hex(),'wire_hex':header(body).hex()},{'name':'legacy_layout_preserved_on_negotiated_connection','canonical_hex':header(payload,0,0).hex(),'wire_hex':header(body,1,0).hex()}]
invalid=[]
def add(name,data,**kw):invalid.append({'name':name,'wire_hex':header(data,**kw).hex()})
corrupt=bytearray(body);corrupt[-1]^=1;add('checksum_corruption',corrupt)
add('concatenated',body+body);add('trailing',body+b'\0');add('truncated',body[:-1]);add('empty',b'');add('skippable',bytes.fromhex('502a4d1800000000'))
add('bomb_content_size',bytes.fromhex('28b52ffda4')+struct.pack('<I',64*1024*1024+1))
add('excessive_window',bytes.fromhex('28b52ffd84ff')+struct.pack('<I',len(payload)))
for name,mask in [('dictionary',1),('reserved',8)]:
 bad=bytearray(body);bad[4]|=mask;add(name,bad)
bad=bytearray(body);bad[4]&=~4;add('missing_checksum',bad)
add('unknown_flags',body,flags=2);add('unknown_minor',body,minor=2)
add('excessive_empty_blocks',bytes.fromhex('28b52ffd2400')+b'\0\0\0'*65537+b'\1\0\0'+b'\0'*4)
bad_payload=bytearray(payload);bad_payload[40:44]=struct.pack('<I',0)
typed_invalid=[{'name':'checksum_valid_invalid_point_layout','canonical_hex':header(bad_payload,0).hex(),'wire_hex':header(compress(bytes(bad_payload))).hex()}]
result={'typed_invalid':typed_invalid,'producer':'ctypes original libzstd C ABI, checksum enabled','native_library':path,'native_version':z.ZSTD_versionString().decode(),'valid':valid,'invalid':invalid}
args.output.write_text(json.dumps(result,indent=2)+'\n');print(json.dumps({'valid':len(valid),'invalid':len(invalid),'native_version':result['native_version'],'sha256':hashlib.sha256(args.output.read_bytes()).hexdigest()}))
