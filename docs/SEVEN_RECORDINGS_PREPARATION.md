# Seven-recording external preparation

> Historical preparation brief. The branch ownership and staged selection below
> describe an earlier handoff, not the current application. Use [current bundled
> examples](BUNDLED_EXAMPLES.md), [loading preparation](EXAMPLE_LOADING.md) and
> [integration evidence](SIX_RECORDINGS_INTEGRATION.md) for implementation today.

This branch owns offline source/conversion and staged handoff artifacts only.
It must not modify the active Unity project, Resources, StreamingAssets, installed
catalogues, current assistant knowledge registry, review videos or shared build outputs.
The concurrent UI agent owns renderer, labels, narration, window lifecycle and UI checks.

## Layout and commands

Sources: `/Volumes/M2_EXT_1/Development/Datasets/selection-seven`.
Artifacts: `/Volumes/M2_EXT_1/Development/Builds/selection-seven`.
Selection and allocations: `preparation/selection-seven/selection.json`.
Each converter has `--help`; run Python dependencies in the external workspace
cache through `scripts/dev`, or explicitly configure equivalent external cache
variables when operating from this isolated worktree. Do not invoke the Unity
materialization/bundle scripts during offline staging.

`python3 scripts/selection_handoff.py --staging /Volumes/M2_EXT_1/Development/Builds/selection-seven --output /Volumes/M2_EXT_1/Development/Builds/selection-seven/readiness.json`
produces an honest incomplete report when data or qualifications are absent.

## Required content

Hong Kong: choose a moving 30-second late-run interval; retain prior-only map
state at its start. AIST: overhead and both wrists, measured joints and commands;
uint8 depth is not metric until scale/calibration is documented. PandaSet: six
cameras available, default front three, two LiDARs, original class/track boxes.
HO-Cap: original registered depth, object poses/models and hand keypoints; do not
substitute the depth-free public RRD. MRI: defaced OpenNeuro structural scan,
qualified anatomy and the existing functional excerpt. Mid360: verify actual
LFS binary availability and sensor coverage before committing presentation.
MASt3R: use existing reconstruction with explicit estimated-geometry provenance.

Persistent labels are source-bound, bilingual targets with validity intervals;
no runtime label implementation is changed here. Default maximum is three,
with additional entities available through AI queries. Missing tracking suppresses
labels. Semantic observations distinguish publisher annotation, recorded evidence,
deterministic derivation and reviewed model inference. Never project uncalibrated
2D detections into metric 3D. Low motion is not evidence of a causal obstruction.

## Qualification and retirement

A complete per-recording handoff binds source, replay manifest and semantic
revision, lists every artifact with SHA256/byte size, label anchors/validity,
capability coverage and distribution clearance. Companions must be produced by
the existing semantic exporter before claiming portable-query compatibility.
Model input receipts or annotation JSON alone are not semantic bundles.

The measured recording-free baseline at UI commit `72b5dc58` is 130,731,056 bytes.
Six verified archives total 308,292,392 bytes; six portable companions add
6,994,401 bytes. Their subtotal with the app baseline is 446,017,849 bytes,
leaving 53,982,151 bytes for notices, metadata and packaging differences.
Mid360 has no obtainable source and is excluded from that subtotal. This is a
planning measurement, not a qualified final APK. The cap is strictly 500,000,000
bytes. Existing per-package 1 GiB/4096-file and 16 MiB companion limits apply.
Exact paths, sizes and hashes are in `preparation/selection-seven/qualification.json`.

Old examples are retired only after later application integration validates the
replacement catalogue, tutorial dependencies, source switching and real package.
Retire superseded bundled archives, metadata, obsolete knowledge, thumbnails and
installed caches through their supported lifecycle. Preserve original datasets,
provenance, referenced evidence and latest plus previous known-good build.
This offline phase does not delete current examples. Readiness reports retain
`old_content_retirement: pending_later_integration` until that milestone.

Use two coherent preparation milestones: source/converter foundation, followed
by qualified artifacts and handoff. Optional third milestone is later integrated
retirement, coordinated with the UI owner. Push only this task branch. No binaries,
weights, replay payloads, credentials or compiler outputs belong in Git.

## Current source-backed presentation and AI coverage

| Recording | Default presentation | Persistent label proposal and AI evidence |
| --- | --- | --- |
| Hong Kong | 449–479 s, prior-only mature map plus live scans, recorded pose/path and original RGB | Go2 at recorded odometry, accumulated map as scene label; 561 source poses, two derived low-speed intervals and six turn intervals. No causal obstruction claims. Recording-specific redistribution rights unresolved. |
| AIST | Overhead and two wrist RGB panels; original 1,000 frames, nominal 50 Hz clock explicitly derived | Camera names as panel labels, towel as episode subject; six reviewed exact-frame bookmarks and 14,000 original qpos measurements. No continuous cloth mask, metric reconstruction or verified physical gripper anchors. |
| PandaSet | Street LiDAR, publisher cuboids and three front cameras | Recording vehicle from first real ego pose; class/UUID inspection for 171 publisher tracks in 12 bilingual classes. Individual UUID highlight unavailable because source boxes share one render entity. Start after the initial camera-only prefix. |
| HO-Cap | 15 s workbench crop, three RGB panels, calibrated clouds, actual 3D hands and four object poses | Right/left hand identity from publisher ordering, object identity from publisher IDs; validity must follow actual joints/poses. Source camera masks and 2D joints remain available data, excluded from default panels. Cadence is presentation-derived, not recorded capture time. |
| MRI | Original defaced volume plus three independently controlled orthogonal slice panels | Structural MRI and orientation/slice labels; source affine, units and exact voxels. No inferred anatomy or diagnostic labels. |
| Mid360 | Blocked: both direct and official LFS object resolution return missing data | No invented streams, labels or size estimate. |
| MASt3R | Bounded existing reconstruction, current and reference RGB; 120-frame source qualification passed below 1 GiB; archive roundtrip verified. Five active original clouds, camera/path and cloud-transform updates; no new cloud appears in this crop | Estimated camera and reconstructed-scene labels only. Original frame indices carry no verified FPS or metric scale. Input/output redistribution rights unresolved. |

Label proposals are preparation metadata; this branch does not implement or qualify
runtime always-on label rendering. AI receipts retain original/derived/reviewed
provenance, source hashes, exact clocks and unavailable capabilities. Source-data
contact sheets and illustrations are evidence, not application screenshots.

Final external snapshot: `Builds/selection-seven/handoff/`. Each recording folder
binds source, replay, semantic revision, mobile companion and presentation through
SHA-256 inventories. Files are hard-linked, not duplicated datasets. The adjacent
readiness report intentionally withholds release readiness for incomplete runtime
qualification, unqualified labels and remaining rights/notice requirements. Six
source-checked previews are staged; the seventh source remains unavailable.

Final snapshot audit measures **446,051,156 bytes** including baseline, six runtime
payloads, presentation receipts and staged notices: **53,948,844 bytes** remain
below the decimal cap. AIST/PandaSet/HO-Cap/MRI source terms and notices are staged;
Hong Kong/MASt3R recording-specific clearance remains unresolved. This subtotal
excludes missing Mid360 and is not a measured APK. All six actual replay/semantic/
canonical mobile comparisons passed; the auditor still withholds release readiness
because preview manifests and runtime label qualification are incomplete.
