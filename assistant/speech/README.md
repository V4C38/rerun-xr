# Local English and Mandarin speech pack

Prepare the real Android runtime and the separately delivered voice pack:

```sh
python3 scripts/prepare-local-speech.py --models
```

The default shared pack is `/Volumes/M2_EXT_1/Development/Caches/speech/packs/en-zh-v3-male-g2p`.
Start the assistant broker with `--speech-pack` pointing to that directory. The paired host delivers only manifest-inventoried files over the existing authenticated TLS connection; the headset validates every file before publishing its private installation. It then uses the pack offline. Model weights are delivered separately to keep the APK compact; this profile contains about 334 MiB of weights, pronunciation data and verification fixtures before compression.

The source-controlled manifest and `Resources/RerunXR/SpeechPack.json` pin one exact pack identity. Do not edit either independently. The preparer verifies lengths and SHA256 hashes, and preserves the upstream license/readme files. The project pronunciation dictionary remains packaged for lexicon-based frontend paths. English uses the verified local American English G2P frontend; unsupported Chinese pronunciations fail explicitly instead of silently disappearing.

Sources:

- Android inference runtime: [sherpa-onnx 1.13.8](https://github.com/k2-fsa/sherpa-onnx/releases/tag/v1.13.8), with Apache 2.0 sherpa code, GPLv3-or-later eSpeak NG and MIT piper-phonemize; see the retained source and license notices.
- Bilingual streaming ASR: [official model repository](https://huggingface.co/csukuangfj/sherpa-onnx-streaming-zipformer-bilingual-zh-en-2023-02-20/tree/98590b7ed6443e77b714204da2757d75e1a642f4), Apache 2.0 metadata, immutable revision.
- English/Mandarin TTS: [official Kokoro v1.0 int8 model repository](https://huggingface.co/csukuangfj/kokoro-int8-multi-lang-v1_0/tree/57adb37fc0e8d4bd430cfc1b8f8c2294945b9af2), Apache 2.0; [official speaker mapping](https://k2-fsa.github.io/sherpa/onnx/tts/all/Chinese-English/kokoro-multi-lang-v1_0.html).

The current profile uses the supported male voices `am_michael` (English, speaker 16) and `zm_yunxi` (Mandarin, speaker 50) at natural speed 1.0. The bundled authored clips use the same English model and voice, with no pitch shifting. The immutable prior `en-zh-v1` pack remains available for rollback and is not overwritten by preparation.

English uses the explicit `en-us` eSpeak NG phonemizer, which supports previously unseen words and supplies phonemes to the unchanged Michael neural voice. Chinese remains lexicon-driven. In this upstream1.13.8 frontend, a nonempty English voice selects full English G2P rather than the English lexicon branch; the project dictionary is not claimed to override that path. The pinned 1.13.8 runtime includes eSpeak GPL components; the pack and APK include full license texts and corresponding-source references in `licenses/SpeechRuntimeNotice.txt` / `Resources/RerunXR/SpeechRuntimeNotice.txt`. Version 2.0.1 removed eSpeak and silently skipped unknown words, so this profile deliberately uses 1.13.8. The pack includes only the 14 English data files verified by the real host fallback test and omits unused Jieba data. Narrator speech stops before microphone capture; recording audio is muted during listening and ducked during actual speech playback without changing the user's volume/mute preference. No cloud STT or TTS fallback exists.

Host software qualification:

```sh
uv venv --python 3.12 /Volumes/M2_EXT_1/Development/Caches/python/local-speech-g2p-verification
uv pip install --python /Volumes/M2_EXT_1/Development/Caches/python/local-speech-g2p-verification/bin/python sherpa-onnx==1.13.8 soundfile numpy
/Volumes/M2_EXT_1/Development/Caches/python/local-speech-g2p-verification/bin/python scripts/verify-local-speech.py
```

This runs actual models on host CPU. Android Java compilation and JVM reflection checks validate API shapes but do not establish Android JNI execution, PICO microphone/audio routing, latency, recognition accuracy or long-session stability. Those need physical-headset qualification. Word-time reference refinement uses the actual microphone frame clock when available; otherwise it retains the activation-locked referent. A model or numerical audio failure remains visible in captions.
