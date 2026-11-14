<h1 align="center">Rerun XR</h1>

<p align="center">Explore robotics and spatial recordings around you.</p>

<p align="center">
  <img src="docs/images/rerun-xr-go2.jpg" alt="Rerun XR showing a Unitree Go2 recording with spatial data, camera images and moving plots" width="800" />
</p>

Rerun XR brings [Rerun](https://rerun.io) recordings into mixed reality on PICO Space Pro. Place sensor images, 3D scenes, plots and documents around your room, then use your hands and eyes to explore them together on one timeline.

The included examples cover a **Unitree Go2 using DimOS for apartment navigation**, an **ARKit room scan**, an animated **URDF robot**, and an **MRI volume**. Replay them offline, inspect recorded entities, or connect to a computer for other recordings and live data.

### How it works

The headset displays the recording as a movable spatial workspace. A companion host reads Rerun data and streams it to the app; bundled examples run directly on the headset without a host. Camera views, geometry and plots follow the recording’s timeline.

### Use it

1. Open the app and choose **Local replays** to try an included recording. **Show example content** controls whether the examples appear.
2. Look at a control and pinch to select, or touch nearby controls. Drag windows into place and use two hands to move, rotate and scale the scene.
3. Use the main or wrist timeline to play, pause, scrub and loop. **Recorded entities** controls window and source visibility.
4. For computer-hosted data, start the companion host, choose **Connect to Rerun Desktop**, and scan its QR code or enter its address and PIN. Approve the matching connection code on the computer.

<p align="center">
  <img src="docs/images/rerun-xr-arkit.jpg" alt="ARKit room reconstruction with colour image, depth view and camera-position plot" width="390" />
  <img src="docs/images/rerun-xr-mri.jpg" alt="MRI volume and interactive slice controls in Rerun XR" width="390" />
</p>

<p align="center"><sub>Unity runtime captures.</sub></p>

[Setup and development](docs/DEVELOPMENT.md) · [Architecture](docs/ARCHITECTURE.md) · [Host connection](docs/CONNECTIVITY.md)

The `go2-demo-video` branch also includes a [live Go2 showcase](docs/go2-demo/README.md)
that attaches to the normal dimos-ar launcher, with stationary robot detection
and explicit destination confirmation.
