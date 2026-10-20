#!/usr/bin/env python3
"""Replay authentic DimOS lidar through its voxel/occupancy algorithms.

Run with the adjacent DimOS Python through scripts/dev run. This writes an
intermediate manifest plus little-endian arrays; export-dimos-grids (the pinned
Rust SDK example) produces the unstable GridMap/VoxelGridMap archetypes. No
simulated sensor samples, deletion events, poses, or command velocities are added.
"""
import argparse
from contextlib import closing
from decimal import Decimal
import hashlib
import json
import os
from pathlib import Path
import sqlite3
import subprocess


def sha(path):
    with path.open("rb") as data:
        return hashlib.file_digest(data, "sha256").hexdigest()


def ns(value):
    return int(Decimal(str(value)) * 1_000_000_000)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source", type=Path)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--seconds", type=float, default=12)
    parser.add_argument("--hz", type=float, default=2)
    parser.add_argument("--voxel-size", type=float, default=0.1)
    parser.add_argument("--grid-resolution", type=float, default=0.1)
    args = parser.parse_args()
    source, output = args.source.resolve(), args.output.resolve()
    dataset_root = Path(os.environ["RERUN_XR_DATASETS"]).resolve()
    if not output.is_relative_to(dataset_root) or output.exists():
        parser.error("Supply a new directory under RERUN_XR_DATASETS")
    if not (0 < args.seconds <= 600 and 0 < args.hz <= 2 and
            0 < args.voxel_size <= 1 and 0 < args.grid_resolution <= 1):
        parser.error("Require duration (0,600], rate (0,2], and resolutions (0,1]")
    # Numba's cache=True decorators must not write into the adjacent checkout.
    cache = Path(os.environ["RERUN_XR_BUILDS"]).parent / "Caches/numba/dimos-grids"
    cache.mkdir(parents=True, exist_ok=True)
    os.environ["NUMBA_CACHE_DIR"] = str(cache)
    os.environ.setdefault("NUMBA_NUM_THREADS", "2")
    import numpy as np
    import dimos
    from dimos.memory.store.sqlite import SqliteStore
    from dimos.mapping.voxels.grid import VoxelGrid
    from dimos.mapping.voxels.keys import FIELD_BITS, FIELD_MASK, KEY_OFFSET
    from dimos.mapping.pointclouds.occupancy import simple_occupancy
    output.mkdir(parents=True)
    source_sha = sha(source)
    private = output / "source.replay.db"
    with closing(sqlite3.connect(source.as_uri() + "?mode=ro&immutable=1", uri=True)) as a, closing(sqlite3.connect(private)) as b:
        a.backup(b)
    store = SqliteStore(path=str(private), must_exist=True)
    mapper = VoxelGrid(voxel_size=args.voxel_size, device="CPU:0", carve_columns=True,
                       frame_id="world", show_startup_log=False)
    files, snapshots, inputs = {}, [], []
    previous, first, last_snapshot = np.empty(0, dtype=np.int64), None, None

    def save(name, values, dtype):
        values = np.ascontiguousarray(values, dtype=dtype)
        path = output / name
        path.write_bytes(values.tobytes())
        files[name] = {"sha256": sha(path), "bytes": path.stat().st_size,
                       "dtype": str(values.dtype), "shape": list(values.shape)}
        return name

    try:
        for replay_time, frame in store.replay().stream("lidar").iterate_ts():
            first = replay_time if first is None else first
            if replay_time - first > args.seconds:
                break
            if frame.frame_id != "world":
                raise ValueError("This corpus requires recorded world-frame lidar; no invented TF")
            points = frame.points_f32()
            if not np.isfinite(points).all():
                raise ValueError("Nonfinite recorded point requires an explicit provenance policy")
            inputs.append({"replay_time_ns": ns(replay_time), "message_time_ns": ns(frame.ts),
                           "points": len(points), "sha256_f32le": hashlib.sha256(
                               np.ascontiguousarray(points, dtype="<f4").tobytes()).hexdigest()})
            mapper.add_frame(frame)
            if last_snapshot is not None and replay_time - last_snapshot < 1 / args.hz:
                continue
            last_snapshot = replay_time
            # Read the exact integer lattice from the selected pinned CPU backend;
            # avoid deriving indices by rounding reconstructed floating-point centers.
            keys = mapper._impl._keys.copy()
            indices = np.column_stack(((keys >> (2 * FIELD_BITS)) - KEY_OFFSET,
                ((keys >> FIELD_BITS) & FIELD_MASK) - KEY_OFFSET,
                (keys & FIELD_MASK) - KEY_OFFSET)).astype("<i4")
            cloud = mapper.get_global_pointcloud2()
            occupancy = simple_occupancy(cloud, resolution=args.grid_resolution,
                min_height=0.1, max_height=2.0, frame_id="world")
            prefix = f"snapshot-{len(snapshots):03}"
            origin = occupancy.info.origin.position
            # GridMap's buffer starts at the top-left. DimOS grid rows increase +Y.
            grid = np.ascontiguousarray(occupancy.grid[::-1]).view(np.uint8)
            snapshots.append({"time_ns": ns(replay_time), "source_message_time_ns": ns(frame.ts),
                "input_frames": len(inputs), "voxel_count": len(keys),
                "added_cells": int(len(np.setdiff1d(keys, previous, assume_unique=True))),
                "removed_cells": int(len(np.setdiff1d(previous, keys, assume_unique=True))),
                "indices": save(prefix + ".indices.i32le", indices, "<i4"),
                "values": save(prefix + ".height.f32le", cloud.points_f32()[:, 2], "<f4"),
                "grid": save(prefix + ".grid.u8", grid, "u1"),
                "grid_resolution": args.grid_resolution,
                "grid_size": [occupancy.width, occupancy.height],
                "grid_origin": [origin.x, origin.y, origin.z]})
            previous = keys
    finally:
        mapper.dispose()
        store.stop()
    if not snapshots or not any(row["removed_cells"] for row in snapshots):
        raise RuntimeError("Corpus must include actual algorithmic cell removals")
    if sha(source) != source_sha:
        raise RuntimeError("Original source changed during read-only replay")
    manifest = {"schema": 1, "source": str(source), "source_sha256": source_sha,
        "source_stream": "lidar", "source_frame": "world", "inputs": inputs,
        "producer_sha256": sha(Path(__file__).resolve()),
        "dimos_source_files": {name: sha(Path(dimos.__file__).resolve().parent / name) for name in (
            "mapping/voxels/grid.py", "mapping/voxels/impl/packed.py", "mapping/voxels/keys.py",
            "mapping/pointclouds/occupancy.py")},
        "dimos_commit": subprocess.check_output(["git", "-C", str(Path(dimos.__file__).resolve().parents[1]), "rev-parse", "HEAD"], text=True).strip(),
        "derivation": {"replay": "SqliteStore.replay().stream('lidar').iterate_ts()",
            "voxel_algorithm": "VoxelGrid CPU:0 -> PackedVoxels.add_frame, carve_columns=True",
            "voxel_size": args.voxel_size,
            "grid_algorithm": "simple_occupancy(VoxelGrid.get_global_pointcloud2())",
            "min_height": 0.1, "max_height": 2.0,
            "grid_resolution": args.grid_resolution, "maximum_output_hz": args.hz,
            "grid_row_conversion": "reverse rows; preserve int8 bits as U8 for RvizMap (-1 -> 255)",
            "voxel_values": "actual voxel-center world height in metres",
            "uniform_boxes": "same derived voxel cells, half_size=voxel_size/2, center=(index+.5)*voxel_size, explicit Solid fill",
            "synthetic_events": [], "recorded_cmd_vel": False},
        "license": "DimOS Apache-2.0; original recording-specific grant unverified",
        "files": files, "snapshots": snapshots}
    (output / "manifest.json").write_text(json.dumps(manifest, indent=2) + "\n")
    print(json.dumps({"output": str(output), "source_frames": len(inputs),
        "snapshots": len(snapshots), "removed_cells": sum(s["removed_cells"] for s in snapshots)}))


if __name__ == "__main__":
    main()
