# Rerun XR for PICO Space Pro

The 21-second reel moves from labeled instruments to their recordings, then shows increasingly precise interactions with the data. The viewer shrinks a whole room, opens a view, and changes a single section before the main menu advances through the examples and the particle wordmark closes the reel. Use the brighter gray gradient throughout.

Lead with motion and compose for phone-size viewing with the sound off. ShapesXR and Gravity Sketch show how a physical gesture can explain a spatial tool. X recommends motion early and visuals that remain legible on mobile. Steam's store guidance favors footage that shows actual use. [ShapesXR movement and scale](https://learn.shapesxr.com/basics/movement-locomotion) · [Gravity Sketch](https://www.youtube.com/watch?v=ywz2d0Fn6MI) · [X creative guidance](https://business.x.com/en/advertising/creative-best-practices) · [Steam trailer guidance](https://partner.steamgames.com/doc/store/trailer?language=english)

## Shooting plan

| Take | Frames | Picture and action |
|---|---:|---|
| 01 | 0–111 | Open on the labeled vehicle from a three-quarter angle. At frame 21 the model starts shrinking and the already-playing street enters at the same center. Reveal the street at 98% of its fitted scale, with its near rim visible. |
| 02 | 112–190 | Cut to an oblique view of the Go2 circle with its gray reference map visible. The two hands are already pinching as the room shrinks. Use a small push toward the reference map after the fast shrink and vary the timing and motion of the hands through release. |
| 03 | 191–220 | Frame the labeled UR5e portrait with space between the links. Play the workcell recording behind the portrait as the arm turns. |
| 04 | 221–285 | Start with the portrait camera for the UR5e scale exchange, then arc around the workcell. The model shrinks as the playing workcell appears. |
| 05 | 286–354 | Frame the HO-Cap table and its surrounding panels together. Show both hands pinch and widen the tabletop recording while the surrounding panels stay visible. |
| 06 | 355–390 | Cut to a wider oblique view of the same tabletop action. Keep the enlarged object and all surrounding panels in frame. |
| 07 | 391–503 | Center the enlarged MRI head, with an axial scrub control directly underneath and panels flanking it. Track one continuous drag through the axial slices and hold the final cut face in view. |
| 08 | 504–546 | Frame the example cards and flip through all five native carousel positions in 1.43 seconds. |
| 09 | 547–629 | Close on the full-screen particle wordmark captured from the app’s intro. |

Use the opening 21 seconds of “Singularity (calm)” by Vitalezzz, released under CC0 1.0. The edit trims, fades and normalizes the track. [Creator’s track and license](https://opengameart.org/content/singularity-0) · [CC0 1.0](https://creativecommons.org/publicdomain/zero/1.0/)

## Capture and delivery

Generate all nine takes at 2560 × 1440 and 30 fps with the Unity Editor entry point `RerunXR.Spikes.Editor.StoreReelCapture.Run`. Set `RERUN_XR_STORE_CAPTURE` to an empty output directory. For segmented capture, set `RERUN_XR_STORE_FIRST_SHOT` and `RERUN_XR_STORE_LAST_SHOT` to the inclusive, one-based range. Capture shots 03 and 04 together to preserve the camera and replay across the scale exchange. Use the Android project target with the integrated local examples present. Record advances in the presented cursor across each visible time-based replay. Verify that the hands use the app renderer, the two-hand pinch reduces workspace scale, the slice changes visible anatomy, and the main menu cycles rapidly through the example cards. Set `RERUN_XR_STORE_STREET_PACKAGE` to the prepared PandaSet sequence 001 replay folder. `scripts/prepare-store-street.py` creates the cropped and height-colored LiDAR RRD with an optional measured reference layer and records its source, hash and original terms. Export it with the native replay preparation tool and retain its deep verification receipt alongside the capture. The Unity editor can open the diagnostic package for this reel.

Download the [source MP3](https://opengameart.org/sites/default/files/singularity_calm.mp3) and assemble with `python3 scripts/render-store-reel.py CAPTURE_DIR OUTPUT_DIR --music singularity_calm.mp3` using Python 3.11 or later, Pillow and FFmpeg. The assembler checks the input frame counts and scaling proof, then produces the 630-frame MP4 and a cover from the Go2 gesture. Inspect the encoded video at full resolution and phone-feed size, including the opening and all three gestures on mute. Identify Unity runtime capture with scripted tracked poses in review metadata. [PICO app review guidelines](https://developer.picoxr.com/document/distribute/app-information-review/) · [PICO CLI cover requirements](https://developer.picoxr.com/document/pico-cli/command-reference/)

Credit the Dimensional Inc. Go2 Hong Kong office recording (Apache-2.0, contributor leshy), the Texas A&M University UR5e Hanoi RGB-D recording (CC BY 4.0, publisher ChangChrisLiu), HO-Cap by Jikai Wang, Qifan Zhang, Yu-Wei Chao, Bowen Wen, Xiaohu Guo and Yu Xiang (CC BY 4.0), OpenNeuro ds000114 by Gorgolewski et al. (CC0), PandaSet sequence 001 by Scale AI and Hesai (CC BY 4.0 with dataset terms), and Tesla 2018 Model 3 by Ameer Studio (CC BY 4.0). The model is an illustrative platform. The trailer excerpts and reframes spatial visualizations. [Third-party notices](../THIRD_PARTY_NOTICES.md)

The editor capture uses the MakeHuman anatomical hand, retargeted to the scripted XR joints. [CC0 model source](https://www.innerscene.com/tools/library/3d-parts/posable-anatomical-right-hand-f6098b4f)
