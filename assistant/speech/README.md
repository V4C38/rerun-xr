# Local English and Mandarin speech pack

Prepare the real Android runtime and the separately delivered voice pack:

```sh
python3 scripts/prepare-local-speech.py --models
```

The default shared pack is `/Volumes/M2_EXT_1/Development/Caches/speech/packs/en-zh-v1`.
Start the assistant broker with `--speech-pack` pointing to that directory. The paired host delivers only manifest-inventoried files over the existing authenticated TLS connection; the headset validates every file before publishing its private installation. It then uses the pack offline. Model weights are excluded from the APK: they add about 293 MiB compressed and would exceed the 500 MiB APK limit.

The source-controlled manifest and `Resources/RerunXR/SpeechPack.json` pin one exact pack identity. Do not edit either independently. The preparer verifies lengths and SHA256 hashes, and preserves the upstream license/readme files. Pronunciation additions live in `lexicon-project.txt`; unknown words fail explicitly instead of silently disappearing from speech.

Sources:

- Android inference runtime: [sherpa-onnx 2.0.1](https://github.com/k2-fsa/sherpa-onnx/releases/tag/v2.0.1), Apache 2.0.
- Bilingual streaming ASR: [official model repository](https://huggingface.co/csukuangfj/sherpa-onnx-streaming-zipformer-bilingual-zh-en-2023-02-20/tree/98590b7ed6443e77b714204da2757d75e1a642f4), Apache 2.0 metadata, immutable revision.
- English/Mandarin TTS: [official Kokoro v1.1-zh int8 model repository](https://huggingface.co/csukuangfj/kokoro-int8-multi-lang-v1_1/tree/1355334be009ccce397060ee639a874137a128fa), Apache 2.0; [official speaker mapping](https://k2-fsa.github.io/sherpa/onnx/tts/all/Chinese-English/kokoro-multi-lang-v1_1.html).

This runtime uses the supplied phoneme lexicons. The pack omits unused eSpeak and Jieba assets from the larger upstream archive. Narrator speech stops before microphone capture; recording audio is muted during listening and ducked during actual speech playback without changing the user's volume/mute preference. No cloud STT or TTS fallback exists.

Host software qualification:

```sh
uv venv --python 3.12 /Volumes/M2_EXT_1/Development/Caches/python/local-speech-verification
uv pip install --python /Volumes/M2_EXT_1/Development/Caches/python/local-speech-verification/bin/python sherpa-onnx==2.0.1 soundfile numpy
/Volumes/M2_EXT_1/Development/Caches/python/local-speech-verification/bin/python scripts/verify-local-speech.py
```

This runs actual models on host CPU. Android Java compilation and JVM reflection checks validate API shapes but do not establish Android JNI execution, PICO microphone/audio routing, latency, recognition accuracy or long-session stability. Those need physical-headset qualification. Word-time reference refinement uses the actual microphone frame clock when available; otherwise it retains the activation-locked referent. A model or numerical audio failure remains visible in captions.
