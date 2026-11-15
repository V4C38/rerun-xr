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
