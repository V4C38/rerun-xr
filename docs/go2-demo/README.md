# Go2 live showcase

Use the APK and host from the same qualified `go2-demo-video` build. The demo
attaches to the normal dimos-ar Go2 launcher; it does not start another robot
stack or change launcher client selection. Install the matching APK on PICO Space
Pro and the [native host package](../HOST_DISTRIBUTION.md#install-locally) on the
computer running DimOS. The package embeds the detector script; its configured
Python and installed DimOS/OpenCV helpers remain in that computer's existing
environment.

## Configure once

Save the configuration shown in [host-protocol.md](host-protocol.md), using the
absolute Python executable from the installed DimOS environment. The standard
local endpoints are `ws://127.0.0.1:8787/ws` and
`rerun+http://127.0.0.1:9877/proxy`. Enable the launcher's existing Rerun bridge
setting if it is disabled.

Keep the existing Go2 marker and mount: AprilTag 36h11, ID 0, a 56 mm black
square. The detector reads its mounting transform from the installed Go2 profile.

Check the configured Python and marker profile without connecting to a robot:

```sh
rerun-xr-server --doctor --go2-showcase /absolute/path/showcase.json
```

## Run

1. Start the real Go2 normally through the dimos-ar launcher.
2. Start `rerun-xr-server --tls --go2-showcase /absolute/path/showcase.json`.
3. Keep the computer and Space Pro on the same LAN. Open the printed local
   status URL on the computer and connect Space Pro through the existing
   XR discovery, approval or QR pairing flow. There is no additional dimos-ar PIN.
   Allow the app's camera permission when prompted so it can find the marker.
4. The bound Go2 recording enters live follow automatically. Wait for current
   robot, costmap and LiDAR data. It binds exactly one fresh matching recording
   from the configured proxy; a second live matching robot recording is ambiguous
   and stays not ready. Missing data stays unavailable; a replay is never
   substituted for live navigation.
5. Use the workspace button beside the wrist menu to hide the map. Look at the
   stationary Go2 marker until its torso/head outline appears. Keep the whole
   marker visible and one ID 0 marker in view. Move closer if the camera status
   says the marker is too small to qualify.
6. Select the outline to reveal the workspace ahead at the retained map scale.
   Release the gesture before moving the map or choosing a destination.
7. If the status says the robot is stopped, select **Resume operation** when
   it becomes available. This clears dimos-ar's Stop latch; it executes no goal.
   Resume stays unavailable while native recovery or another control operation
   prevents it. The status and Resume control remain available with the map hidden.
8. Look at the costmap and click to freeze a destination. Confirm sends it once;
   Cancel executes nothing. Visible LiDAR does not intercept destination picking.
9. Observe the navigation status. Stop remains accessible, and hiding the
   workspace cancels a draft and requests Stop. A new Stop requires a new
   explicit Resume before another destination can be submitted.

The outline is physical size and stays attached to the stationary robot while
you move your head or manipulate the workspace. It disappears on submission or
motion and returns only after new stationary odometry and fresh qualified camera
sightings. The app does not track the robot through movement. “Stopping…” means
Stop was requested; “Stationary” means fresh odometry met the stationary gate,
rather than a native physical-stop receipt. Showing the outline additionally
requires the new marker sightings. A qualified outline can appear while the
robot remains stopped; seeing or selecting it does not resume operation. Resume
never restores an old candidate or replays a goal. Older protocol-v2 ARModule
builds without the latched safety state keep their existing behavior.

## Qualification evidence

Qualification pins the entire unchanged dimos-ar source revision, including its
safety controller, in an isolated source snapshot. The release receipts identify
that revision; an unrelated checkout changing during a run cannot change it.

The owned software runner exercises unchanged ARModule code, an actual Rerun
0.32 proxy, the compiled host and real marker/PnP worker using labelled synthetic
camera images and native navigation fixtures. Unity captures show actual
application rendering and input, not physical headset footage.

Physical acceptance separately checks the Space Pro camera/calibration, outline
registration during head motion, real Go2 movement/stopping and fresh reacquisition.
The build's receipts and review index state which checks actually passed.
