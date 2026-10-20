`analytic.json` is a synthetic, independently authored source-space unit cube.
`python3 scripts/build-grid-fixtures.py` reproduces its minor-0 MESH bytes and
scene metadata without importing the Rust mesher or C# renderer. Six outward CCW
faces and two brick placements share one immutable blob. The client must render
both placements, retain a single GPU mesh resource, and compute both transformed
bounds. This fixture supplements authentic evidence; it is not a recording demo.

The authentic corpus is generated on the external SSD:

1. Run `scripts/dev run /path/to/dimos/.venv/bin/python scripts/derive-dimos-grids.py /path/to/go2_short.db --output "$RERUN_XR_DATASETS/m2/go2-derived-grids"`.
2. Run `scripts/dev run cargo run --manifest-path server/Cargo.toml -p rerun_xr_ingest --features grids --example export-dimos-grids -- "$RERUN_XR_DATASETS/m2/go2-derived-grids/manifest.json" "$RERUN_XR_DATASETS/m2/go2-derived-grids/derived.rrd"`.
3. Run the ignored `grids::tests::authentic_dimos_derived_voxels_and_grid_replay` source regression with `--features grids` and `--ignored`.

The producer opens the original database immutable/read-only and writes a private
SQLite replay backup on the SSD. It consumes recorded world-frame lidar through
DimOS `ReplayStream.iterate_ts`, runs the actual DimOS CPU `VoxelGrid` with column
carving, then `simple_occupancy` on the derived voxel cloud. It records the same
actual derived lattice as `VoxelGridMap` and uniform `Boxes3D`, plus the occupancy
array as `GridMap`. Changes and removals come from recorded sensor replay. No
synthetic Clear events or command velocities are inserted. The manifest records
input frame hashes/timestamps, source checksum, algorithm parameters/source
hashes, DimOS commit, output array hashes, and the recording's unresolved
recording-specific license grant.
