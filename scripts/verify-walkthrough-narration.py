#!/usr/bin/env python3
"""Qualify real walkthrough cue receipts, narrator DSP and ASR of the encoded mixed track.

Run with the pinned local-speech-verification Python environment. This never
generates, substitutes or adds audio to the walkthrough.
"""
import argparse
import difflib
import hashlib
import json
from pathlib import Path
import re
import subprocess
import sys
import unicodedata

import numpy as np

ROOT = Path(__file__).resolve().parents[1]
NARRATION = ROOT / 'clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/Narration'
DEFAULT_PACK = Path('/Volumes/M2_EXT_1/Development/Caches/speech/packs/en-zh-v5-chatterbox-alba')
DEFAULT_ENGLISH_ASR = Path('/Volumes/M2_EXT_1/Development/Caches/speech/verification/whisper-tiny.en-d026532')
ENGLISH_ASR_REPOSITORY = 'csukuangfj/sherpa-onnx-whisper-tiny.en'
ENGLISH_ASR_REVISION = 'd026532c022fa99fd789d6b32446a1df7b6bfc43'
ENGLISH_ASR_FILES = (
    ('tiny.en-encoder.int8.onnx', 12937772, '0ce578b827c94a961aacb8fa14b02f096504b337e5c94be37c36238cbe3e8bc6'),
    ('tiny.en-decoder.int8.onnx', 89853865, '06c0e6ff6348d427e51839219d1c886c18cfdf411e629e33f5e1679bff9c1527'),
    ('tiny.en-tokens.txt', 835554, '306cd27f03c1a714eca7108e03d66b7dc042abe8c258b44c199a7ed9838dd930'),
)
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


def recognition(expected, observed):
    normalized, aliases = normalize_observed(expected, observed)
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
    for name, pair in (('zipformer', primary), ('whisper_tiny_en', english)):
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


def recognizer_for(pack):
    import sherpa_onnx
    require(sherpa_onnx.__version__ == '1.13.8', 'ASR inference runtime must be pinned sherpa-onnx1.13.8')
    manifest_path = pack / 'manifest.json'
    require(digest(manifest_path) == digest(ROOT / 'assistant/speech/manifest.en-zh-v5-chatterbox-alba.json'), 'ASR pack manifest identity differs')
    manifest = json.loads(manifest_path.read_text())
    expected = {row['path']: row for row in manifest['files']}
    for name in manifest['asr'].values():
        row, path = expected[name], pack / name
        require(path.stat().st_size == row['bytes'] and digest(path) == row['sha256'], 'Pinned ASR file differs: ' + name)
    paths = {key: str(pack / value) for key, value in manifest['asr'].items()}
    engine = sherpa_onnx.OnlineRecognizer.from_transducer(**paths, num_threads=2, sample_rate=16000,
                model_type='zipformer', provider='cpu', decoding_method='modified_beam_search', max_active_paths=4)
    return engine, dict(runtime=sherpa_onnx.__version__, manifest_sha256=digest(manifest_path),
                        decoder='modified_beam_search', max_active_paths=4,
                        left_context_seconds=1, tail_seconds=.8,
                        matching='At least two concrete content words when available; one for short transitions. Selected proper nouns/acronyms and generic function words are excluded; fuzzy token ratio >=0.8 tolerates inflection.',
                        phonetic_brand_aliases=[dict(observed=observed, canonical=canonical,
                            only_when_expected=True) for _, canonical, observed in PHONETIC_BRANDS])


def transcribe(engine, audio):
    stream = engine.create_stream()
    def feed(samples):
        stream.accept_waveform(16000, samples)
        while engine.is_ready(stream):
            engine.decode_stream(stream)
    feed(np.zeros(16000, dtype=np.float32))
    for offset in range(0, len(audio), 1600):
        feed(audio[offset:offset + 1600])
    feed(np.zeros(12800, dtype=np.float32))
    stream.input_finished()
    while engine.is_ready(stream):
        engine.decode_stream(stream)
    return engine.get_result(stream)


def english_recognizer_for(cache):
    import sherpa_onnx
    require(sherpa_onnx.__version__ == '1.13.8', 'English ASR runtime must be pinned sherpa-onnx1.13.8')
    for name, size, sha256 in ENGLISH_ASR_FILES:
        path = cache / name
        require(path.is_file() and path.stat().st_size == size and digest(path) == sha256,
                'Pinned English ASR asset is missing or differs: ' + name)
    return sherpa_onnx.OfflineRecognizer.from_whisper(
        encoder=str(cache / ENGLISH_ASR_FILES[0][0]), decoder=str(cache / ENGLISH_ASR_FILES[1][0]),
        tokens=str(cache / ENGLISH_ASR_FILES[2][0]), language='en', task='transcribe',
        num_threads=2, decoding_method='greedy_search', provider='cpu')


def transcribe_english(engine, audio):
    stream = engine.create_stream()
    stream.accept_waveform(16000, audio)
    engine.decode_stream(stream)
    return stream.result.text


def verify(args, report):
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
    engine, policy = recognizer_for(args.pack)
    english_engine = None
    policy['english_fallback'] = dict(repository=ENGLISH_ASR_REPOSITORY, revision=ENGLISH_ASR_REVISION,
        files=[dict(path=name, bytes=size, sha256=sha256) for name, size, sha256 in ENGLISH_ASR_FILES],
        runtime='sherpa-onnx/1.13.8', decoder='greedy_search', provider='cpu', num_threads=2,
        language='en', task='transcribe', expected_text_conditioning=False, identity_verified=False,
        rule='Only after the primary pair fails; the same pinned English recognizer must pass BOTH full original DSP and mixed windows using the unchanged content-word threshold and aliases. Never combine tracks from different recognizers.')
    report.update(capture_sha256=digest(capture_path), narration_sha256=digest(audit_path),
                  video_sha256=digest(args.video), speech_stem_sha256=digest(stem_path),
                  authored_manifest_sha256=digest(NARRATION / 'Manifest.json'),
                  sphere_instance_id=audit['sphere_instance_id'], orb_continuous_frames=len(capture['frames']),
                  orb_persistence_policy='Same active renderer throughout; bounded world-space motion may temporarily leave the view after a head turn.',
                  orb_in_view_frames=sum(frame['narrator']['in_view'] for frame in capture['frames']),
                  orb_out_of_view_frames=sum(not frame['narrator']['in_view'] for frame in capture['frames']),
                  primary_cues=len(primary), recognition_policy=policy, cues=[])
    for cue in primary:
        expected = clips[cue['asset_id']]['spoken_text']
        voice = resample(stem_audio(audit, stem, cue), audit['sample_rate'])
        first = max(0, int((cue['started_frame'] / 30 - .1) * 16000))
        last = min(len(mixed), int((cue['completed_frame'] / 30 + .1) * 16000))
        baseline = dict(stem=recognition(expected, transcribe(engine, voice)),
                        encoded_mixed_track=recognition(expected, transcribe(engine, mixed[first:last])))
        selected, accepted = select_recognition_pair(baseline)
        results = dict(zipformer=baseline)
        row = dict(cue_id=cue['cue_id'], asset_id=cue['asset_id'], text=cue['text'],
                   start_seconds=cue['started_frame'] / 30, completion_seconds=cue['completed_frame'] / 30,
                   frames_consumed=cue['frames_consumed'], sample_rate=cue['sample_rate'],
                   recognizer_selected=selected, recognizer_results=results,
                   stem=baseline['stem'], encoded_mixed_track=baseline['encoded_mixed_track'])
        report['cues'].append(row)
        if selected is None:
            if english_engine is None:
                english_engine = english_recognizer_for(args.english_asr_cache)
                policy['english_fallback']['identity_verified'] = True
            english = dict(stem=recognition(expected, transcribe_english(english_engine, voice)),
                           encoded_mixed_track=recognition(expected, transcribe_english(english_engine, mixed[first:last])))
            results['whisper_tiny_en'] = english
            selected, accepted = select_recognition_pair(baseline, english)
        pair = accepted if accepted is not None else baseline
        row.update(recognizer_selected=selected, stem=pair['stem'], encoded_mixed_track=pair['encoded_mixed_track'])
        print(json.dumps(row, ensure_ascii=False), flush=True)
        require(selected is not None, 'Real recorded speech is not recognizable in both tracks with one pinned recognizer: ' + cue['asset_id'])
    report['result'] = 'passed'


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--capture', required=True, type=Path)
    parser.add_argument('--video', required=True, type=Path)
    parser.add_argument('--output', required=True, type=Path)
    parser.add_argument('--pack', type=Path, default=DEFAULT_PACK)
    parser.add_argument('--english-asr-cache', type=Path, default=DEFAULT_ENGLISH_ASR,
                        help='Existing exact pinned English Whisper cache; no models are downloaded')
    args = parser.parse_args()
    report = dict(result='failed', verifier_sha256=digest(Path(__file__)), scope='Real Unity narration receipts/DSP plus pinned host ASR of the encoded mixed track; no physical-headset claim')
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
