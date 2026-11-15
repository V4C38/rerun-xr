# Recording exploration by the AI sphere

The sphere discovers useful questions through `xr_recording_guide`. The local provider builds this guide from the checksum-verified companion for the active recording and returns the same source, replay, store and semantic bindings as its other evidence queries. References are resolved from that companion's canonical entity paths; no recording hashes or event times are guessed. Topics disappear when their source entities are absent.

| Recording | Useful evidence and visualization |
| --- | --- |
| Go2 | Compare the current LiDAR and prior map; inspect the robot pose and camera; plot recorded speed and investigate low-speed intervals using original source clocks. |
| UR5e | Plot gripper, joint and tool-center scalar signals; compare the side RGB-D and wrist images; inspect publisher episode metadata separately from observed motion. |
| nuScenes | Compare LiDAR layers with batched publisher boxes; plot original ego translations; inspect compensated radar returns alongside the front camera. |
| HO-Cap | Compare left/right published hand joints, object identities/poses and calibrated RGB-D views. |
| MRI | Inspect the real static T1 volume, source voxel dimensions and defacing; compare the existing 3D volume and orthogonal slice presentation. |
| MASt3R | Compare selected reconstructed keyframe clouds, estimated camera views and the existing source path representation using original frame indices. |

Each topic supplies an English/Mandarin question, actual entity references, executable inspection/query recipes, supported visualization requests and its interpretation limits. `xr_query_measurements` returns a registered artifact handle; the sphere passes that returned handle to `xr_show_plot`. Scalar statistics are suggested only when the retained original rows contain one floating-point value each. Vector/multi-return measurements remain inspectable without an invented reducer. The guide does not fabricate findings, geometric alignment, event timestamps, anatomical segmentation or physical causes.

The assistant must inspect the cited evidence before narrating, use `xr_narrate_focus` for a short explanation of each highlighted subject, and wait for actual presentation receipts before saying an item is shown. A rendered source line is not automatically a qualified trajectory artifact, a frame index is not a measured duration, publisher task outcomes are not independent visual verification, and structural MRI is not a diagnosis.

Focused verification runs every recommended source query and checks that suggested plots can be projected from the actual query artifacts:

```sh
scripts/dev run -- dotnet run --project clients/dotnet/RerunXRClient.Tests \
  --artifacts-path /Volumes/M2_EXT_1/Development/Builds/assistant-guide-dotnet \
  -- assistant-recording-guide clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/AssistantKnowledge
```

The ordinary managed unit suite also verifies that absent evidence cannot generate suggested topics and that model-supplied source overrides are rejected. Rerun the focused six-recording check after replacing a companion; preserve its final source bindings in qualification evidence.

Explicit native voice connection qualification is available through the Unity Editor
entry point `RerunXR.Spikes.Editor.NativeVoiceVerification.Run`. Set
`RERUN_XR_NATIVE_VOICE_REPORT` to the output JSON path and optionally
`RERUN_XR_PRIVATE_OPENAI_KEY_FILE` to the approved private credential file; the
default is `~/.config/rerun-xr/pico-assistant/openai-api-key`. Run in batch mode
without `-quit`, allowing its bounded Editor update pump to exit with status 0/1.
It prepares final localization assets, checks endpoint admission, cancellation,
upload limits and HTTP status propagation, then sends a fresh generated public
spoken fixture through production TTS, transcription, Responses and TTS using
Unity native HTTPS. It deliberately starts the chain from a worker thread and
never uses authored speech or disk cache. The report contains bounded diagnostics
and PCM evidence, never credentials or recognized text. This is an explicit live
network check, separate from offline tests; it does not qualify a headset
microphone, Android network environment or physical playback.
