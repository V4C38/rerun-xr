# Rerun XR for PICO Space Pro

## Creative brief

Open on the action that is unique to the product. A pair of tracked hands pinches and spreads a compact LiDAR scan until the room opens up. Match the center of the scan to the working area in each succeeding shot. Change viewpoint and visual texture at each cut, then return to the wider room the viewer just learned to manipulate. Compose from the app's own geometry, with room for the hands and strong edge contrast. Keep the pacing legible without narration or captions.

The [ShapesXR listing on PICO](https://store-global.picoxr.com/global/detail/1/7254554404550934533) and [its scale gesture example](https://learn.shapesxr.com/basics/movement-locomotion) establish a useful spatial-tool comparison. [Gravity Sketch](https://www.youtube.com/watch?v=vY4TMUurUDE) and [Vermillion](https://www.youtube.com/watch?v=LniHnza8WZY) put the contents of the workspace at the center of the pitch. [Apple's visionOS preview guidance](https://developer.apple.com/app-store/app-previews/) recommends early manipulation, and [Steam's trailer guidance](https://partner.steamgames.com/doc/store/trailer?language=english) prioritizes actual use and a representative cover. Here the gesture is the hook, and meaningful data is the payoff.

## Storyboard

| Time | Picture | Sound and cut |
|---|---|---|
| 00.0–05.0 | From a stable first-person viewpoint, cyan fingertips close around an office scan. Both hands spread and visibly scale the scene. Hold briefly after release. | A soft pulse on contact and an upward sweep tied to the expansion. |
| 05.0–09.0 | Oblique view of the same recorded office. Robot trajectory and the point-cloud structure are clear at the cut. | First downbeat reveals the room; minimal camera drift. |
| 09.0–12.0 | Look into the robot-arm work cell as the arm moves through the registered depth data. | Hard cut on the beat. |
| 12.0–15.0 | Match the tabletop position to the recorded hands manipulating an object. | Keep the cut rhythm and let the replay supply movement. |
| 15.0–18.0 | Orbit slightly as the MRI cut plane moves through the volume. | A quieter tone lets the new shape register. |
| 18.0–22.0 | Wider return to the office. The trajectory connects the geometry into a coherent space. | Resolve back into the opening motif. |
| 22.0–24.5 | Freshly rendered office view behind a high-contrast Rerun XR wordmark. | Short musical resolve. |

## Production

Generate seven new 30 fps clips with the Unity Editor entry point `RerunXR.Spikes.Editor.StoreReelCapture.Run`. Set `RERUN_XR_STORE_CAPTURE` to an empty output directory and use the Android project target with the integrated local examples present. The first shot injects scripted hand joints into the app hand renderer and drives the production two-hand workspace transform. It records the observed scale change. The capture uses the actual Unity scene and bundled recording playback.

Assemble the seven takes with `scripts/render-store-reel.py CAPTURE_DIR OUTPUT_DIR` using Python with NumPy and Pillow, and FFmpeg. The edit creates a new instrumental bed and a cover from the newly rendered footage. [PICO's asset guidelines](https://developer.picoxr.com/document/distribute/app-information-review/) list 1080p or 1440p MP4 under 100 MB. [PICO's CLI reference](https://developer.picoxr.com/document/pico-cli/command-reference/) specifies a 2560 × 1440 video cover no larger than 5 MB.

For listing attribution, credit the Dimensional Inc. Go2 Hong Kong office recording (Apache-2.0, contributor leshy), the Texas A&M University UR5e Hanoi RGB-D recording (CC BY 4.0, publisher ChangChrisLiu), HO-Cap by Jikai Wang, Qifan Zhang, Yu-Wei Chao, Bowen Wen, Xiaohu Guo and Yu Xiang (CC BY 4.0), and OpenNeuro ds000114 by Gorgolewski et al. (CC0). The trailer excerpts and reframes the spatial visualizations. Source links and notices are in [THIRD_PARTY_NOTICES.md](../THIRD_PARTY_NOTICES.md).
