"""Independent FFprobe packet oracle versus the actual Editor decoder C ABI."""
import ctypes as C
import json, os, re, subprocess
from pathlib import Path
root=Path(__file__).resolve().parents[3]
fixture=root/'server/tests/fixtures/video/bframes-h264.mp4'
probe=json.loads(subprocess.check_output(['ffprobe','-v','error','-select_streams','v:0','-show_streams','-show_packets','-show_frames','-show_data','-of','json',str(fixture)]))
def unhex(value):
    return bytes.fromhex(''.join(line.split(':',1)[1].split('  ')[0].replace(' ','') for line in value.strip().splitlines()))
lib=C.CDLL(str(Path(os.environ['RERUN_XR_BUILDS'])/'video-decoder/librerun_video_decoder.dylib'))
class Frame(C.Structure):_fields_=[(name,C.c_int) for name in ['token','width','height','y_stride','uv_stride','matrix','full_range','metadata_known']]+[('pts',C.c_int64),('y',C.c_void_p),('uv',C.c_void_p)]
lib.rv_video_create.argtypes=[C.c_int]*4+[C.c_void_p,C.c_int,C.c_int];lib.rv_video_create.restype=C.c_void_p
lib.rv_video_send.argtypes=[C.c_void_p,C.c_void_p,C.c_int,C.c_int64,C.c_int]
lib.rv_video_receive.argtypes=[C.c_void_p,C.POINTER(Frame)]
lib.rv_video_release.argtypes=[C.c_void_p,C.c_int];lib.rv_video_destroy.argtypes=[C.c_void_p]
stream=probe['streams'][0];csd=unhex(stream['extradata']);decoder=lib.rv_video_create(0,stream['width'],stream['height'],2304000,csd,len(csd),90000);assert decoder
items=probe.get('packets_and_frames',[]);packets=[item for item in items if item['type']=='packet'];frames=[item for item in items if item['type']=='frame'];expected=[int(frame['pts']) for frame in frames]
actual=[];leases=[];bounded=False
try:
 def receive(release=True):
    global bounded
    while True:
      frame=Frame();result=lib.rv_video_receive(decoder,C.byref(frame));assert result>=0,result
      if result!=1:return result
      assert frame.width==32 and frame.height==24 and frame.y_stride==32 and frame.uv_stride==32
      actual.append(frame.pts);assert C.string_at(frame.y,32*24)
      if release:lib.rv_video_release(decoder,frame.token)
      else:
       leases.append(frame.token)
       if len(leases)==3:
        assert lib.rv_video_receive(decoder,C.byref(Frame()))==0;bounded=True
        for token in leases:lib.rv_video_release(decoder,token)
        leases.clear();return 0
 for packet in packets:
    data=unhex(packet['data'])
    while True:
     result=lib.rv_video_send(decoder,data,len(data),int(packet['pts']),int('K' in packet['flags']));assert result>=0
     if result==0:break
     receive()
    receive(release=bounded)
 while lib.rv_video_send(decoder,None,0,0,0)==1:receive()
 while receive()!=2:pass
 assert actual==expected,(actual,expected)
 assert bounded,'Three-frame lease bound not exercised'
 print('VIDEO_EDITOR_NATIVE_PASS source_pts_exact=true b_frames=true outputs='+str(len(actual))+' leased_pool_bound=3 eof=true')
finally:lib.rv_video_destroy(decoder)
