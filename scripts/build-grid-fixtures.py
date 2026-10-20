#!/usr/bin/env python3
"""Independent analytical fixtures. This is not real-recording demo evidence."""
import json
from pathlib import Path
import struct


def main():
    root = Path(__file__).resolve().parents[1]
    # Eight source corners of a single unit cell. Six analytical outward CCW
    # faces, independent of the server's 32^3 greedy-face sweep and merge order.
    corners = [(x, y, z) for z in (0., 1.) for y in (0., 1.) for x in (0., 1.)]
    faces = [(0, 4, 6, 2), (1, 3, 7, 5), (0, 1, 5, 4),
             (2, 6, 7, 3), (0, 2, 3, 1), (4, 5, 7, 6)]
    indices = [i for a, b, c, d in faces for i in (a, b, c, a, c, d)]
    payload = struct.pack("<II", 8, 36)
    payload += b"".join(struct.pack("<fff", *p) for p in corners)
    payload += bytes([255, 0, 255, 255]) * 8
    payload += struct.pack("<36I", *indices)
    frame = struct.pack("<4sHHQII", b"MESH", 0, 0, 41001, 7, len(payload)) + payload
    fixture = {"producer": "scripts/build-grid-fixtures.py; analytical source-space unit cube, no implementation imports",
               "synthetic": True,
               "mesh_frame_hex": frame.hex(),
               "vertices": corners, "faces_ccw": faces,
               "scene": {"view_id": 0, "entity_idx": 7, "kind": "voxel_grid", "blob_ids": [41001],
                   "params": {"root_from_grid": [1, 0, 0, 0, 1, 0, 0, 0, 1, -.32, 0, 0],
                       "voxel_size": [.02, .02, .02], "opacity": 1,
                       "bricks": [{"blob_id": 41001, "coordinate": [0, 0, 0]},
                                  {"blob_id": 41001, "coordinate": [1, 0, 0]}]}},
               "expected_root_bounds": [[[-.32, 0, 0], [-.30, .02, .02]], [[.32, 0, 0], [.34, .02, .02]]],
               "expected_resource_count": 1,
               "expected_draw_count": 2}
    (root / "tests/fixtures/grids/analytic.json").write_text(json.dumps(fixture, indent=2) + "\n")


if __name__ == "__main__":
    main()
