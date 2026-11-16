# Bundled examples

The current development catalogue contains six recordings, in this menu order:

| ID | Content and retained span | Display delivery |
| --- | --- | --- |
| `go2-moving` | Hong Kong Go2; approximately 59.994 s from source 449–509 s | Prior-only map capped at 200,000 exact source points; original live LiDAR, RGB and poses retained. Opens at +0.04 s. |
| `nuscenes` | Street sensors; 19.149566 s on the recorded clock | Six 640×360 cameras, LiDAR, radar and annotations; lossless timeline repack. |
| `hocap` | Hand–object interaction; source frames 0–790, every third frame plus endpoint (265 samples) | Eight depth cameras at 160×120; original RGB retained. Approximately 26.33 s authored playback does not establish capture FPS. |
| `ur5-hanoi` | UR5e manipulation; 103.298 s, 1,030 samples on the source clock | Side depth 320×180; both 640×360 RGB streams and 13 robot channels retained. |
| `openneuro-mri` | Static 256×156×256 f16 volume | Original package; three independent orthogonal slices. |
| `mast3r-slam` | Source frames 1200–2522 | Original 512×288 imagery and reconstruction; lossless timeline repack. Capture FPS and metric scale are not verified. |

The Go2 ID refers to the Hong Kong recording. Apartment Go2, ARKitScenes, URDF,
AIST and PandaSet are previous selections or regression fixtures, not entries in
this catalogue. Mid360 remains unavailable. Source/store/manifest identities
prevent old recording state from being reused for a replacement source.

## Preparation and integrity

Use [the loading recipe and commands](EXAMPLE_LOADING.md). The tracked recipe is
`preparation/selection-six/loading.json`; retained inputs are in
`Development/Builds/recording-corrections/packages` and generated delivery is in
`Development/Builds/example-loading`. Several original RRDs are unavailable, so
this is a verified package-to-package derivation, not a fresh source acquisition.
The older `integrate-selection.py` pipeline is not the current reproduction path.

All six compressed archives total 349,194,880 bytes. No recording is shortened or
further temporally subsampled for this loading change. Exact depth subsets and
the Go2 map subset reduce display payloads without inventing observations;
source-index mappings and adjusted intrinsics retain the sampled rays. Original
RGB, clocks, source identities and semantic facts remain source-bound.

Pinned bundled packages authenticate metadata and state before use, then validate
resources on demand. Generic imports retain full verification. Cold extraction
hashes the archive while decompressing and publishes only validated complete
output. Resource reads are physically ordered with at most two jobs; cancellation
retains bounded ownership. See [loading](EXAMPLE_LOADING.md) for limits and timings.

Bundled portable knowledge works without a computer. Preparation and rendering
coverage remain explicit: registered UR5e depth does not establish robot-base
registration or fabricated forward kinematics; MRI slices are not inferred
anatomy; MASt3R does not establish a calibrated metric trajectory.

## Rights and qualification

[The current rights ledger](SIX_RECORDINGS_RIGHTS.md) is authoritative. Go2's
Apache-2.0 contribution grant is identified; MASt3R rights remain unresolved and
block public distribution of the complete catalogue. nuScenes retains its
noncommercial share-alike licence and dataset terms. Delivery transformations do
not clear rights or repair incomplete original-source qualification.

[Current integration evidence](SIX_RECORDINGS_INTEGRATION.md) identifies the
qualified runtime, APK and review media. Software and Unity evidence do not
establish physical-headset performance. Earlier seven-recording preparation and
rights documents are historical records, not the active catalogue.
