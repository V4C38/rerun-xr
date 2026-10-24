# Bundled offline examples

The development APK contains four immutable prepared examples. `Show example
content` changes library presentation; it does not delete installed recordings.
The examples are expanded once into app-private storage for bounded random reads.
Archive hashes and original recording manifests remain pinned. Incomplete exports
remain explicitly labelled previews and are not admitted by the qualified install
catalogue. The original source RRDs are never bundled alongside prepared data.

Run `scripts/prepare-bundled-examples.py` through `scripts/dev`. Actions `fetch`,
`prepare`, `attach-mri-tensor`, `bundle` and `verify-apk` pin source hashes, preserve source-reference
verification and enforce the selected 250 MiB APK cap. Supply `--preparer` for the
validated native preparer. Native intermediate output remains external.

| Example | Original source | Presentation thumbnail |
| --- | --- | --- |
| ARKitScenes | Rerun viewer 0.40.0 `arkit_scenes.rrd` | Official viewer catalogue thumbnail |
| Dicom MRI | Rerun viewer 0.40.0 `dicom_mri.rrd` | Official viewer catalogue thumbnail |
| URDF | Rerun viewer 0.40.0 `animated_urdf.rrd` | Official viewer catalogue thumbnail |
| Go2 movement | User-provided `go2-ar-nyboesgade-1.rrd` | Actual original-source Unity rendering |

Public example source and thumbnail URLs are recorded in the viewer catalogue:
<https://app.rerun.io/version/0.40.0/examples_manifest.json>. Source receipts are
saved beside originals under `Datasets/public-examples/0.40.0`. Rerun example code
licensing and dataset attribution remain with their upstream projects. The user
Go2 source has no supplied redistribution license; these are private development
artifacts, not a public release.

The selected Go2 range is `1792330200551222000..1792330230551222000` on `log_time`.
It contains 563 original odometry-x rows and about 4.48 m of recorded x movement,
within the camera-active interval. Decimal odometry text was used only to select
the interval; native source/package comparisons retain exact original values,
clocks and identities. The original full RRD is preserved read-only.

The MRI profile (`profiles/pico-mri-example.json`) explicitly requests original
512x512x212 f16 voxels, the separately admitted large-F16 feature and a 256 MiB
volume GPU allowance. The normal profile keeps its smaller resource limits.

The ARKitScenes profile (`profiles/pico-arkit-example.json`) retains the source's
exact 1,119,791 mesh triangles. The RGB and depth frames are both the original
256x192 pixels. The ordinary app profile remains unchanged. The MRI slice
catalogue references the original full-F16 volume resource rather than bundling
a second 111 MB copy of its voxel data.

Prepared archives (`.rxba.zst`), generated Unity archive metadata and catalogue indexes are ignored local build inputs. They are regenerated from pinned original sources and included only in the installed APK; the private Go2 recording is not published to Git. The catalogue is mirrored in StreamingAssets so the final APK verifier can compare the exact index and all four archive hashes to the prepared source manifests.

The lossless RXBA0001 container stores a bounded file count, each UTF-8 relative path, original length, SHA-256 and original bytes inside a checksummed dictionary-free zstd stream. Extraction admits a maximum 8 MiB decoder window, 1 GiB original content, 4096 files and 1024 path bytes, verifies every file against the pinned manifest inventory, and publishes the private package directory atomically. No duplicate raw RRD is bundled.

## Prepared payload sizes

The lossless prepared archives measured for this change are 20,837,019 bytes
(ARKitScenes), 35,522,907 bytes (MRI), 8,802,788 bytes (full 299.97-second
URDF), and 24,514,258 bytes (30-second Go2). Total bundled replay payload is
89,676,972 bytes (85.52 MiB), with no duplicate original RRDs. The final APK
size guard checks the actual built APK against 250 MiB, compares the exact
four nested archive hashes to the mirrored catalogue, and binds the catalogue
to the accepted prepared manifests. Generated catalogue mirrors use distinct
Unity asset GUIDs.

The source-reference gate compares each scheduled candidate at `t-1`, `t`,
and `t+1` within the original interval, plus 32 seeded random interior probes.
It retains the complete authored URDF animation. Geometry delivery timestamps
and nested draw-pose query timestamps use their independent declared sampling
policies; original component row times and RGB-D associations remain literal.
The bounded incremental verifier checks the same targets as random-access
reconstruction, avoiding repeated application of earlier deltas.

## Development acceptance and limits

All four original-source gates passed, including all 54,030 exact URDF
boundary/interior targets. The accepted manifests match the GPU-tested files
and the four archives in the actual APK. The final APK measures 181,553,200
bytes (173.14 MiB), below the 250 MiB cap. Cold extraction, rendered examples,
source switching and Go2 end/restart were exercised in the Android emulator.

These remain explicitly incomplete development previews, not hardware or
real-time qualified recordings. In the measured Android emulator Go2 run,
15 source seconds took 64.59 wall seconds, including 31.73 seconds buffered.
Playback throughput still needs improvement. HMD testing and video recording
were excluded from this acceptance.
