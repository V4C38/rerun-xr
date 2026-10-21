# Authentic M2 recording corpus

Binary recordings, converted files and per-file provenance live under
`$RERUN_XR_DATASETS/m2` on the external SSD. [m2.json](m2.json) tracks checksums,
origin, license status and streams. It does not designate any demo as accepted.
The full [M2 checklist](../M2_CHECKLIST.md) remains the acceptance authority.

`go2-ar-nyboesgade-1.rrd` was supplied by the user from
`/Users/johannestscharn/Desktop/rerun.io/go2-ar-nyboesgade-1.rrd`. Its original
file is unchanged. The pinned upstream reader inventories recorded cmd_vel and
odom scalar channels, camera, global map, textured Mesh3D costmap and transforms.
A recorded channel path establishes source availability; its producer was not
independently instrumented during this task. No velocity channel was fabricated
from odometry.

The adjacent DimOS `data/go2_short.db` contains 855 color images, 461 lidar scans,
1122 odometry poses and 108 embedded color images over approximately 60 seconds.
It contains no recorded cmd_vel, map or costmap. `recording-corpus.py` opens the
original with SQLite `mode=ro&immutable=1`, refuses a nonempty WAL, records the
stream registry/counts/time extents and checks the source hash before and after.
`export-dimos-recording.py` uses a private SSD backup because DimOS itself opens
WAL connections. It exports through `ReplayStream.iterate_ts()` and the messages'
`to_rerun()` logging conversion, preserving original timestamps and streams. The
SDK version, DimOS revision and source/output hashes are in the provenance report.
The recording sink is closed before hashing its finalized RRD.

The TUM `freiburg3_sitting_xyz` recording was downloaded from the
[official archive](https://cvg.cit.tum.de/rgbd/dataset/freiburg3/rgbd_dataset_freiburg3_sitting_xyz.tgz).
It has 1261 RGB frames and 1231 depth frames. Conversion retains all timestamps,
original RGB PNG containers and raw U16 depth, with meter 5000 and fr3's published
undistorted calibration (fx/fy 535.4/539.2, cx/cy 320.1/247.6). Rendering is in the
camera frame with explicit RDF root axes; ground-truth trajectory is omitted.
The canonical conversion is `tum-fr3-sitting-xyz-rdf.rrd`; the earlier implicit-axis
conversion is retained unchanged for provenance. All original image hashes and
timestamps match across both conversions. Registration, units and camera
parameters follow the [official format documentation](https://cvg.cit.tum.de/data/datasets/rgbd-dataset/file_formats).
The dataset is [CC BY 4.0](https://cvg.cit.tum.de/data/datasets/rgbd-dataset).
Attribution: J. Sturm, N. Engelhard, F. Endres, W. Burgard, D. Cremers,
“A Benchmark for the Evaluation of RGB-D SLAM Systems”, IROS 2012.

Reproduce inventory/export on this workstation using the existing adjacent DimOS
Python environment through the storage wrapper:

```sh
scripts/dev run -- python3 scripts/recording-corpus.py ../dimos/data/go2_short.db \
  --output /Volumes/M2_EXT_1/Development/Datasets/m2/go2-short-inventory.json
scripts/dev run -- ../dimos/.venv/bin/python scripts/export-dimos-recording.py \
  ../dimos/data/go2_short.db --output /Volumes/M2_EXT_1/Development/Datasets/m2/new-go2-replay.rrd
scripts/dev run -- ../dimos/.venv/bin/python scripts/convert-tum-rgbd.py \
  /Volumes/M2_EXT_1/Development/Datasets/m2/rgbd_dataset_freiburg3_sitting_xyz \
  --output /Volumes/M2_EXT_1/Development/Datasets/m2/new-tum-fr3.rrd
scripts/dev run -- cargo run --manifest-path server/Cargo.toml -p rerun-xr-read-path -- \
  inspect /Volumes/M2_EXT_1/Development/Datasets/m2/go2-ar-nyboesgade-1.rrd
```

Use the actual adjacent DimOS checkout path if it is not `../dimos`. The exporters
refuse existing output files and write only under `RERUN_XR_DATASETS`.

`verify-recording-transport.py` launches the real server, fetches actual wire blobs,
checks repeated/reverse seek identities and hidden/show requests, and records
missing software. In RGB-D mode, `--source-root` independently compares all 76,800
delivered depths with lower medians computed directly from original TUM PNG blocks.
Its reports explicitly cover server transport; they do not replace Unity captures,
depth-panel validation or full demo acceptance.

```sh
scripts/dev run -- ../dimos/.venv/bin/python scripts/verify-recording-transport.py \
  /Volumes/M2_EXT_1/Development/Datasets/m2/tum-fr3-sitting-xyz.rrd --mode rgbd \
  --source-root /Volumes/M2_EXT_1/Development/Datasets/m2/rgbd_dataset_freiburg3_sitting_xyz \
  --report /Volumes/M2_EXT_1/Development/Builds/m2-real-rgbd-transport.json
```

Two authentic ROS recordings are available for the remaining ROS/video feature:

- `ros2-localization-tutorial/sensor-data-real.mcap` retains all 14,443 original
  CDR payloads and recorder timestamps from the MIT localization-with-ROS source,
  including 662 LaserScans and odom/base transforms. It has no markers or recorded
  laser-to-base static extrinsic. Show scans in their native laser frame and report
  the absent calibration; do not invent it.
- EgoViz-120's `77e637de67a572c9a635cdf2273cdf59.mcap` is a CC BY 4.0 real
  head/wrist capture with four 450-frame H.264 streams, depth, 900 MarkerArray
  messages (1,332 ADD and 468 DELETE markers) and complete relevant head/hand TF.
  It has no LaserScan, finite marker lifetime or DELETEALL. Attribution: Humaid
  Tech Inc., *EgoViz-120: 120 Hours of Synchronized Real-World Egocentric Data*, 2026.

The source links, hashes, licenses and inventories are in the manifest and referenced
SSD provenance reports. Do not combine independent captures and describe them as one
bag. Authentic finite-lifetime/DELETEALL events and the missing laser extrinsic remain
named acceptance inputs. Synthetic messages supplement software regression coverage.

The [Audio corpus](audio.json) records the CC0 Musopen performance preserved as
the pinned upstream AAC asset, original and converted checksums, authored
placement, exact decoder inventory and separately labelled derived codec excerpts.
Its assets and reports remain on the external SSD. The original Commons Ogg was
not downloaded; acceptance uses the unchanged pinned AAC bytes. Physical audio
output is a separate headset gate.
