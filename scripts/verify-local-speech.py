#!/usr/bin/env python3
"""Run the selected Chatterbox English, Kokoro Mandarin and bilingual ASR on host CPU.

This explicit model test is not Android/headset qualification or a latency claim.
"""
import argparse,hashlib,json,time,re,sys,gc,importlib.util
from pathlib import Path
import numpy as np
import sherpa_onnx
import soundfile as sf


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--pack',type=Path,default=Path('/Volumes/M2_EXT_1/Development/Caches/speech/packs/en-zh-v5-chatterbox-alba'))
    parser.add_argument('--output',type=Path,default=Path('/Volumes/M2_EXT_1/Development/Builds/ai-assistant/local-speech'))
    args=parser.parse_args();args.output.mkdir(parents=True,exist_ok=True)
    assert sherpa_onnx.__version__=='1.13.8','Unqualified runtime version'
    root=Path(__file__).resolve().parents[1];sys.path.insert(0,str(root))
    from assistant.chatterbox_tts import ChatterboxTts
    spec=importlib.util.spec_from_file_location('authored_speech',root/'scripts/prepare-authored-narration.py');normalizer=importlib.util.module_from_spec(spec);spec.loader.exec_module(normalizer)
    manifest_path=args.pack/'manifest.json';manifest=json.loads(manifest_path.read_text());assert manifest['tts']['english_backend']=='chatterbox_turbo_onnx','Selected English backend differs'
    evidence={'scope':'real-host-cpu-inference; no Android or physical-headset claim','sherpa_runtime':sherpa_onnx.__version__,'english_runtime':'onnxruntime/1.24.4','manifest_sha256':hashlib.sha256(manifest_path.read_bytes()).hexdigest(),'voice_profile_sha256':manifest['voice_profile_sha256'],'asr':[],'tts':[]}
    for row in manifest['files']:
        path=args.pack/row['path']
        with path.open('rb') as stream:actual=hashlib.file_digest(stream,'sha256').hexdigest()
        assert path.stat().st_size==row['bytes'] and actual==row['sha256'],row['path']
    asr=manifest['asr'];path=lambda v:str(args.pack/v)
    recognizer=sherpa_onnx.OnlineRecognizer.from_transducer(encoder=path(asr['encoder']),decoder=path(asr['decoder']),joiner=path(asr['joiner']),tokens=path(asr['tokens']),num_threads=2,sample_rate=16000,model_type='zipformer',provider='cpu',decoding_method='modified_beam_search',max_active_paths=4)
    for name in ['0.wav','1.wav']:
        data,rate=sf.read(args.pack/'asr/test_wavs'/name,dtype='float32');began=time.monotonic();stream=recognizer.create_stream();stream.accept_waveform(16000,np.zeros(16000,dtype='float32'))
        while recognizer.is_ready(stream):recognizer.decode_stream(stream)
        for offset in range(0,len(data),1600):
            stream.accept_waveform(rate,data[offset:offset+1600])
            while recognizer.is_ready(stream):recognizer.decode_stream(stream)
        stream.accept_waveform(16000,np.zeros(12800,dtype='float32'));stream.input_finished()
        while recognizer.is_ready(stream):recognizer.decode_stream(stream)
        text=recognizer.get_result(stream);assert len(text.strip())>=8,'No meaningful transcript'
        evidence['asr'].append({'fixture':name,'transcript':text,'audio_seconds':len(data)/rate,'inference_seconds':time.monotonic()-began});print(json.dumps(evidence['asr'][-1],ensure_ascii=False),flush=True)
    assert any('\u4e00'<=c<='\u9fff' for c in evidence['asr'][0]['transcript']),'Mandarin fixture not decoded'
    assert any(c.isascii() and c.isalpha() for c in evidence['asr'][1]['transcript']),'English fixture not decoded'
    del recognizer
    config=manifest['tts'];pronunciations=set()
    for lexicon in config['lexicons']:
        for line in (args.pack/lexicon).read_text().splitlines():
            parts=line.split()
            if parts:pronunciations.add(parts[0].lower())
    tts=None;loaded_language=None
    cases=[('Welcome. Would you like to take a quick tour?','en'),('Rerun XR brings physical AI data to life.','en'),('This is a Unitree Go2 robot.','en'),('This is an MRI scanner.','en'),('Where is the hippocampus?','en'),('What is this?','en'),('你好。我可以带你查看机器人。','zh'),('海马体是大脑的一部分。','zh'),('Bulleted list','en'),('The lamp was still warm.','en'),('Explore recorded entities.','en'),('Hide the global costmap.','en')]
    for index,(text,language) in enumerate(cases*2):
        normalized=text.replace('’',"'");digits=['零','一','二','三','四','五','六','七','八','九'] if language=='zh' else ['zero','one','two','three','four','five','six','seven','eight','nine'];normalized=re.sub('[0-9]',lambda m:' '+digits[int(m[0])]+' ',normalized)
        normalized=normalizer.normalize_terminal(normalized,language)
        if language!=loaded_language:
            del tts;gc.collect()
            if language=='en':tts=ChatterboxTts(args.pack,config['chatterbox'],2)
            else:
                model=sherpa_onnx.OfflineTtsModelConfig(kokoro=sherpa_onnx.OfflineTtsKokoroModelConfig(model=path(config['model']),voices=path(config['voices']),tokens=path(config['tokens']),data_dir=path(config['data_dir']),lexicon=','.join(path(x) for x in config['lexicons']),lang=config['lang']),num_threads=2,provider='cpu')
                tts=sherpa_onnx.OfflineTts(sherpa_onnx.OfflineTtsConfig(model=model,rule_fsts=','.join(path(x) for x in config['rule_fsts'])))
            loaded_language=language
        if language=='zh':
            for word in re.findall(r"[^\W\d_]+(?:'[^\W\d_]+)*",normalized.lower()):
                assert word in pronunciations or all('\u4e00'<=c<='\u9fff' and c in pronunciations for c in word),'Missing pronunciation: '+word
        began=time.monotonic();audio=tts.generate(normalized) if language=='en' else tts.generate(normalized,sid=config['zh_speaker']);values=np.asarray(audio.samples);rms=float(np.sqrt(np.mean(values*values)));clipped=float(np.mean(np.abs(values)>=.99))
        assert len(values)>0 and np.isfinite(values).all() and .00001<=rms<=.8 and clipped<=.02,'Invalid synthesized audio'
        filename=f'tts-{index:02d}-{language}.wav';sf.write(args.output/filename,values,audio.sample_rate,subtype='PCM_16')
        record={'text':text,'synthesis_text':normalized,'language':language,'engine':'chatterbox_turbo_onnx' if language=='en' else 'kokoro','voice':config[language+'_voice'],'file':filename,'sample_rate':audio.sample_rate,'audio_seconds':len(values)/audio.sample_rate,'inference_seconds':time.monotonic()-began,'rms':rms,'clipped_fraction':clipped};evidence['tts'].append(record);print(json.dumps(record,ensure_ascii=False),flush=True)
    del tts
    recognizer=sherpa_onnx.OnlineRecognizer.from_transducer(encoder=path(asr['encoder']),decoder=path(asr['decoder']),joiner=path(asr['joiner']),tokens=path(asr['tokens']),num_threads=2,sample_rate=16000,model_type='zipformer',provider='cpu',decoding_method='modified_beam_search',max_active_paths=4)
    evidence['roundtrip']=[]
    for index,keyword in [(0,'TOUR'),(2,'ROBOT'),(3,'SCANNER'),(4,'HIPPOCAMPUS'),(5,'WHAT'),(6,'机器人'),(7,'大脑'),(10,'ENTITIES'),(11,'COST MAP')]:
        row=evidence['tts'][index];samples,rate=sf.read(args.output/row['file'],dtype='float32');samples=np.interp(np.arange(int(len(samples)*16000/rate))*rate/16000,np.arange(len(samples)),samples).astype('float32');stream=recognizer.create_stream();stream.accept_waveform(16000,np.zeros(16000,dtype='float32'))
        while recognizer.is_ready(stream):recognizer.decode_stream(stream)
        for offset in range(0,len(samples),1600):
            stream.accept_waveform(16000,samples[offset:offset+1600])
            while recognizer.is_ready(stream):recognizer.decode_stream(stream)
        stream.accept_waveform(16000,np.zeros(12800,dtype='float32'));stream.input_finished()
        while recognizer.is_ready(stream):recognizer.decode_stream(stream)
        text=recognizer.get_result(stream);observed={'file':row['file'],'actual_transcript':text,'keyword':keyword,'keyword_found':keyword.replace(' ','') in text.upper().replace(' ','')};evidence['roundtrip'].append(observed);print(json.dumps(observed,ensure_ascii=False),flush=True)
    evidence['recognition_policy']={'decoder':'modified_beam_search','max_active_paths':4,'left_context_seconds':1,'tail_seconds':.8}
    failures=[row['keyword'] for row in evidence['roundtrip'] if not row['keyword_found']]
    evidence['result']='failed' if failures else 'passed';(args.output/'verification.json').write_text(json.dumps(evidence,ensure_ascii=False,indent=2)+'\n')
    assert not failures,'Speech roundtrip did not recover: '+', '.join(failures)

if __name__=='__main__':main()
