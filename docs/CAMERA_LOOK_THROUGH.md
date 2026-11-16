# Calibrated camera views

Build hashes and acceptance counts on this page record the original feature
milestone. See [current integration evidence](SIX_RECORDINGS_INTEGRATION.md) for
the latest inspected runtime, catalogue and APK.


Camera image, depth and video panels expose **Look through camera** in their title row when a delivered pinhole links to that source. The entity browser's **Camera** action provides the same access when a recorded layout hides title bars. Clicking ordinary image content still selects and fits its source bounds.

The action opens one monoscopic scene viewport. It uses the original camera's right/down/forward affine pose, focal lengths, principal point and resolution, including an off-center projection. It preserves headset pose, workspace placement, playback cursor and source identity. It renders the visible spatial membership using shared completed GPU resources; it neither subscribes hidden views nor duplicates source blobs. Source camera image planes and video planes are excluded from this scene pass so they cannot cover the calibrated scene with a near image quad. Its own pinhole frustum is suppressed in this pass. Ordinary spatial rendering remains unchanged.

The viewport follows delivered calibration while replaying or seeking. It closes on source removal/hiding, view hiding, recording or timeline changes, reconnect, or explicit **Close camera**. Opening a different camera replaces the same viewport. A missing, nonfinite, singular or invalid calibration cannot become a fabricated camera pose. Malformed numeric arrays, focal lengths and resolutions are checked by the portable `CameraProjection` reader; unsupported calibration leaves the normal source diagnostic intact.

Only one 512×384 color/depth render target and one disabled offscreen camera exist. The target accounts for 1,572,864 bytes at eight bytes per pixel, is included in `SpatialViewPresentation.TargetBytes`, and is released on close/disposal. The image is letterboxed to the source aspect ratio. Pointer controls use the existing nearest-panel and near/ray input routing; title actions are excluded from title-grab capture.

## Verification

Run the portable managed checks and the complete authentic Go2 regression:

```sh
scripts/dev run -- dotnet run --project clients/dotnet/RerunXRClient.Tests \
  --artifacts-path /external/builds/camera/dotnet
scripts/dev run -- python3 scripts/verify-camera-lookthrough-unity.py \
  --server /external/qualified/rerun-xr-server \
  --recording /external/datasets/go2-ar-nyboesgade-1.rrd \
  --output /external/builds/camera/unity
```

The runner requires the unchanged original Go2 checksum, uses real production pointer open/close actions, independently checks three projected pixel positions against the delivered pinhole equations, checks visible GPU pixels and exact target release, and retains the complete Go2 camera/plot/map/timeline and sustained-playback regression. It saves the calibrated target and workspace captures, original host/recording hashes, and host shutdown receipt. Editor evidence lives under external `Builds/camera-lookthrough-next/root-go2-v6`; the host is the admitted `8e3fdb0d…` release. Portable malformed-input checks pass. Physical stereo, comfort and device throughput remain unverified.

The fresh signed ARM64 IL2CPP build and `scripts/verify-camera-lookthrough-package.py` pass (APK SHA-256 `baddfa83a5fb6f763d59490bc7944ffd5374f6a0289946fafe29278ce6f0e9ff`). This completes software acceptance. The guard chains all earlier accepted package/plugin/license checks and checks retention of the actual camera reader, projection and pointer controls.
