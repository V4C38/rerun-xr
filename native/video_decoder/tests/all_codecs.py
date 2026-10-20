"""Synthetic codec regressions; separate from authentic video acceptance."""
import ctypes as C
import json,os,subprocess
from pathlib import Path
root=Path(__file__).resolve().parents[3]
scratch=Path(os.environ['RERUN_XR_BUILDS'])/'video-decoder/codec-regressions';scratch.mkdir(parents=True,exist_ok=True)
lib=C.CDLL(str(scratch.parent/'librerun_video_decoder.dylib'))
class Frame(C.Structure):_fields_=[(name,C.c_int) for name in ['token','width','height','y_stride','uv_stride','matrix','full_range','metadata_known']]+[('pts',C.c_int64),('y',C.c_void_p),('uv',C.c_void_p)]
lib.rv_video_create.argtypes=[C.c_int]*4+[C.c_void_p,C.c_int,C.c_int];lib.rv_video_create.restype=C.c_void_p
lib.rv_video_send.argtypes=[C.c_void_p,C.c_void_p,C.c_int,C.c_int64,C.c_int];lib.rv_video_receive.argtypes=[C.c_void_p,C.POINTER(Frame)];lib.rv_video_release.argtypes=[C.c_void_p,C.c_int];lib.rv_video_destroy.argtypes=[C.c_void_p]
def unhex(text):return bytes.fromhex(''.join(line.split(':',1)[1].split('  ')[0].replace(' ','') for line in text.strip().splitlines()))
results=[]
for codec,name,options in [(0,'libx264',[]),(1,'libx265',['-x265-params','pools=1:frame-threads=1:log-level=error']),(2,'libaom-av1',['-cpu-used','8']),(3,'libvpx',['-deadline','realtime']),(4,'libvpx-vp9',['-deadline','realtime'])]:
 path=scratch/(name+'.mkv')
 subprocess.run(['ffmpeg','-v','error','-f','lavfi','-i','testsrc2=size=64x48:rate=6:duration=1','-c:v',name,'-threads','2',*options,'-y',str(path)],check=True)
 probe=json.loads(subprocess.check_output(['ffprobe','-v','error','-select_streams','v:0','-show_packets','-show_frames','-show_streams','-show_data','-of','json',str(path)]));stream=probe['streams'][0];csd=unhex(stream.get('extradata',''));items=probe['packets_and_frames'];packets=[p for p in items if p['type']=='packet'];expected=[int(f['pts']) for f in items if f['type']=='frame'];reference=subprocess.check_output(['ffmpeg','-v','error','-i',str(path),'-pix_fmt','nv12','-f','rawvideo','-'])
 decoder=lib.rv_video_create(codec,64,48,921600,csd,len(csd),1000);assert decoder,name
 output=[];actual=[]
 try:
  def receive():
   while True:
    frame=Frame();result=lib.rv_video_receive(decoder,C.byref(frame));assert result>=0,(name,result)
    if result!=1:return result
    assert frame.width==64 and frame.height==48
    actual.append(frame.pts);output.append(C.string_at(frame.y,64*48)+C.string_at(frame.uv,64*24));lib.rv_video_release(decoder,frame.token)
  for packet in packets:
   data=unhex(packet['data'])
   while True:
    result=lib.rv_video_send(decoder,data,len(data),int(packet['pts']),int('K' in packet['flags']));assert result>=0,name
    if result==0:break
    receive()
   receive()
  while lib.rv_video_send(decoder,None,0,0,0)==1:receive()
  while receive()!=2:pass
  assert actual==expected,(name,actual,expected)
  assert b''.join(output)==reference,name+' plane mismatch'
  results.append({'codec':name,'frames':len(actual),'pts_exact':True,'independent_nv12_bytes_exact':True})
 finally:lib.rv_video_destroy(decoder)
(scratch/'results.json').write_text(json.dumps(results,indent=2)+'\n')
print('VIDEO_ALL_CODECS_PASS '+json.dumps(results))
