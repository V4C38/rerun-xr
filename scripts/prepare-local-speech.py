#!/usr/bin/env python3
"""Validate the capture-only Android bridge. Speech inference runs through OpenAI."""
from pathlib import Path
import json
ROOT=Path(__file__).resolve().parents[1]

def main():
    plugin=ROOT/'clients/unity/Assets/Plugins/Android'
    for name in ('rerunxr-sherpa.aar','rerunxr-onnxruntime.aar'):
        if (plugin/name).exists():raise RuntimeError('Obsolete speech inference plugin remains: '+name)
    source=plugin/'RerunXRSpeech.androidlib/src/io/rerun/xr/assistant'
    for name in ('SpeechBridge.java','LocalSpeechService.java'):
        if not (source/name).is_file():raise RuntimeError('Capture bridge source is missing: '+name)
    profile=ROOT/'clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/OpenAIVoice.json'
    value=json.loads(profile.read_text())
    if value['engine']!='openai_tts' or value['sample_rate']!=24000:raise RuntimeError('Cloud voice profile is invalid')
    print('PASS: capture-only Android bridge and OpenAI voice profile; no local speech weights or JNI inference runtime.')
if __name__=='__main__':main()
