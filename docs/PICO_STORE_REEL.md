# Rerun XR for PICO Space Pro

The 23.4-second reel opens inside a LiDAR recording, moves through hand gestures and a native robot intro, then returns to the main menu. Use slow rose, blue, and amber bokeh throughout, with horizontal and vertical drift matched at the cuts.

Lead with motion and compose for phone-size viewing with the sound off. ShapesXR and Gravity Sketch show how a physical gesture can explain a spatial tool. X recommends motion early and visuals that remain legible on mobile. Steam's store guidance favors footage that shows actual use. [ShapesXR movement and scale](https://learn.shapesxr.com/basics/movement-locomotion) · [Gravity Sketch](https://www.youtube.com/watch?v=ywz2d0Fn6MI) · [X creative guidance](https://business.x.com/en/advertising/creative-best-practices) · [Steam trailer guidance](https://partner.steamgames.com/doc/store/trailer?language=english)

## Shooting plan

| Take | Frames | Picture and action |
|---|---:|---|
| 01 | 0–103 | Open close to the recording vehicle’s measured LiDAR pose and pull the camera back. Reveal the source-bound Autonomous vehicle label and introduce eight measured object bounds one by one. Interpolate the tracked sensor origin at 30 fps during the pullback, preserving the measured LiDAR scan cadence. |
| 02 | 104–203 | Enter the later Go2 replay in a wider composition from farther back. The hands pull the data left and toward the viewer while enlarging it slightly. Hold the playing replay briefly after release. |
| 03 | 204–253 | Pan across the authored UR5e intro as its larger white heading types in with soft edges, under “Bringing Physical AI to life,” with the lowered model, and its native labels. Hide the AI sphere throughout capture. |
| 04 | 254–338 | Transition into the descending recorded arm. Hide the README and use the tighter replay lens to frame the higher, larger data circle with the native workbench and wrist panels visible as the circle and workcell grow together. |
| 07 | 339–451 | Scrub the MRI through a wider 54° lens, with one upright live axial panel on the right facing the circle center. Reveal the traced cerebral surface after the scrub has moved through its first slices, then keep it visible. |
| 05 | 452–553 | Enlarge the HO-Cap circle and data by the same factor, then hold briefly before the cut. Cut from the gesture to the main menu. |
| 08 | 554–626 | Show the full main menu and advance its carousel once to the right. Then show the native collapse with a soft opacity fade. |
| 09 | 627–701 | Fade in the native particle wordmark after the menu disappears. |

Show short callouts for vehicle tracking, spatial transforms, synchronized camera views, and workspace resizing.

Use the opening 23.4 seconds of “Singularity (calm)” by Vitalezzz, released under CC0 1.0. The edit trims, fades and normalizes the track. [Creator’s track and license](https://opengameart.org/content/singularity-0) · [CC0 1.0](https://creativecommons.org/publicdomain/zero/1.0/)

## Capture and delivery

Generate eight takes at 2160 × 1440 and 30 fps with the Unity Editor entry point `RerunXR.Spikes.Editor.StoreReelCapture.Run`. Set `RERUN_XR_STORE_CAPTURE` to an empty output directory. For segmented capture, set `RERUN_XR_STORE_FIRST_SHOT` and `RERUN_XR_STORE_LAST_SHOT` to the inclusive, one-based range. Capture shots 03 and 04 together to preserve the camera and replay across the scale exchange. Use the Android project target with the integrated local examples present. Record advances in the presented cursor across each visible time-based replay. Verify that the hands use the app renderer, the two-hand pinch increases Go2 data scale and translates it, the slice changes visible anatomy, and the main menu carousel advances once to the right. Set `RERUN_XR_STORE_STREET_PACKAGE` to the prepared PandaSet sequence 001 replay folder. `scripts/prepare-store-street.py` creates the cropped and height-colored LiDAR RRD with an optional measured reference layer and records its source, hash and original terms. The optional vehicle-track-only mode generates the native label sidecar from the source cuboids. Export it with the native replay preparation tool and retain its deep verification receipt alongside the capture. The Unity editor can open the diagnostic package for this reel. Set `RERUN_XR_STORE_MRI_REGION` to the MRI annotation sidecar. The Cerebrum surface is an approximate region traced across ten axial sections of the original T1 volume. Its shallow relief and shading use sampled intensities from that scan.

Download the [source MP3](https://opengameart.org/sites/default/files/singularity_calm.mp3) and assemble with `python3 scripts/render-store-reel.py CAPTURE_DIR OUTPUT_DIR --music singularity_calm.mp3` using Python 3.11 or later, Pillow and FFmpeg. The assembler checks the input frame counts and scaling proof, then produces the 702-frame MP4 and a cover from the Go2 gesture. Inspect the encoded video at full resolution and phone-feed size, including the opening and all three gestures on mute. Identify Unity runtime capture with scripted tracked poses in review metadata. [PICO app review guidelines](https://developer.picoxr.com/document/distribute/app-information-review/) · [PICO CLI cover requirements](https://developer.picoxr.com/document/pico-cli/command-reference/)

Credit the Dimensional Inc. Go2 Hong Kong office recording (Apache-2.0, contributor leshy), the Texas A&M University UR5e Hanoi RGB-D recording (CC BY 4.0, publisher ChangChrisLiu), HO-Cap by Jikai Wang, Qifan Zhang, Yu-Wei Chao, Bowen Wen, Xiaohu Guo and Yu Xiang (CC BY 4.0), OpenNeuro ds000114 by Gorgolewski et al. (CC0), PandaSet sequence 001 by Scale AI and Hesai (CC BY 4.0 with dataset terms). The trailer excerpts and reframes spatial visualizations. [Third-party notices](../THIRD_PARTY_NOTICES.md)

The editor capture uses the MakeHuman anatomical hand, retargeted to the scripted XR joints. [CC0 model source](https://www.innerscene.com/tools/library/3d-parts/posable-anatomical-right-hand-f6098b4f)
