# Current voice review

The requested voice is calm, soft and female. Voice selection is still in review;
no new production model/profile has been selected. The branch's interim Onyx
assets must not be described as an accepted final voice.

All listening files are directly under
`/Volumes/M2_EXT_1/Development/Review Data/voice/`; supporting results are in
`metadata/`. Videos stay at the review root. Actual audition inference and raw
independent transcripts are preserved under
`Builds/ai-assistant/new-tts-auditions/`. No emulator was used.

## Listening findings and user feedback

- Supertonic3 F3 was preferred to F1, but its sound quality was not accepted.
- Kitten80M Bella/Luna were considered substantially better, but too high-pitched
  and annoying. Kitten has four fixed female presets; Rosie and Kiki complete
  that set. Their actual preview and gentle readings recover every requested
  word in independent English Whisper. The remaining presets did not provide
  a clearly lower natural pitch than Luna in the measured sample.
- Current targeted comparisons are `Kokoro-Nicole-soft-comparison.wav` and
  `Kokoro-Emma-soft-comparison.wav`. Each contains identical tutorial and gentle
  wording, natural speed and no pitch manipulation. Both recover all sentences;
  only the Rerun brand spelling differs. Nicole is a breathier/slower candidate;
  Emma uses the actual British phonemizer selector `en`, not rejected `en-gb`
  and not an American fallback. Listening preference is pending.
- Pitch/cadence estimates are descriptive, not quality or softness scores;
  Nicole's breathy speech gives fewer voiced frames. User listening takes
  precedence over ASR and numerical measures.

## Larger-model feasibility

Actual Chatterbox Turbo ONNX q8 synthesis with a permitted Alba MacKenna reference
recovers the preview and difficult terms. On this Mac M2 CPU (two threads), about
nine seconds of output took about89 seconds and peak process RSS was about1.08GiB.
That is a quality audition, not a demonstrated conversational PICO backend. The
reference is CC-BY4.0 with attribution retained; the model is MIT. The weaker
CaroDavy term result is preserved separately rather than promoted.

Qwen3-TTS0.6B has real Android implementations and published phone measurements,
but these are not PICO benchmarks. Native English female narration favors Base
with a permitted reference; its stock female voices are not native English.
The official0.6B capability table does not promise instruction control. Current
llama.cpp/libmtmd supports Qwen and Chatterbox with matching GGUF/mmproj data,
but its audio API is experimental and not a drop-in Java TTS integration.
KittenTTS2 is a distinct1.7B model, not the80M engine; its desktop decoder/runtime
and community model license require separate assessment.

Primary references:

- [Kitten80M model](https://huggingface.co/KittenML/kitten-tts-mini-0.8)
- [Kokoro voice catalogue](https://huggingface.co/hexgrad/Kokoro-82M/blob/main/VOICES.md)
- [Supertonic3](https://huggingface.co/Supertone/supertonic-3)
- [Official Chatterbox ONNX](https://huggingface.co/ResembleAI/chatterbox-turbo-ONNX)
- [Official Qwen capabilities](https://github.com/QwenLM/Qwen3-TTS)
- [Measured LiteRT Qwen model](https://huggingface.co/litert-community/Qwen3-TTS-12Hz-0.6B-Base)
- [Current llama.cpp TTS](https://github.com/ggml-org/llama.cpp/blob/master/tools/tts/README.md)

## Integration gate

After voice selection: publish a new immutable profile, match authored and dynamic
voices (including female Mandarin), regenerate and verify all33 clips, qualify
actual native API/host inference and Unity DSP, refresh the complete tutorial
recording, and finish Android packaging. Preserve rollback models and known-good
builds. The previous APK attempt was deliberately stopped for the user's newer
changes; its snapshot was restored. Physical-headset latency, memory/audio and
live OpenAI checks remain separate. No physical device was attached when checked.
