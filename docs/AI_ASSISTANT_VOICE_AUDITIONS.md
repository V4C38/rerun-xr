# Selected assistant voice

The user selected **OpenAI Cedar Lower** on 2026-11-09, replacing earlier local
voice auditions. The retained listening sample is
`/Volumes/M2_EXT_1/Development/Review Data/voice/OpenAI-Cedar-Lower.wav`.
Rejected samples and temporary generation helpers have been removed.

Authored narration and live replies share `OpenAIVoice.json`: `gpt-4o-mini-tts`,
`cedar`, speed 1.0, with instructions for a natural lower register, soft deep
male delivery and warm resonance. This is an instruction profile of Cedar,
not a separate model or pitch-shifted recording. All 36 authored lines were
regenerated with those settings; original text and audio hashes are checked.

Live speech uses OpenAI transcription and synthesis. Android captures audio
locally and stops after 2.5 seconds of trailing silence or another sphere click.
No local speech model weights or inference runtime are packaged. Authored lines
remain cached for offline playback. Network access is required for live answers.

Generation is reproducible using `scripts/prepare-authored-narration.py` and the
private external credential file; credentials are never part of the catalogue.
See [implementation](AI_ASSISTANT_IMPLEMENTATION.md) for app capabilities and
[qualification](AI_ASSISTANT_QUALIFICATION.md) for software/device boundaries.
