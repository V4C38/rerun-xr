#!/usr/bin/env python3
"""Independent FFmpeg/source-frame oracle; never uses server resampler/waveform code."""
import argparse,array,hashlib,json,math,pathlib,struct,subprocess

def sha(path):
    h=hashlib.sha256()
    with path.open('rb') as f:
        while b:=f.read(65536):h.update(b)
    return h.hexdigest()

def main():
    p=argparse.ArgumentParser();p.add_argument('--source',type=pathlib.Path,required=True);p.add_argument('--decoded',type=pathlib.Path,required=True);p.add_argument('--reference',type=pathlib.Path,required=True);p.add_argument('--ffmpeg',required=True);p.add_argument('--output',type=pathlib.Path,required=True);a=p.parse_args()
    m=json.loads((a.decoded/'manifest.json').read_text());assert m['source_rate']==44100 and m['source_channels']==2
    assert sha(a.source)=='ed371d45933c5aaf95e705fb95ce37410727b96b2b3aaf6ad3cdb9f2bae54d43'
    assert a.reference.stat().st_size==m['source_frames']*8
    maximum=0.;square=0.;count=0
    with a.reference.open('rb') as ref,(a.decoded/'mono.f32').open('rb') as mono:
        while b:=ref.read(65536):
            v=array.array('f');v.frombytes(b);ours=array.array('f');ours.frombytes(mono.read(len(b)//2))
            for i,value in enumerate(ours):
                expected=(v[2*i]+v[2*i+1])*.5;err=abs(value-expected);maximum=max(maximum,err);square+=err*err;count+=1
    assert maximum<2e-5,maximum
    probes=[];max_pcm_error=0
    with a.reference.open('rb') as ref,(a.decoded/'pcm.i16').open('rb') as pcm:
        frames=m['output_frames']
        for frame in [0,1,47999,48000,48001,60*48000+5917,frames-2,frames-1]:
            numerator=frame*m['source_rate'];source_index,t=divmod(numerator,48000);ref.seek(source_index*8)
            block=ref.read(16);v=struct.unpack('<'+str(len(block)//4)+'f',block)
            expected=[]
            for channel in range(2):
                lo=v[channel];hi=v[channel+2] if len(v)>2 else lo
                value=(lo+(hi-lo)*(t/48000))*32768
                q=math.floor(value+.5) if value>=0 else math.ceil(value-.5)
                expected.append(max(-32768,min(32767,q)))
            pcm.seek(frame*4);actual=struct.unpack('<hh',pcm.read(4));err=max(abs(x-y) for x,y in zip(actual,expected));max_pcm_error=max(max_pcm_error,err)
            assert err<=3,(frame,actual,expected)
            probes.append(dict(output_frame=frame,source_index=source_index,phase_numerator=t,phase_denominator=48000,reference_i16=expected,actual_i16=actual))
    # Each source block's extrema is compared directly with the independent decoder, not another hierarchy.
    waves=[]
    with a.reference.open('rb') as ref,(a.decoded/'wave-0.bin').open('rb') as index:
        leaves=m['level_counts'][0]
        for block in [0,1,187,leaves//2,leaves-1]:
            first=block*256;end=min(first+256,m['source_frames']);ref.seek(first*8)
            values=struct.unpack('<'+str((end-first)*2)+'f',ref.read((end-first)*8));v=[(values[2*i]+values[2*i+1])*.5 for i in range(end-first)]
            index.seek(block*8);actual=struct.unpack('<ff',index.read(8));expected=(min(v),max(v));assert max(abs(x-y) for x,y in zip(actual,expected))<2e-5
            waves.append(dict(source_frame_window=[first,end],ffmpeg_minmax=expected,actual_minmax=actual))
    report=dict(result='passed',source_sha256=sha(a.source),reference_sha256=sha(a.reference),ffmpeg_version=subprocess.check_output([a.ffmpeg,'-version'],text=True).splitlines()[0],reference_command=['-threads','1','-i',str(a.source),'-map','0:a:0','-acodec','pcm_f32le','-f','f32le',str(a.reference)],source_frames=m['source_frames'],source_rate=m['source_rate'],source_mono_frames_compared=count,max_mono_error=maximum,rms_mono_error=math.sqrt(square/count),max_pcm_lsb_error=max_pcm_error,pcm_probes=probes,waveform_probes=waves,output_frames=m['output_frames'],full_i64_start=1700000000000000001,recording_placement='SDK authored; authentic encoded performance unchanged',hardware_audio_verified=False)
    a.output.write_text(json.dumps(report,indent=2)+'\n');print(json.dumps({k:report[k] for k in ['result','source_mono_frames_compared','max_mono_error','max_pcm_lsb_error']}))
if __name__=='__main__':main()
