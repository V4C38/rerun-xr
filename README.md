<h1 align="center">Rerun XR</h1>

<p align="center">Explore robotics and spatial recordings around you.</p>

<p align="center">
  <img src="docs/images/rerun-xr-go2.png" alt="Hong Kong Go2 replay with live LiDAR, camera imagery, recorded entities and playback controls" width="800" />
</p>

Rerun XR brings [Rerun](https://rerun.io) recordings into mixed reality on PICO Space Pro. Place sensor images, 3D scenes, plots and documents around your room, then use your hands and eyes to explore them together on one timeline.

The development catalogue includes **Hong Kong Go2 navigation**, **nuScenes street sensors**, **HO-Cap hand–object interaction**, **UR5e Hanoi manipulation**, **OpenNeuro MRI**, and **MASt3R-SLAM reconstruction**. Replay examples offline, inspect recorded entities, or connect to a computer for other recordings and live data. Dataset terms apply; unresolved MASt3R redistribution rights currently block public distribution of the complete catalogue. See the [rights ledger](docs/SIX_RECORDINGS_RIGHTS.md).

### How it works

The headset displays the recording as a movable spatial workspace. A companion host reads Rerun data and streams it to the app; bundled examples run directly on the headset. Camera views, geometry and plots follow the recording’s timeline. Bundled loading authenticates data as it is needed, with smaller depth and prior-map display derivatives preserving the complete recording spans and original RGB streams. See [loading and measurements](docs/EXAMPLE_LOADING.md).

### Use it

1. Open the app and choose **Local replays** to try an included recording. **Show example content** controls whether the examples appear.
2. Look at a control and pinch, point with a hand or controller and pinch or click, or poke nearby controls with an index finger. Drag windows into place and use two hands to move, rotate and scale the scene.
3. Use the main or wrist timeline to play, pause, scrub and loop. **Recorded entities** lists the recording’s complete entity catalogue; contextual page buttons reach entries beyond the visible rows. Entries without a current presentation remain listed.
4. For computer-hosted data, start the companion host, choose **Connect to Rerun XR Desktop**, and scan its QR code, use its six-digit PIN, or enter its address. The host uses plain HTTP/WebSocket on the local network; see [connection setup](docs/CONNECTIVITY.md).

In **Settings**, the **Interaction** button cycles between **Both**, **Eye + pinch only**, and **Hand / controller only**; the choice persists across launches. In Both mode, eye gaze and each hand or controller can hover independently. A pinch or controller click goes to that source's laser target when it has one; otherwise, a pinch can select the eye-hovered target. A laser appears after 0.25 seconds over a panel or interactable. Open the main menu from the wrist button.

### Current examples

| nuScenes | HO-Cap |
| --- | --- |
| ![nuScenes street replay with sensor views and spatial data](docs/images/rerun-xr-nuscenes.png) | ![HO-Cap hand and object replay with camera views and recorded entities](docs/images/rerun-xr-hocap.png) |
| UR5e Hanoi | OpenNeuro MRI |
| ![UR5e manipulation replay with camera views and robot channels](docs/images/rerun-xr-ur5.png) | ![MRI replay with orthogonal slice views](docs/images/rerun-xr-mri.png) |
| MASt3R-SLAM | |
| ![MASt3R-SLAM reconstruction and recorded camera imagery](docs/images/rerun-xr-mast3r.png) | |

Real Unity runtime captures from the inspected November 16, 2026 build; physical-headset qualification is separate. [Screenshot provenance](docs/images/README.md) · [Qualified build and review evidence](docs/SIX_RECORDINGS_INTEGRATION.md).

[Documentation index](docs/README.md) · [Setup and development](docs/DEVELOPMENT.md) · [Architecture](docs/ARCHITECTURE.md) · [Host connection](docs/CONNECTIVITY.md)
