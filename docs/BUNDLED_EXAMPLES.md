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
