# Rerun XR for PICO Space Pro

The 25-second reel moves from labeled instruments to their recordings, then shows increasingly precise interactions with the data. The viewer shrinks a whole room, opens a view, and changes a single section before reaching the local replay library.

Lead with motion and compose for phone-size viewing with the sound off. ShapesXR and Gravity Sketch show how a physical gesture can explain a spatial tool. X recommends motion early and visuals that remain legible on mobile. Steam's store guidance favors footage that shows actual use. [ShapesXR movement and scale](https://learn.shapesxr.com/basics/movement-locomotion) · [Gravity Sketch](https://www.youtube.com/watch?v=ywz2d0Fn6MI) · [X creative guidance](https://business.x.com/en/advertising/creative-best-practices) · [Steam trailer guidance](https://partner.steamgames.com/doc/store/trailer?language=english)

## Shooting plan

| Take | Frames | Picture and action |
|---|---:|---|
| 01 | 0–98 | Three-quarter view of the vehicle mid-turn, nose to the right, wheels on the lower third. Native labels are visible from the start. At frame 10 the model begins its native scale exchange with the already-playing street. Hold camera and center through the transition. At full size the street spans about two-thirds of the frame, with its near rim visible and the street workspace at 50% of its initial scale. |
| 02 | 99–194 | Cut to a closer Go2 circle. The robot travels above center while both hands enter from below. Hold the camera as the user pinches and shrinks the room by at least 28%. A stationary panel edge gives a scale reference. Keep playing through release. |
| 03 | 195–236 | Match the right fingertip to the UR5e wrist on the right third. Keep space between model links and behind native labels. Turn about 15 degrees under the UR5e title. |
| 04 | 237–308 | Match the model wrist to a tight side view of the workcell. Enter mid-reach and keep the destination visible at the lower third. |
| 05 | 309–395 | Frame the recorded hands and their object on the left and the viewer's outlined hand on the lower right. Put the real panel control at the right third. Hold for aim, hover, pinch, and the first panel response. |
| 06 | 396–437 | Use a fresh oblique angle on the same tabletop action. Keep the object left and match the panel entrance across the cut. Let the panel settle before cutting. |
| 07 | 438–566 | Fill the left half with the MRI cut face. Set two panels behind it. One tracked hand catches and drags the lower-right slider. Keep the thumb, slider and changing anatomy visible together in a locked shot. |
| 08 | 567–656 | Show the main menu opening. The approaching hand leaves All replays readable. Hold through hover, pinch, release and the opening of Local replays. |
| 09 | 657–749 | Full-screen particle logo captured from the app’s intro. Fade in the centered “makes physical AI data come to life.” below the wordmark after the particles have started to resolve. Hold the line through the last frame. |

Use the opening 25 seconds of “Singularity (calm)” by Vitalezzz, released under CC0 1.0. The edit trims, fades and normalizes the track. [Creator’s track and license](https://opengameart.org/content/singularity-0) · [CC0 1.0](https://creativecommons.org/publicdomain/zero/1.0/)

## Capture and delivery

Generate all nine takes at 2560 × 1440 and 30 fps with the Unity Editor entry point `RerunXR.Spikes.Editor.StoreReelCapture.Run`. Set `RERUN_XR_STORE_CAPTURE` to an empty output directory. Use the Android project target with the integrated local examples present. Record advances in the presented cursor across each visible time-based replay. Verify that the hands use the app renderer, the two-hand pinch reduces workspace scale, the slice changes visible anatomy, and the main menu carousel advances by one page. Set `RERUN_XR_STORE_STREET_PACKAGE` to the prepared PandaSet sequence 001 replay folder. `scripts/prepare-store-street.py` creates the cropped and height-colored LiDAR RRD with an optional measured reference layer and records its source, hash and original terms. Export it with the native replay preparation tool and retain its deep verification receipt alongside the capture. The Unity editor can open the diagnostic package for this reel.

Download the [source MP3](https://opengameart.org/sites/default/files/singularity_calm.mp3) and assemble with `python3 scripts/render-store-reel.py CAPTURE_DIR OUTPUT_DIR --music singularity_calm.mp3` using Python 3.11 or later, Pillow and FFmpeg. The assembler checks the input frame counts and scaling proof, then produces the 750-frame MP4 and a cover from the Go2 gesture. Inspect the encoded video at full resolution and phone-feed size, including the opening and all three gestures on mute. Identify Unity runtime capture with scripted tracked poses in review metadata. [PICO app review guidelines](https://developer.picoxr.com/document/distribute/app-information-review/) · [PICO CLI cover requirements](https://developer.picoxr.com/document/pico-cli/command-reference/)

Credit the Dimensional Inc. Go2 Hong Kong office recording (Apache-2.0, contributor leshy), the Texas A&M University UR5e Hanoi RGB-D recording (CC BY 4.0, publisher ChangChrisLiu), HO-Cap by Jikai Wang, Qifan Zhang, Yu-Wei Chao, Bowen Wen, Xiaohu Guo and Yu Xiang (CC BY 4.0), OpenNeuro ds000114 by Gorgolewski et al. (CC0), PandaSet sequence 001 by Scale AI and Hesai (CC BY 4.0 with dataset terms), and Tesla 2018 Model 3 by Ameer Studio (CC BY 4.0). The model is an illustrative platform. The trailer excerpts and reframes spatial visualizations. [Third-party notices](../THIRD_PARTY_NOTICES.md)
