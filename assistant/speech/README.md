# Speech runtime

Live transcription and synthesis use OpenAI directly from the standalone headset.
Android's private speech service only captures 16 kHz microphone audio, detects
speech and ends capture after 2.5 seconds of trailing silence or a second click.
It releases the microphone before the managed client uploads the WAV. Empty
captures never reach the provider. The current transcription response has no
word timestamps; reference resolution retains the activation gaze/point lock.

The selected voice is **Alloy Round 2**: `gpt-4o-mini-tts`, `alloy`, speed 1.0,
using the settings of the approved audition `English-20261111-Round2-Alloy.wav`.
The v2 profile binds its SHA-256 and retains the original file; the reference is
provenance, not an audio prompt to the speech API. Authored/live requests use
identical delivery settings. API synthesis can still vary between requests. The canonical
`Resources/RerunXR/OpenAIVoice.json` contains these delivery instructions:

> Read the text naturally in English. Rerun XR is pronounced ree-run ex ar; Go2 is pronounced go two.

English and Mandarin clips and live replies use this same model, voice, speed and
instruction string. The language comes from the spoken text; no additional delivery
instruction is appended.
Live synthesis streams 24 kHz PCM through the same single playback owner as cached
narration. Cancellation rejects late data. No local model weights, ONNX runtime,
voice provisioning or paired computer is required.

## Authored narration

All 72 authored clips (36 per language) are bundled PCM assets, generated with the live profile.
Their original displayed text, profile, exact synthesis request and PCM hashes are verified.
The v2 inventory was regenerated as one batch after the two-hand scale and enable-map
lesson changes; each clip records its generation time without credentials:

```sh
python3 scripts/prepare-authored-narration.py --verify
python3 scripts/prepare-authored-narration.py --generate /external/staging
python3 scripts/prepare-authored-narration.py --import-staged /external/staging
```

Generation reads the private external credential file; it never writes credentials
to audio metadata. Authored lines play offline. Live answers require internet.
The small historical local-model manifests/licenses remain as provenance and
compatibility fixtures; they are not the current playback backend.

## Private review builds

The user-authorized private test APK receives the external credential only during
packaging. The transient Unity resource is removed afterward, including recovery
of interrupted packaging. Never commit the key or APK. Use
`scripts/verify-private-review-key.py` to check source exclusion and the intended
private APK presence without printing the value or a credential hash.

## Verification

Cloud speech checks cover bounded PCM streaming, cancellation, deadlines, sanitized
errors, empty capture and the exact 2.5-second endpoint. Authored checks consume real
Unity DSP PCM; walkthrough verification independently transcribes the saved audio
and encoded mixed track. These are software checks, not physical-headset evidence.
Keep host output muted during every capture/check; muting output preserves recorded
DSP samples. Headset microphone routing and conversational latency require a device.
