#!/usr/bin/env python3
"""Qualify real walkthrough cue receipts, narrator DSP and ASR of the encoded mixed track.

Run with the shared RGBD verification Python and a private OpenAI credential. This never
generates, substitutes or adds audio to the walkthrough.
"""
import argparse
import difflib
from functools import lru_cache
import hashlib
import json
from pathlib import Path
import re
import subprocess
import sys
import time
import unicodedata

import numpy as np

ROOT = Path(__file__).resolve().parents[1]
NARRATION = ROOT / 'clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/Narration'
# ASR need not reproduce proper nouns or letter/number spellings. Concrete
# content words remain mandatory, including the sole verb in short transitions.
STOP = set("a an the this that is it its what how with to of in on and or by for you your can now let lets s would like take quick we ll us two one zero three four five six seven eight nine rerun xr ai mri unitree go so".split())
PHONETIC_BRANDS = ((r'\beyepad\b', 'iPad', 'EYEPAD'),
                   (r'\blie\s+dar\b', 'LiDAR', 'LIE DAR'))


def digest(path):
    result = hashlib.sha256()
    with Path(path).open('rb') as stream:
        for block in iter(lambda: stream.read(1048576), b''):
            result.update(block)
    return result.hexdigest()


def require(condition, message):
    if not condition:
        raise ValueError(message)


def content_words(text):
    text = unicodedata.normalize('NFKC', text).lower().replace('’', "'")
    return set(re.findall(r'[a-z]+', text)) - STOP


def normalize_observed(expected, observed):
    """Two spellings observed in actual reference ASR; preserve the raw transcript.

    Apply an alias only when that brand is in the expected cue. Do not map
    arbitrary soundalikes, word fragments, or unrelated narration.
    """
    normalized, aliases = observed, []
    wanted = content_words(expected)
    for pattern, canonical, _ in PHONETIC_BRANDS:
        if canonical.lower() not in wanted:
            continue
        def replace(match):
            aliases.append(dict(observed=match.group(0), canonical=canonical))
            return canonical
        normalized = re.sub(pattern, replace, normalized, flags=re.IGNORECASE)
    return normalized, aliases


@lru_cache(maxsize=512)
def simplified_chinese(text):
    """Canonicalize ASR script with the macOS review host's ICU transliterator.

    This changes character forms only, without supplying expected words to ASR.
    Preserve the raw transcript separately in every recognition receipt.
    """
    if sys.platform != 'darwin':
        return text
    import ctypes
    cf = ctypes.CDLL('/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation')
    cf.CFStringCreateWithCString.argtypes = [ctypes.c_void_p, ctypes.c_char_p, ctypes.c_uint32]
    cf.CFStringCreateWithCString.restype = ctypes.c_void_p
    cf.CFStringCreateMutableCopy.argtypes = [ctypes.c_void_p, ctypes.c_long, ctypes.c_void_p]
    cf.CFStringCreateMutableCopy.restype = ctypes.c_void_p
    cf.CFStringTransform.argtypes = [ctypes.c_void_p, ctypes.c_void_p, ctypes.c_void_p, ctypes.c_bool]
    cf.CFStringTransform.restype = ctypes.c_bool
    cf.CFStringGetCString.argtypes = [ctypes.c_void_p, ctypes.c_char_p, ctypes.c_long, ctypes.c_uint32]
    cf.CFStringGetCString.restype = ctypes.c_bool
    cf.CFRelease.argtypes = [ctypes.c_void_p]
    source = cf.CFStringCreateWithCString(None, text.encode(), 0x08000100)
    value = cf.CFStringCreateMutableCopy(None, 0, source)
    transform = cf.CFStringCreateWithCString(None, b'Traditional-Simplified', 0x08000100)
    try:
        require(cf.CFStringTransform(value, None, transform, False), 'Chinese script normalization failed')
        buffer = ctypes.create_string_buffer(len(text.encode()) * 4 + 1)
        require(cf.CFStringGetCString(value, buffer, len(buffer), 0x08000100), 'Chinese script normalization exceeds buffer')
        return buffer.value.decode()
    finally:
        for pointer in (source, value, transform):
            cf.CFRelease(pointer)


def recognition(expected, observed):
    normalized, aliases = normalize_observed(expected, observed)
    if re.search(r'[\u3400-\u9fff]', expected):
        normalized = simplified_chinese(normalized)
        # Mandarin has no word spaces. Compare concrete adjacent characters rather
        # than allowing Latin-only matching to accept or reject an entire cue.
        def pairs(value):
            runs=re.findall(r'[\u3400-\u9fff]+',unicodedata.normalize('NFKC',value))
            common={'这是','就是','这个','我们','可以','一台','现在','让我们','您的'}
            return {run[i:i+2] for run in runs for i in range(len(run)-1)}-common
        wanted,found=pairs(expected),pairs(normalized)
        require(wanted,'Mandarin narration has no auditable content')
        matched=sorted(wanted&found);required=max(min(2,len(wanted)),(len(wanted)+1)//2)
        return dict(passed=len(matched)>=required,expected_content_words=sorted(wanted),matched_content_words=matched,required_matches=required,actual_transcript=observed,observed_normalized=normalized,phonetic_brand_aliases=aliases,matching='Mandarin adjacent-character coverage')
    wanted, found = content_words(expected), content_words(normalized)
    require(wanted, 'Authored narration has no auditable content words')
    matched = sorted(word for word in wanted if any(
        word == actual or min(len(word), len(actual)) >= 3 and
        difflib.SequenceMatcher(None, word, actual).ratio() >= .8 for actual in found))
    # Two concrete words where available; a short transition may contain only
    # "sees" or "captured". Do not treat generic "this is" as speech evidence.
    required = min(2, len(wanted))
    return dict(passed=len(matched) >= required, expected_content_words=sorted(wanted),
                matched_content_words=matched, required_matches=required,
                actual_transcript=observed, observed_normalized=normalized,
                phonetic_brand_aliases=aliases)


def select_recognition_pair(primary, english=None):
    """One recognizer must independently qualify both complete audio windows."""
    for name, pair in (('gpt-transcribe', primary),):
        if pair is not None and all(pair[track]['passed'] for track in ('stem', 'encoded_mixed_track')):
            return name, pair
    return None, None


def validate_orb_frame(orb, identity, index):
    require(orb.get('sphere_instance_id') == identity and orb.get('rendering_ready') is True,
            'Orb renderer disappeared/replaced at frame ' + str(index))
    require(type(orb.get('in_view')) is bool, 'Missing actual orb viewport observation at frame ' + str(index))


def structural_evidence(capture, audit, catalogue, manifest):
    require(capture.get('result') == 'passed', 'Production capture did not pass')
    require(audit.get('format') == 'rerun-xr-walkthrough-narration/1', 'Missing production narration audit')
    frames = capture['frames']
    require(frames and frames[0]['step'] == 'Boot', 'Narrator proof must begin with the startup/logo frames')
    require(audit['orb_observed_frames'] == len(frames), 'Orb proof skipped a capture frame')
    require(audit['dropped_audio_blocks'] == 0, 'Narrator DSP tap dropped audio')
    identity = audit['sphere_instance_id']
    require(identity != 0, 'Missing persistent orb identity')
    for index, frame in enumerate(frames):
        orb = frame.get('narrator', {})
        require(abs(frame['seconds'] - index / 30) < 1e-6, 'Capture timeline skipped a frame')
        validate_orb_frame(orb, identity, index)
    lines = {row['id']: row for row in catalogue['lines']}
    clips = {row['id']: row for row in manifest['clips']}
    primary = [cue for cue in audit['cues'] if cue['primary']]
    require(primary, 'No primary narration receipts were captured')
    for cue in primary:
        label = cue['cue_id']
        require(cue['status'] == 'completed' and cue['canceled_frame'] < 0,
                'Primary narration was skipped or interrupted: ' + label)
        require(0 <= cue['announced_frame'] <= cue['started_frame'] <= cue['completed_frame'] < len(frames),
                'Invalid actual playback frame receipts: ' + label)
        require(cue['origin'] == 'authored' and cue['asset_id'] in clips,
                'Primary narration did not consume an authored app asset: ' + label)
        asset, line = clips[cue['asset_id']], lines[cue['asset_id']]
        require(cue['text'] == line['text'] and asset['text_sha256'] == hashlib.sha256(cue['text'].encode()).hexdigest(),
                'Spoken text differs from the purple line: ' + label)
        require(cue['pcm_sha256'] == asset['pcm_sha256'] and cue['frames_total'] == asset['frames']
                and cue['frames_consumed'] == asset['frames'] and cue['sample_rate'] == asset['sample_rate'],
                'Narration was accepted without complete matching PCM consumption: ' + label)
        elapsed = (cue['completed_frame'] - cue['started_frame']) / 30
        require(abs(elapsed - asset['frames'] / asset['sample_rate']) <= .2,
                'Cue duration does not match captured playback time: ' + label)
    return primary, clips


def stem_audio(audit, stem, cue):
    pieces = []
    low, high = cue['started_frame'] - 2, cue['completed_frame'] + 2
    for block in audit['chunks']:
        if low <= block['capture_frame'] <= high:
            count, channels = block['frames'], block['channels']
            offset = block['offset_samples']
            pieces.append(np.asarray(stem[offset:offset + count * channels]).reshape(count, channels).mean(axis=1))
    require(pieces, 'No real narrator DSP blocks for ' + cue['cue_id'])
    audio = np.concatenate(pieces).astype(np.float32)
    require(np.isfinite(audio).all() and float(np.sqrt(np.mean(audio * audio))) > .00001,
            'Narrator DSP stem is silent/nonfinite: ' + cue['cue_id'])
    return audio


def resample(audio, rate):
    if rate == 16000:
        return audio.astype(np.float32)
    count = int(len(audio) * 16000 / rate)
    return np.interp(np.arange(count) * rate / 16000, np.arange(len(audio)), audio).astype(np.float32)


def recognizer_for():
    sys.path.insert(0,str(ROOT))
    from assistant.credentials import load_api_key
    key=load_api_key()
    require(key,'OpenAI credential is required for recorded speech verification')
    return key,dict(provider='OpenAI',model='gpt-transcribe',expected_text_conditioning=False,
        matching='The same recognizer must pass both original DSP and encoded mixed-track windows. Original content-word thresholds and explicit phonetic aliases remain unchanged.')


def transcribe(key,audio):
    import io,wave,uuid,urllib.request,urllib.error
    pcm=(np.clip(audio,-1,1)*32767).astype('<i2').tobytes();buffer=io.BytesIO()
    with wave.open(buffer,'wb') as file:file.setnchannels(1);file.setsampwidth(2);file.setframerate(16000);file.writeframes(pcm)
    boundary='xr-'+uuid.uuid4().hex;head=('--'+boundary+'\r\nContent-Disposition: form-data; name="model"\r\n\r\ngpt-transcribe\r\n--'+boundary+'\r\nContent-Disposition: form-data; name="file"; filename="speech.wav"\r\nContent-Type: audio/wav\r\n\r\n').encode()
    body=head+buffer.getvalue()+('\r\n--'+boundary+'--\r\n').encode()
    request=urllib.request.Request('https://api.openai.com/v1/audio/transcriptions',data=body,headers={'Authorization':'Bearer '+key,'Content-Type':'multipart/form-data; boundary='+boundary})
    for attempt in range(3):
        try:
            with urllib.request.urlopen(request,timeout=90) as response:data=response.read(1024*1024+1)
            break
        except urllib.error.HTTPError as error:
            reason='HTTP '+str(error.code);retry=error.code in (408,429,500,502,503,504)
        except (urllib.error.URLError,TimeoutError,OSError) as error:
            reason=type(error).__name__;retry=True
        if not retry or attempt==2:raise ValueError('Audio transcription request failed: '+reason) from None
        print('Retrying transcription transport ('+reason+')',file=sys.stderr,flush=True)
        time.sleep(2**attempt)
    require(len(data)<=1024*1024,'Transcription exceeds bounds');value=json.loads(data)
    require(isinstance(value.get('text'),str),'Transcription text missing');return value['text']


def reusable_cues(previous,current):
    bindings=('capture_sha256','narration_sha256','video_sha256','speech_stem_sha256','authored_manifest_sha256','recognition_policy')
    if any(not current.get(key) or previous.get(key)!=current[key] for key in bindings):return {}
    return {row['cue_id']:row for row in previous.get('cues',[]) if row.get('cue_id') and row.get('recognizer_selected') and row.get('stem',{}).get('passed') and row.get('encoded_mixed_track',{}).get('passed')}


def verify(args, report):
    try:previous=json.loads(args.output.read_text())
    except (OSError,ValueError):previous={}
    capture_path, audit_path = args.capture / 'capture.json', args.capture / 'narration.json'
    capture, audit = json.loads(capture_path.read_text()), json.loads(audit_path.read_text())
    catalogue = json.loads((NARRATION / 'Catalogue.json').read_text())
    manifest = json.loads((NARRATION / 'Manifest.json').read_text())
    require(manifest['catalogue_sha256'] == digest(NARRATION / 'Catalogue.json'), 'Authored catalogue changed')
    primary, clips = structural_evidence(capture, audit, catalogue, manifest)
    require(audit['stem_file'] == 'narration-stem.f32', 'Unknown speech stem format')
    stem_path = args.capture / audit['stem_file']
    require(stem_path.stat().st_size == audit['stem_samples'] * 4, 'DSP stem length differs from receipts')
    stem = np.memmap(stem_path, dtype='<f4', mode='r')
    offset = 0
    for block in audit['chunks']:
        require(block['offset_samples'] == offset and block['frames'] > 0 and 1 <= block['channels'] <= 8,
                'Noncontiguous or invalid real DSP block')
        offset += block['frames'] * block['channels']
    require(offset == len(stem) and len(stem) > 0, 'DSP metadata does not cover its actual samples')
    mixed = subprocess.run(['ffmpeg', '-v', 'error', '-i', str(args.video), '-vn', '-ac', '1',
                '-ar', '16000', '-f', 'f32le', 'pipe:1'], check=True, capture_output=True).stdout
    mixed = np.frombuffer(mixed, dtype='<f4')
    require(np.isfinite(mixed).all() and abs(len(mixed) / 16000 - len(capture['frames']) / 30) < .2,
            'Encoded mixed audio is absent or differs from the video capture timeline')
    engine, policy = recognizer_for()
    report.update(capture_sha256=digest(capture_path), narration_sha256=digest(audit_path),
                  video_sha256=digest(args.video), speech_stem_sha256=digest(stem_path),
                  authored_manifest_sha256=digest(NARRATION / 'Manifest.json'),
                  sphere_instance_id=audit['sphere_instance_id'], orb_continuous_frames=len(capture['frames']),
                  orb_persistence_policy='Same active renderer throughout; bounded world-space motion may temporarily leave the view after a head turn.',
                  orb_in_view_frames=sum(frame['narrator']['in_view'] for frame in capture['frames']),
                  orb_out_of_view_frames=sum(not frame['narrator']['in_view'] for frame in capture['frames']),
                  primary_cues=len(primary), recognition_policy=policy, cues=[])
    reusable=reusable_cues(previous,report)
    for cue in primary:
        expected = clips[cue['asset_id']]['spoken_text']
        voice = resample(stem_audio(audit, stem, cue), audit['sample_rate'])
        first = max(0, int((cue['started_frame'] / 30 - .1) * 16000))
        last = min(len(mixed), int((cue['completed_frame'] / 30 + .1) * 16000))
        prior=reusable.get(cue['cue_id'])
        if prior and (prior.get('asset_id'),prior.get('start_seconds'),prior.get('completion_seconds'),prior.get('frames_consumed'))==(cue['asset_id'],cue['started_frame']/30,cue['completed_frame']/30,cue['frames_consumed']):
            # Re-run current matching rules against independently recognized transcripts
            # only when every captured-media/catalogue binding is unchanged.
            baseline=dict(stem=recognition(expected,prior['stem']['actual_transcript']),encoded_mixed_track=recognition(expected,prior['encoded_mixed_track']['actual_transcript']))
            report['reused_cues']=report.get('reused_cues',0)+1
        else:
            baseline = dict(stem=recognition(expected, transcribe(engine, voice)),
                            encoded_mixed_track=recognition(expected, transcribe(engine, mixed[first:last])))
        selected, accepted = select_recognition_pair(baseline)
        results = dict(openai_transcribe=baseline)
        row = dict(cue_id=cue['cue_id'], asset_id=cue['asset_id'], text=cue['text'],
                   start_seconds=cue['started_frame'] / 30, completion_seconds=cue['completed_frame'] / 30,
                   frames_consumed=cue['frames_consumed'], sample_rate=cue['sample_rate'],
                   recognizer_selected=selected, recognizer_results=results,
                   stem=baseline['stem'], encoded_mixed_track=baseline['encoded_mixed_track'])
        report['cues'].append(row)
        args.output.write_text(json.dumps(report,ensure_ascii=False,indent=2)+'\n')
        pair = accepted if accepted is not None else baseline
        row.update(recognizer_selected=selected, stem=pair['stem'], encoded_mixed_track=pair['encoded_mixed_track'])
        print(json.dumps(row, ensure_ascii=False), flush=True)
        require(selected is not None, 'Real recorded speech is not recognizable in both tracks with one recognizer: ' + cue['asset_id'])
    report['result'] = 'passed'


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--capture', required=True, type=Path)
    parser.add_argument('--video', required=True, type=Path)
    parser.add_argument('--output', required=True, type=Path)
    args = parser.parse_args()
    args.output.parent.mkdir(parents=True,exist_ok=True)
    report = dict(result='failed', verifier_sha256=digest(Path(__file__)), scope='Real Unity narration receipts/DSP plus OpenAI transcription of the encoded mixed track; no physical-headset claim')
    try:
        verify(args, report)
    except Exception as error:
        report['error'] = str(error)
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(report, ensure_ascii=False, indent=2) + '\n')
    print(json.dumps(dict(result=report['result'], evidence=str(args.output), error=report.get('error'))), flush=True)
    return 0 if report['result'] == 'passed' else 1


if __name__ == '__main__':
    sys.exit(main())
